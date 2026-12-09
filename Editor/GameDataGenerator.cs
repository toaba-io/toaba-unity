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
        const string Target = "csharp-unity";
        const string Generated = ".g.cs";
        const string Settings = "Project Settings → Toaba";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static bool running;

        readonly ApiClient api;
        readonly string path;

        /// <summary>The bookmark the code is generated from.</summary>
        public string Bookmark { get; }

        /// <summary>The namespace of the generated code.</summary>
        public string Namespace { get; }

        /// <param name="bookmark">Production when empty.</param>
        /// <param name="gameNamespace">GameDefinitions when empty.</param>
        public GameDataGenerator(ApiClient api, string appId, string bookmark, string gameNamespace)
        {
            this.api = api;
            Bookmark = GameDataService.BookmarkOrDefault(bookmark);
            Namespace = string.IsNullOrWhiteSpace(gameNamespace) ? DefaultNamespace : gameNamespace.Trim();
            path = $"/v1/game_code/apps/{Uri.EscapeDataString(appId)}/bookmarks/{Uri.EscapeDataString(Bookmark)}/code?"
                + ApiClient.QueryString(new[]
                {
                    ("target", Target),
                    ("format", GameDataSchema.Format.ToString(CultureInfo.InvariantCulture)),
                    ("namespace", Namespace),
                });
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
            var progress = Progress.Start("Generate Game Data Code", $"Bookmark {generator.Bookmark}", Progress.Options.Indefinite);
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

        /// <summary>
        /// Asks Toaba for the code generated from the bookmark's deploy and writes it into
        /// <paramref name="folder"/>. Returns the code and whether any file changed.
        /// </summary>
        public async Awaitable<(GameDataCode Code, bool Changed)> GenerateAsync(string folder, CancellationToken cancellation = default)
        {
            var code = await api.SendAsync<GameDataCode>("GET", path, cancellation: cancellation);
            return (code, Write(folder, code?.Files));
        }

        /// <summary>
        /// Writes <paramref name="files"/> into <paramref name="folder"/> and deletes the generated
        /// files they don't name, with their .meta and the folders left empty. Other files, and the
        /// .meta of each file that stays, are kept. Writes nothing when a path isn't a generated
        /// file inside the folder. Returns whether anything was written or deleted.
        /// </summary>
        internal static bool Write(string folder, IReadOnlyList<GameDataCodeFile> files)
        {
            if (files == null || files.Count == 0 || files.Any(file => file?.Content == null))
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Toaba's answer has no game data code. Nothing was written.");
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var targets = new Dictionary<string, string>();
            foreach (var file in files)
            {
                var target = file.Path == null ? null : Path.GetFullPath(Path.Combine(root, file.Path));
                if (target == null || !target.StartsWith(root, StringComparison.Ordinal) || !target.EndsWith(Generated, StringComparison.Ordinal))
                    throw new ToabaException(
                        ErrorCodes.UnexpectedResponse,
                        $"Toaba's answer names \"{file.Path}\", which isn't a {Generated} file inside {folder}. Nothing was written.");
                targets[target] = file.Content;
            }

            var changed = false;
            foreach (var target in targets)
            {
                var bytes = Utf8.GetBytes(target.Value);
                // An unchanged file keeps its time, so Unity doesn't import it again.
                if (File.Exists(target.Key) && new FileInfo(target.Key).Length == bytes.Length
                    && File.ReadAllBytes(target.Key).AsSpan().SequenceEqual(bytes))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target.Key));
                File.WriteAllBytes(target.Key, bytes);
                changed = true;
            }
            foreach (var file in Directory.GetFiles(root, "*" + Generated, SearchOption.AllDirectories))
            {
                if (!file.EndsWith(Generated, StringComparison.Ordinal) || targets.ContainsKey(file))
                    continue;
                File.Delete(file);
                File.Delete(file + ".meta");
                changed = true;
                for (var directory = Path.GetDirectoryName(file);
                     directory.Length >= root.Length && !Directory.EnumerateFileSystemEntries(directory).Any();
                     directory = Path.GetDirectoryName(directory))
                {
                    Directory.Delete(directory);
                    File.Delete(directory + ".meta");
                }
            }
            return changed;
        }

        /// <summary>What a failed generation means and what to do about it.</summary>
        internal string Explain(Exception error)
        {
            var toaba = error as ToabaException;
            switch (toaba?.Code)
            {
                case ErrorCodes.NotFound:
                    return $"Bookmark {Bookmark} has no deploy. Deploy the catalog to it first, or set another bookmark in {Settings}.";
                case ErrorCodes.NamesClash:
                    var clashes = (toaba.Body?["clashes"] as JArray)?.Select(clash => "- " + clash) ?? Enumerable.Empty<string>();
                    return "Some names in the catalog become the same name in C#. Rename one of each, deploy, and generate again:\n"
                        + string.Join("\n", clashes);
                case ErrorCodes.ValidationFailed when toaba.FieldErrors.TryGetValue("namespace", out var messages):
                    return $"The namespace {Namespace} was refused: {string.Join(", ", messages)}. Change it under Game data in {Settings}.";
                case ErrorCodes.Unauthenticated:
                case ErrorCodes.Forbidden:
                    return $"Toaba refused the app ID or publishable key. Check them in {Settings}.";
                default:
                    return $"Couldn't generate the game data code ({toaba?.Code ?? error.GetType().Name}). Try again.\n\n{error.Message}";
            }
        }
    }

    /// <summary>The code generated from a bookmark's deploy.</summary>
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
