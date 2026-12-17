using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// Keeps the function invocations up to date with the functions project, as Unity keeps scripts
    /// compiled: when the editor loads, and when Unity imports the project's files or, for a project
    /// it doesn't import, when the editor gets focus, a project changed since its last check builds in
    /// the background and its invocations are written again. A failed build leaves them as they were.
    /// </summary>
    [InitializeOnLoad]
    internal static class FunctionsWatch
    {
        const string CheckKey = "Toaba.Functions.Check";
        const string BuildKey = "Toaba.Functions.Build";

        static FunctionsCheck check = Load<FunctionsCheck>(CheckKey);
        static FunctionsBuild build = Load<FunctionsBuild>(BuildKey);
        static bool running;
        static bool again;

        /// <summary>Raised when a check ends.</summary>
        public static event Action Checked;

        static FunctionsWatch()
        {
            if (Application.isBatchMode)
                return;
            EditorApplication.focusChanged += focused =>
            {
                if (focused && Project() is { } project && !FunctionsProject.Imported(project))
                    Check();
            };
            EditorApplication.delayCall += () => Check();
        }

        internal static string Project() => ToabaSettings.Load()?.FunctionsProject is { Length: > 0 } set ? set : null;

        /// <summary>Whether Unity imported, deleted or moved a file of the project.</summary>
        internal static bool Touched(string project, IEnumerable<string> assets) =>
            project != null && assets.Any(asset => asset.StartsWith(project + "/", StringComparison.Ordinal));

        /// <summary>The project's last check, or null when it had none.</summary>
        public static FunctionsCheck LastCheck(string project) => check?.Project == project ? check : null;

        /// <summary>The project's last build for a deploy, or null when it had none.</summary>
        public static FunctionsBuild LastBuild(string project) => build?.Project == project ? build : null;

        internal static bool Stale(FunctionsCheck last, DateTime edited, bool generated) => last == null || !generated || edited > last.Sources;

        /// <summary>
        /// Builds the project set and writes its invocations, when it changed since its last check or
        /// when <paramref name="force"/>. A check asked for while one runs follows it.
        /// </summary>
        public static async void Check(bool force = false)
        {
            if (running)
            {
                again = true;
                return;
            }
            var project = Project();
            if (Application.isBatchMode || project == null || !EditorJob.Idle || FunctionsProject.Problem(project) != null)
                return;
            var edited = FunctionsProject.LastEdit(project);
            if (!force && !Stale(LastCheck(project), edited, File.Exists(FunctionsGenerator.Generated)))
                return;

            running = true;
            var (failed, line) = await EditorJob.RunAsync(FunctionsGenerator.Title, $"Building {project}", async cancellation =>
            {
                var (changed, written) = Write(project, edited, await FunctionsProject.DescribeAsync(project, cancellation));
                return changed ? written : null;
            }, error => error.Message);
            if (failed)
                Keep(new FunctionsCheck { Project = project, Sources = edited, Count = LastCheck(project)?.Count, Problem = FirstError(line) });
            running = false;
            Checked?.Invoke();
            if (again)
            {
                again = false;
                Check();
            }
        }

        /// <summary>Writes the invocations a build of the sources as of <paramref name="edited"/> described, and keeps that check.</summary>
        public static (bool Changed, string Line) Write(string project, DateTime edited, JObject description)
        {
            var written = FunctionsGenerator.Write(description, project);
            Keep(new FunctionsCheck { Project = project, Sources = edited, Count = FunctionsGenerator.Count(description) });
            return written;
        }

        /// <summary>Keeps the SHA-256 of the build of the sources as of <paramref name="edited"/>, to tell whether a channel runs it.</summary>
        public static void Built(string project, DateTime edited, string sha256) =>
            Save(BuildKey, build = new FunctionsBuild { Project = project, Sources = edited, Sha256 = sha256 });

        /// <summary>The first compiler error of a failed build, or else the first line of what went wrong.</summary>
        internal static string FirstError(string failure)
        {
            var lines = failure.Split('\n').Where(line => line.Trim().Length > 0).ToList();
            return lines[Math.Min(1, lines.Count - 1)].Trim();
        }

        static void Keep(FunctionsCheck kept) => Save(CheckKey, check = kept);

        static T Load<T>(string key) where T : class =>
            EditorUserSettings.GetConfigValue(key) is { Length: > 0 } json ? JsonConvert.DeserializeObject<T>(json) : null;

        static void Save(string key, object value) => EditorUserSettings.SetConfigValue(key, JsonConvert.SerializeObject(value));
    }

    internal sealed class FunctionsImports : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var assets = imported.Concat(deleted).Concat(moved).Concat(movedFrom).ToList();
            EditorApplication.delayCall += () =>
            {
                if (FunctionsWatch.Touched(FunctionsWatch.Project(), assets))
                    FunctionsWatch.Check();
            };
        }
    }

    /// <summary>What the last build of the functions project found, kept in the Unity project's user settings.</summary>
    internal sealed class FunctionsCheck
    {
        public string Project { get; set; }

        /// <summary>When the sources built had last changed.</summary>
        public DateTime Sources { get; set; }

        /// <summary>The functions in the last build that worked, or null before one did.</summary>
        public int? Count { get; set; }

        /// <summary>Why the build failed, or null when it worked.</summary>
        public string Problem { get; set; }
    }

    /// <summary>The last build of the functions project for a deploy.</summary>
    internal sealed class FunctionsBuild
    {
        public string Project { get; set; }

        /// <summary>When the sources built had last changed.</summary>
        public DateTime Sources { get; set; }

        public string Sha256 { get; set; }
    }
}
