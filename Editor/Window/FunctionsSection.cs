using System;
using System.IO;
using System.Linq;
using Unity.CodeEditor;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// The functions project, the channel its functions deploy to, whether that channel runs the
    /// project's build, and deploying it.
    /// </summary>
    internal sealed class FunctionsSection
    {
        public const string About = "Your server code. Deploy runs it on a channel. The C# methods your game invokes it with, e.g. Summons.SummonAsync(), stay up to date as you edit the project.";

        readonly Action repaint;
        readonly Remote<Choices<string>> channels;
        readonly Remote<ChannelFunctions> served;
        readonly ResultLine result = new ResultLine("Toaba.Functions.Result");
        (string Project, string Problem) found;

        public FunctionsSection(Action repaint)
        {
            this.repaint = repaint;
            channels = new Remote<Choices<string>>(
                async appId => new Choices<string>(await FunctionsDeploy.ChannelsAsync(EditorLogin.Current, appId), channel => channel), repaint);
            served = new Remote<ChannelFunctions>(
                key =>
                {
                    var (appId, channel) = ToabaWindow.Split(key);
                    return FunctionsDeploy.ReadAsync(EditorLogin.Current, appId, channel);
                },
                repaint);
        }

        public void Draw(ToabaSettings settings, bool appListed)
        {
            var appId = appListed ? settings.AppId.Trim() : null;
            channels.For(appId);
            if (!appListed)
            {
                WindowGui.Muted("Pick an app above to deploy its functions.");
                return;
            }

            var project = settings.FunctionsProject is { Length: > 0 } set ? set : null;
            if (project != null && found.Project != project)
                found = (project, FunctionsProject.Problem(project));
            if (project == null || found.Problem != null)
                DrawNew(settings, project == null ? null : found.Problem);
            else
                DrawProject(settings, appId, project);
            WindowGui.Result(result);
        }

        void DrawNew(ToabaSettings settings, string problem)
        {
            if (problem == null)
                WindowGui.Muted(
                    "Functions are a .NET project in Assets/Functions, which Unity leaves out of the game. Create one with a sample function and the game data types, or use the one you have.");
            else
                WindowGui.Notice(problem, MessageType.Warning);
            GUILayout.Space(8);
            WindowGui.Row(() =>
            {
                using (new EditorGUI.DisabledScope(!EditorJob.Idle))
                {
                    if (WindowGui.Secondary("Use existing…"))
                        EditorApplication.delayCall += () => PickProject(settings);
                    if (WindowGui.Primary("Create project"))
                        Create(settings);
                }
            });
        }

        void DrawProject(ToabaSettings settings, string appId, string project)
        {
            var channel = settings.FunctionsChannel;
            WindowGui.Value(
                "Project", Shown(project),
                ("Open", () => Open(project)),
                ("Show in folder", () => EditorUtility.RevealInFinder(Path.GetFullPath(project))),
                ("Change…", () => EditorApplication.delayCall += () => PickProject(settings)));
            var index = channels.Value?.Items.IndexOf(channel) ?? -1;
            WindowGui.Dropdown(
                "Channel", channels.Value, index, channels.Value != null ? "Pick a channel…" : channels.Waiting("the channels"),
                picked => Pick(settings, picked));
            served.For(index >= 0 ? $"{appId}/{channel}" : null);
            var check = FunctionsWatch.LastCheck(project);
            DrawServed(check, FunctionsWatch.LastBuild(project), channel, index >= 0);
            if (check?.Problem is { } problem)
                WindowGui.Notice(
                    $"The functions project didn't build. Your game keeps the invocations of the last build that worked.\n{problem}", MessageType.Warning);

            GUILayout.Space(8);
            WindowGui.Row(() =>
            {
                using (new EditorGUI.DisabledScope(!EditorJob.Idle || index < 0))
                    if (WindowGui.Primary($"Deploy to {channel}"))
                        Deploy(appId, channel, project);
            });
        }

        void DrawServed(FunctionsCheck check, FunctionsBuild build, string channel, bool listed)
        {
            if (!listed || served.Value is not { } functions)
            {
                WindowGui.Line(
                    channels.Error != null ? $"Couldn't read the app's channels. {channels.Error}"
                    : channels.Value == null ? channels.Waiting("the channels")
                    : !listed ? $"The app has no channel {channel}. Pick one of its channels."
                    : served.Error != null ? $"Couldn't read what the channel runs. {served.Error}"
                    : served.Waiting("what the channel runs"),
                    Reload);
                return;
            }

            WindowGui.Line(Line(check, build, functions), Reload);
            if (functions.Pending is { } pending && !(pending.State == FunctionsDeploy.Failed && result.Failed))
                WindowGui.Notice(
                    PendingLine(pending, DateTimeOffset.UtcNow), pending.State == FunctionsDeploy.Failed ? MessageType.Warning : MessageType.Info);
        }

        /// <summary>The functions the project holds, and whether the channel runs the project's build.</summary>
        internal static string Line(FunctionsCheck check, FunctionsBuild build, ChannelFunctions read)
        {
            var runs = $"channel <b>{read.Channel}</b> {Runs(check, build, read.Serving)}"
                       + (read.Own?.Serving == null && read.Main != null ? $", from {PlayersService.MainChannel}." : ".");
            return check?.Count is { } count
                ? $"<b>{FunctionsProject.Count(count)}</b> in the project · {runs}"
                : char.ToUpperInvariant(runs[0]) + runs.Substring(1);
        }

        static string Runs(FunctionsCheck check, FunctionsBuild build, Deployment serving) =>
            serving == null ? "has no functions deployed yet"
            : serving.BundleSha256 != build?.Sha256 ? "runs another build"
            : build.Sources < (check?.Sources ?? build.Sources) ? "runs an older build"
            : "runs this build";

        internal static string PendingLine(Deployment pending, DateTimeOffset now) => pending.State == FunctionsDeploy.Failed
            ? $"Functions {FunctionsDeploy.Short(pending.BundleSha256)} failed to start {WindowGui.Ago(now - pending.CreateTime)}:\n{FunctionsDeploy.Reason(pending)}"
            : $"Functions {FunctionsDeploy.Short(pending.BundleSha256)} are deploying, started {WindowGui.Ago(now - pending.CreateTime)}.";

        void Reload()
        {
            found = default;
            channels.Reload();
            served.Reload();
            FunctionsWatch.Check(force: true);
        }

        void Pick(ToabaSettings settings, string channel)
        {
            ToabaWindow.SetSetting(settings, "functionsChannel", channel);
            repaint();
        }

        void PickProject(ToabaSettings settings)
        {
            var root = Directory.GetCurrentDirectory();
            var picked = EditorUtility.OpenFolderPanel("Your functions project", root, "");
            if (string.IsNullOrEmpty(picked))
                return;
            try
            {
                ToabaWindow.SetSetting(settings, "functionsProject", FunctionsProject.Use(root, picked));
                found = default;
                result.Set(false, null);
                AssetDatabase.Refresh();
                FunctionsWatch.Check();
            }
            catch (InvalidOperationException error)
            {
                result.Set(true, error.Message);
            }
            repaint();
        }

        static string Shown(string project) =>
            (project.StartsWith("Assets/", StringComparison.Ordinal) || project.StartsWith("Packages/", StringComparison.Ordinal)
                ? project
                : Path.Combine(Path.GetFileName(Directory.GetCurrentDirectory()), project)).Replace('\\', '/');

        static void Open(string project) =>
            CodeEditor.CurrentEditor.OpenProject(
                Directory.EnumerateFiles(project, "*.cs").OrderBy(file => file).FirstOrDefault() is { } file
                    ? Path.GetFullPath(file)
                    : Path.GetFullPath(project));

        async void Create(ToabaSettings settings)
        {
            result.Set(false, null);
            var (failed, line) = await EditorJob.RunAsync("Create Functions Project", "Writing the project", async cancellation =>
            {
                FunctionsProject.Create(Directory.GetCurrentDirectory());
                ToabaWindow.SetSetting(settings, "functionsProject", FunctionsProject.Created);
                found = default;
                var created = $"Toaba created the functions project in {FunctionsProject.Created} with a sample function in {FunctionsProject.Sample}";
                const string open = "Open opens it in your code editor.";
                var types = FunctionsProject.TypesFolder(FunctionsProject.Created).Replace('\\', '/');
                var generator = new GameDataGenerator(EditorLogin.Current, settings.AppId, settings.GameDataBookmark, settings.GameDataNamespace);
                try
                {
                    await generator.GenerateAsync(types, cancellation);
                    return $"{created} and the game data types in {types}. {open}";
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    return $"{created}. {open}\n{generator.Explain(error)}\nGenerate code under Game data then writes the types into {types}.";
                }
            }, error => error.Message);
            result.Set(failed, line);
            AssetDatabase.Refresh();
            repaint();
            FunctionsWatch.Check();
        }

        async void Deploy(string appId, string channel, string project)
        {
            result.Set(false, null);
            string carryOn = null;
            var (failed, line) = await EditorJob.RunAsync(FunctionsDeploy.Title, $"Building {project}", async cancellation =>
            {
                var temp = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject());
                try
                {
                    var edited = FunctionsProject.LastEdit(project);
                    var (bundle, description) = await FunctionsProject.PublishAsync(project, temp, cancellation);
                    FunctionsWatch.Built(project, edited, bundle.Sha256);
                    var deployed = await FunctionsDeploy.DeployAsync(EditorLogin.Current, appId, channel, bundle, EditorJob.Step, uploaded =>
                    {
                        carryOn = uploaded;
                        result.Keep(false, uploaded);
                    }, cancellation);
                    return deployed + "\n" + FunctionsWatch.Write(project, edited, description).Line;
                }
                finally
                {
                    FunctionsProject.Delete(temp);
                }
            }, FunctionsDeploy.Explain);
            result.Set(failed, line ?? carryOn);
            served.Reload();
            repaint();
            FunctionsWatch.Check();
        }
    }
}
