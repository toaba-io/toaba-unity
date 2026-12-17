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
    /// <summary>Writes the game data code Toaba generates from a bookmark's deploy into a folder.</summary>
    internal sealed class GameDataGenerator
    {
        internal const string Folder = "Assets/Toaba/Generated/GameData";
        internal const string DefaultNamespace = "GameDefinitions";
        internal const string Title = "Generate Game Data Code";
        internal const string NothingServed = "Your game reads nothing yet. Deploy game data in the dashboard.";
        const string Target = "csharp";
        const string Settings = "Project Settings → Toaba";
        static readonly char[] UnsafeCharacters = { '\\', ':' };

        readonly EditorLogin login;
        readonly string appId;
        readonly string functionsFolder;

        /// <summary>The bookmark set, or null for the one main serves, which the game reads.</summary>
        public string Bookmark { get; }

        public string Namespace { get; }

        /// <param name="bookmark">The one main serves when empty.</param>
        /// <param name="gameNamespace">GameDefinitions when empty.</param>
        /// <param name="functionsFolder">The functions project's folder for the code, or null.</param>
        public GameDataGenerator(EditorLogin login, string appId, string bookmark, string gameNamespace, string functionsFolder = null)
        {
            this.login = login;
            this.appId = appId?.Trim();
            Bookmark = string.IsNullOrWhiteSpace(bookmark) ? null : bookmark.Trim();
            Namespace = string.IsNullOrWhiteSpace(gameNamespace) ? DefaultNamespace : gameNamespace.Trim();
            this.functionsFolder = functionsFolder;
        }

        public static GameDataGenerator FromSettings(EditorLogin login, ToabaSettings settings) =>
            new GameDataGenerator(
                login, settings.AppId, settings.GameDataBookmark, settings.GameDataNamespace, FunctionsProject.TypesFolder(settings.FunctionsProject));

        public string Source => Bookmark == null ? "What your game reads" : $"Bookmark {Bookmark}";

        /// <summary>Generates into <see cref="Folder"/> and answers what it wrote.</summary>
        public async Task<string> GenerateIntoProjectAsync(CancellationToken cancellation)
        {
            var (code, changed) = await GenerateAsync(Folder, cancellation);
            if (changed)
                AssetDatabase.Refresh();
            return $"Toaba generated the game data code of bookmark {code.Bookmark} in {Folder}"
                   + (functionsFolder == null ? "." : $" and in {functionsFolder}.");
        }

        /// <summary>Writes into <paramref name="folder"/> and the functions project's folder. Returns the code and whether any file in the folder changed.</summary>
        public async Awaitable<(GameDataCode Code, bool Changed)> GenerateAsync(string folder, CancellationToken cancellation = default)
        {
            var bookmark = Bookmark
                ?? await ServedAsync(login, appId, cancellation)
                ?? throw new ToabaException(ErrorCodes.NotFound, NothingServed);
            var path = $"/v1/game_code/apps/{Uri.EscapeDataString(appId)}/bookmarks/{Uri.EscapeDataString(bookmark)}/code?"
                + ApiClient.QueryString(new[]
                {
                    ("target", Target),
                    ("format", GameDataSchema.Format.ToString(CultureInfo.InvariantCulture)),
                    ("namespace", Namespace),
                });
            try
            {
                var code = await login.GetAsync<GameDataCode>(path, cancellation);
                var changed = Write(folder, code?.Files);
                if (functionsFolder != null)
                    Write(functionsFolder, code.Files);
                return (code, changed);
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                throw new ToabaException(
                    error.Code,
                    Bookmark == null
                        ? NothingServed
                        : $"Bookmark {Bookmark} has no deploy yet. Deploy game data to it in the dashboard, or pick What your game reads in {ToabaWindow.Name}.",
                    error.Status,
                    requestId: error.RequestId);
            }
        }

        /// <summary>The bookmark main serves, which the game reads, or null when it serves none.</summary>
        internal static async Task<string> ServedAsync(EditorLogin login, string appId, CancellationToken cancellation = default)
        {
            try
            {
                return (await login.GetAsync<ChannelAnswer>(GameDataService.ChannelPath(appId, PlayersService.MainChannel), cancellation))
                    ?.EffectiveBookmark;
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                return null;
            }
        }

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
                ErrorCodes.NamesClash =>
                    "Some names in the game data become the same name in C#. Rename one of each, deploy, and generate again:\n"
                    + string.Join("\n", (toaba.Body?["clashes"] as JArray)?.Select(clash => "- " + clash) ?? Enumerable.Empty<string>()),
                ErrorCodes.ValidationFailed when toaba.FieldErrors.TryGetValue("namespace", out var messages) =>
                    $"The namespace {Namespace} was refused: {string.Join(", ", messages)}. Change it under Game data in {Settings}.",
                _ => EditorJob.Explain(error, "read the app's game data", "generate the game data code"),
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
