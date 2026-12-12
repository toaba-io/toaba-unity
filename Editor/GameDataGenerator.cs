using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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
        internal const string Folder = "Assets/Toaba/Generated";
        internal const string DefaultNamespace = "GameDefinitions";
        const string Target = "csharp";
        const string Generated = ".g.cs";
        const string Settings = "Project Settings → Toaba";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static readonly char[] UnsafeCharacters = { '\\', ':' };

        static bool running;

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
        static bool CanRun() => !running;

        [MenuItem("Tools/Toaba/Generate Game Data Code")]
        static async void Run()
        {
            var settings = ToabaSettings.Load();
            if (!ToabaClient.HasKeys(settings))
            {
                if (EditorUtility.DisplayDialog(
                        "Toaba", $"Enter the app ID and publishable key in {Settings}, then generate the game data again.",
                        "Open Settings", "Cancel"))
                    SettingsService.OpenProjectSettings(ToabaSettingsProvider.Page);
                return;
            }

            var generator = new GameDataGenerator(
                new ApiClient(settings.PublishableKey), settings.AppId, settings.GameDataBookmark, settings.GameDataNamespace);
            running = true;
            using var cancel = new CancellationTokenSource();
            var progress = Progress.Start(
                "Generate Game Data Code", generator.Bookmark == null ? "The bookmark main serves" : $"Bookmark {generator.Bookmark}",
                Progress.Options.Indefinite);
            Progress.RegisterCancelCallback(progress, () =>
            {
                cancel.Cancel();
                return true;
            });
            // Edit Mode runs the player loop only when something asks for it, and the request's awaits need it.
            EditorApplication.update += EditorApplication.QueuePlayerLoopUpdate;
            try
            {
                var (code, changed) = await generator.GenerateAsync(Folder, cancel.Token);
                Progress.Finish(progress);
                if (changed)
                    AssetDatabase.Refresh();
                Debug.Log($"Toaba generated the game data code of bookmark {code.Bookmark}: {code.Files.Count} files in {Folder}.");
            }
            catch (OperationCanceledException)
            {
                Progress.Finish(progress, Progress.Status.Canceled);
            }
            catch (Exception error)
            {
                Progress.Finish(progress, Progress.Status.Failed);
                EditorUtility.DisplayDialog("Toaba", generator.Explain(error), "OK");
            }
            finally
            {
                EditorApplication.update -= EditorApplication.QueuePlayerLoopUpdate;
                running = false;
            }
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
        /// Writes the files that changed, then deletes the generated files the answer doesn't
        /// name, with their .meta and the folders that leaves empty. Writes nothing when a path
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
                    $"Toaba's answer names \"{refused.Path}\", which isn't a {Generated} file inside {folder}. Nothing was written.");

            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var targets = files
                .GroupBy(file => root + file.Path.Replace('/', Path.DirectorySeparatorChar))
                .ToDictionary(group => group.Key, group => Utf8.GetBytes(group.Last().Content));
            var written = targets.Where(target => !Unchanged(target.Key, target.Value)).ToList();
            var removed = (Directory.Exists(root)
                    ? Directory.EnumerateFiles(root, "*" + Generated, SearchOption.AllDirectories)
                    : Enumerable.Empty<string>())
                .Where(file => file.EndsWith(Generated, StringComparison.Ordinal) && !targets.ContainsKey(file))
                .ToList();

            foreach (var (target, bytes) in written)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllBytes(target, bytes);
            }
            foreach (var file in removed)
            {
                File.Delete(file);
                File.Delete(file + ".meta");
            }
            foreach (var directory in removed.SelectMany(file => Folders(root, file)).Distinct().OrderByDescending(d => d.Length))
                Prune(directory);
            return written.Count + removed.Count > 0;
        }

        // An unchanged file keeps its time, so Unity doesn't import it again.
        static bool Unchanged(string file, byte[] bytes) =>
            File.Exists(file)
            && new FileInfo(file).Length == bytes.Length
            && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes);

        static IEnumerable<string> Folders(string root, string file)
        {
            var names = file.Substring(root.Length).Split(Path.DirectorySeparatorChar);
            return Enumerable.Range(1, names.Length - 1)
                .Select(count => root + string.Join(Path.DirectorySeparatorChar.ToString(), names.Take(count)));
        }

        static void Prune(string directory)
        {
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
                return;
            Directory.Delete(directory);
            File.Delete(directory + ".meta");
        }

        // The same rule on every platform: names separated by "/", ending in .g.cs.
        static bool GeneratedPath(string file) =>
            file != null
            && file.EndsWith(Generated, StringComparison.Ordinal)
            && file.Split('/').All(name =>
                name.Length > 0 && name != "." && name != ".."
                && name.IndexOfAny(UnsafeCharacters) < 0 && !name.Any(char.IsControl));

        internal string Explain(Exception error)
        {
            var toaba = error as ToabaException;
            return toaba?.Code switch
            {
                ErrorCodes.NotFound when Bookmark == null =>
                    $"{GameDataService.NoGameData(PlayersService.MainChannel)} Deploy the catalog first, or set a bookmark in {Settings}.",
                ErrorCodes.NotFound =>
                    $"Bookmark {Bookmark} has no deploy. Deploy the catalog to it first, or set another bookmark in {Settings}.",
                ErrorCodes.NamesClash =>
                    "Some names in the catalog become the same name in C#. Rename one of each, deploy, and generate again:\n"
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
