using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>Writes the game data code Toaba generates from a channel's or bookmark's deploy into a folder.</summary>
    internal sealed class GameDataGenerator
    {
        internal const string Folder = "Assets/Toaba/Generated/GameData";
        internal const string DefaultNamespace = "GameDefinitions";
        internal const string Title = "Generate Game Data Code";
        const string Target = "csharp";
        const string Settings = GeneratorMenu.Settings;
        static readonly char[] UnsafeCharacters = { '\\', ':' };

        readonly EditorLogin login;
        readonly string appId;

        /// <summary>The bookmark set, or null for the one <see cref="Channel"/> serves.</summary>
        public string Bookmark { get; }

        public string Channel { get; }

        public string Namespace { get; }

        /// <param name="channel">Main when empty.</param>
        /// <param name="bookmark">The one the channel serves when empty.</param>
        /// <param name="gameNamespace">GameDefinitions when empty.</param>
        public GameDataGenerator(EditorLogin login, string appId, string channel, string bookmark, string gameNamespace)
        {
            this.login = login;
            this.appId = appId?.Trim();
            Channel = string.IsNullOrWhiteSpace(channel) ? PlayersService.MainChannel : channel.Trim();
            Bookmark = string.IsNullOrWhiteSpace(bookmark) ? null : bookmark.Trim();
            Namespace = string.IsNullOrWhiteSpace(gameNamespace) ? DefaultNamespace : gameNamespace.Trim();
        }

        public static GameDataGenerator FromSettings(EditorLogin login, ToabaSettings settings) =>
            new GameDataGenerator(login, settings.AppId, settings.GameDataChannel, settings.GameDataBookmark, settings.GameDataNamespace);

        public string Source => Label(Channel, Bookmark);

        public static string Label(string channel, string bookmark) => bookmark == null ? $"Channel {channel}" : $"Bookmark {bookmark}";

        public static bool CanGenerate(ToabaSettings settings) =>
            EditorLogin.Current.Login != null && !string.IsNullOrWhiteSpace(settings?.AppId);

        [MenuItem("Tools/Toaba/Generate Game Data Code", true)]
        static bool CanRun() => GeneratorMenu.Idle;

        [MenuItem("Tools/Toaba/Generate Game Data Code")]
        static void Run()
        {
            var settings = ToabaSettings.Load();
            if (!CanGenerate(settings))
            {
                ToabaWindow.Open();
                return;
            }
            var generator = FromSettings(EditorLogin.Current, settings);
            GeneratorMenu.Run(Title, generator.Source, generator.GenerateIntoProjectAsync, generator.Explain);
        }

        /// <summary>Generates into <see cref="Folder"/> and answers what it wrote.</summary>
        public async Task<string> GenerateIntoProjectAsync(CancellationToken cancellation)
        {
            var (code, changed) = await GenerateAsync(Folder, cancellation);
            if (changed)
                AssetDatabase.Refresh();
            return $"Toaba generated the game data code of bookmark {code.Bookmark}: {code.Files.Count} files in {Folder}.";
        }

        /// <summary>Returns the code and whether any file changed.</summary>
        public async Awaitable<(GameDataCode Code, bool Changed)> GenerateAsync(string folder, CancellationToken cancellation = default)
        {
            var bookmark = Bookmark ?? await ChannelBookmarkAsync(cancellation);
            var path = $"/v1/game_code/apps/{Uri.EscapeDataString(appId)}/bookmarks/{Uri.EscapeDataString(bookmark)}/code?"
                + ApiClient.QueryString(new[]
                {
                    ("target", Target),
                    ("format", GameDataSchema.Format.ToString(CultureInfo.InvariantCulture)),
                    ("namespace", Namespace),
                });
            var code = await NotFoundSays(
                Bookmark == null
                    ? NothingServed
                    : $"Bookmark {Bookmark} has no deploy yet. Deploy game data to it in the dashboard, or pick another in {ToabaWindow.Name}.",
                () => login.GetAsync<GameDataCode>(path, cancellation));
            return (code, Write(folder, code?.Files));
        }

        async Task<string> ChannelBookmarkAsync(CancellationToken cancellation)
        {
            var channel = await NotFoundSays(
                $"The app has no channel {Channel}. Pick a channel or bookmark in {ToabaWindow.Name}.",
                () => login.GetAsync<ChannelAnswer>(GameDataService.ChannelPath(appId, Channel), cancellation));
            return channel?.EffectiveBookmark ?? throw new ToabaException(ErrorCodes.NotFound, NothingServed);
        }

        static async Task<T> NotFoundSays<T>(string message, Func<Task<T>> read)
        {
            try
            {
                return await read();
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                throw new ToabaException(error.Code, message, error.Status, requestId: error.RequestId);
            }
        }

        string NothingServed =>
            $"Channel {Channel} serves no game data yet. Deploy game data in the dashboard, or pick a bookmark in {ToabaWindow.Name}.";

        /// <summary>
        /// Writes the answer's files with <see cref="GeneratedCode.Write"/>, or nothing when a path
        /// isn't a generated file inside the folder. Returns whether anything changed.
        /// </summary>
        internal static bool Write(string folder, IReadOnlyList<GameDataCodeFile> files)
        {
            if (files == null || files.Any(file => file?.Content == null))
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Toaba's answer has no game data code. Nothing was written.");
            var refused = files.FirstOrDefault(file => !GeneratedPath(file.Path));
            if (refused != null)
                throw new ToabaException(
                    ErrorCodes.UnexpectedResponse,
                    $"Toaba's answer names \"{refused.Path}\", which isn't a {GeneratedCode.Extension} file inside {folder}. Nothing was written.");

            return GeneratedCode.Write(folder, files.Select(file => (file.Path, file.Content)));
        }

        // The same rule on every platform: names separated by "/", ending in .g.cs.
        static bool GeneratedPath(string file) =>
            file != null
            && file.EndsWith(GeneratedCode.Extension, StringComparison.Ordinal)
            && file.Split('/').All(name =>
                name.Length > 0 && name != "." && name != ".."
                && name.IndexOfAny(UnsafeCharacters) < 0 && !name.Any(char.IsControl));

        internal string Explain(Exception error)
        {
            var toaba = error as ToabaException;
            return toaba?.Code switch
            {
                ErrorCodes.Unauthenticated or ErrorCodes.NotFound => toaba.Message,
                ErrorCodes.Forbidden =>
                    "Your login needs permission to read the app's game data. Signing in again picks up permissions granted since you signed in.",
                ErrorCodes.NamesClash =>
                    "Some names in the game data become the same name in C#. Rename one of each, deploy, and generate again:\n"
                    + string.Join("\n", (toaba.Body?["clashes"] as JArray)?.Select(clash => "- " + clash) ?? Enumerable.Empty<string>()),
                ErrorCodes.ValidationFailed when toaba.FieldErrors.TryGetValue("namespace", out var messages) =>
                    $"The namespace {Namespace} was refused: {string.Join(", ", messages)}. Change it under Game data in {Settings}.",
                _ => $"Couldn't generate the game data code ({toaba?.Code ?? error.GetType().Name}). Try again.\n\n{error.Message}",
            };
        }
    }

    internal sealed class ChannelAnswer
    {
        public string EffectiveBookmark { get; set; }
    }

    internal sealed class GameDataCode
    {
        public string Bookmark { get; set; }
        public List<GameDataCodeFile> Files { get; set; }
    }

    internal sealed class GameDataCodeFile
    {
        /// <summary>Relative to the folder the code is written to, with "/" between names.</summary>
        public string Path { get; set; }

        public string Content { get; set; }
    }
}
