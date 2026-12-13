using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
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
        const string Target = "csharp";
        const string Settings = GeneratorMenu.Settings;
        static readonly char[] UnsafeCharacters = { '\\', ':' };

        readonly ApiClient api;
        readonly string appId;

        /// <summary>The bookmark set, or null for the one main serves.</summary>
        public string Bookmark { get; }

        public string Namespace { get; }

        /// <param name="bookmark">The one main serves when empty.</param>
        /// <param name="gameNamespace">GameDefinitions when empty.</param>
        public GameDataGenerator(ApiClient api, string appId, string bookmark, string gameNamespace)
        {
            this.api = api;
            this.appId = appId;
            Bookmark = string.IsNullOrWhiteSpace(bookmark) ? null : bookmark.Trim();
            Namespace = string.IsNullOrWhiteSpace(gameNamespace) ? DefaultNamespace : gameNamespace.Trim();
        }

        [MenuItem("Tools/Toaba/Generate Game Data Code", true)]
        static bool CanRun() => GeneratorMenu.Idle;

        [MenuItem("Tools/Toaba/Generate Game Data Code")]
        static void Run()
        {
            var settings = ToabaSettings.Load();
            if (!ToabaClient.HasKeys(settings))
            {
                GeneratorMenu.AskForSettings("Enter the app ID and publishable key", "the game data");
                return;
            }

            var generator = new GameDataGenerator(
                new ApiClient(settings.PublishableKey), settings.AppId, settings.GameDataBookmark, settings.GameDataNamespace);
            GeneratorMenu.Run(
                "Generate Game Data Code",
                generator.Bookmark == null ? "The bookmark main serves" : $"Bookmark {generator.Bookmark}",
                async cancellation =>
                {
                    // Edit Mode runs the player loop only when something asks for it, and the request's awaits need it.
                    EditorApplication.update += EditorApplication.QueuePlayerLoopUpdate;
                    try
                    {
                        var (code, changed) = await generator.GenerateAsync(Folder, cancellation);
                        if (changed)
                            AssetDatabase.Refresh();
                        Debug.Log($"Toaba generated the game data code of bookmark {code.Bookmark}: {code.Files.Count} files in {Folder}.");
                    }
                    finally
                    {
                        EditorApplication.update -= EditorApplication.QueuePlayerLoopUpdate;
                    }
                },
                generator.Explain);
        }

        /// <summary>Returns the code and whether any file changed.</summary>
        public async Awaitable<(GameDataCode Code, bool Changed)> GenerateAsync(string folder, CancellationToken cancellation = default)
        {
            var bookmark = Bookmark
                ?? GameDataChannel.Read(await api.SendAsync(
                    "GET", GameDataService.ChannelPath(appId, PlayersService.MainChannel), cancellation: cancellation)).Bookmark.Id;
            var path = $"/v1/game_code/apps/{Uri.EscapeDataString(appId)}/bookmarks/{Uri.EscapeDataString(bookmark)}/code?"
                + ApiClient.QueryString(new[]
                {
                    ("target", Target),
                    ("format", GameDataSchema.Format.ToString(CultureInfo.InvariantCulture)),
                    ("namespace", Namespace),
                });
            var code = await api.SendAsync<GameDataCode>("GET", path, cancellation: cancellation);
            return (code, Write(folder, code?.Files));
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
                ErrorCodes.NotFound when Bookmark == null =>
                    $"Channel {PlayersService.MainChannel} serves no game data yet. Deploy game data in the dashboard, or set a bookmark in {Settings}.",
                ErrorCodes.NotFound =>
                    $"Bookmark {Bookmark} has no deploy yet. Deploy game data to it in the dashboard, or set another bookmark in {Settings}.",
                ErrorCodes.NamesClash =>
                    "Some names in the game data become the same name in C#. Rename one of each, deploy, and generate again:\n"
                    + string.Join("\n", (toaba.Body?["clashes"] as JArray)?.Select(clash => "- " + clash) ?? Enumerable.Empty<string>()),
                ErrorCodes.ValidationFailed when toaba.FieldErrors.TryGetValue("namespace", out var messages) =>
                    $"The namespace {Namespace} was refused: {string.Join(", ", messages)}. Change it under Game data in {Settings}.",
                ErrorCodes.Unauthenticated or ErrorCodes.Forbidden =>
                    $"Toaba refused the app ID or publishable key. Check them in {Settings}.",
                _ => $"Couldn't generate the game data code ({toaba?.Code ?? error.GetType().Name}). Try again.\n\n{error.Message}",
            };
        }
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
