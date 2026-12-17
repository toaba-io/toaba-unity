using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>Builds the functions project and writes the code the game calls its functions with.</summary>
    internal static class FunctionsGenerator
    {
        internal const string Folder = "Assets/Toaba/Generated/Functions";
        internal const string DotnetKey = "Toaba.Dotnet";
        const string Description = "Temp/ToabaFunctions.json";

        [MenuItem("Tools/Toaba/Generate Functions Code", true)]
        static bool CanRun() => GeneratorMenu.Idle;

        [MenuItem("Tools/Toaba/Generate Functions Code")]
        static void Run()
        {
            var project = ToabaSettings.Load()?.FunctionsProject?.Trim();
            if (string.IsNullOrEmpty(project))
            {
                var ask = $"Enter the path of your functions project in {GeneratorMenu.Settings}, then generate the functions code again.";
                if (EditorUtility.DisplayDialog("Toaba", ask, "Open Settings", "Cancel"))
                    SettingsService.OpenProjectSettings(ToabaSettingsProvider.Page);
                return;
            }

            GeneratorMenu.Run("Generate Functions Code", $"Building {project}", async cancellation =>
            {
                var description = await DescribeAsync(project, cancellation);
                var code = FunctionsCode.Write(description, Path.GetFileName(project.TrimEnd('/', '\\')));
                if (GeneratedCode.Write(Folder, new[] { ("Functions" + GeneratedCode.Extension, code) }))
                    AssetDatabase.Refresh();
                var raw = description["raw"].Values<string>().ToList();
                return $"Toaba generated the code to call {description["functions"].Count()} functions in {Folder}."
                       + (raw.Count == 0 ? "" : $" Left out, as they answer HTTP themselves: {string.Join(", ", raw)}.");
            }, error => error.Message);
        }

        /// <summary>Builds the project, which describes its functions into a file, and reads that.</summary>
        static async Task<JObject> DescribeAsync(string project, CancellationToken cancellation)
        {
            var description = Path.GetFullPath(Description);
            File.Delete(description);
            var start = new ProcessStartInfo(Dotnet())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in new[] { "build", project, "-nologo", "-v:q", "-clp:NoSummary", $"-p:ToabaFunctionsDescription={description}" })
                start.ArgumentList.Add(argument);

            using var build = new Process { StartInfo = start, EnableRaisingEvents = true };
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            build.Exited += (_, _) => exited.TrySetResult(true);
            try
            {
                build.Start();
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException(
                    $"Couldn't run {start.FileName}. Install the .NET SDK, or set where dotnet is in Preferences → Toaba.");
            }
            var output = Task.WhenAll(build.StandardOutput.ReadToEndAsync(), build.StandardError.ReadToEndAsync());
            using (cancellation.Register(() => build.Kill()))
                await exited.Task;
            cancellation.ThrowIfCancellationRequested();

            if (build.ExitCode != 0)
            {
                var lines = (await output).SelectMany(text => text.Split('\n')).Select(line => line.Trim()).Distinct().ToList();
                var errors = lines.Where(line => line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                throw new InvalidOperationException(
                    $"The build of {project} failed:\n\n" + string.Join("\n", (errors.Count > 0 ? errors : lines).Take(20)));
            }
            if (!File.Exists(description))
                throw new InvalidOperationException(
                    $"The build of {project} didn't describe its functions. Update its Toaba.Functions package, then generate again.");
            return JObject.Parse(File.ReadAllText(description));
        }

        // The one set in Preferences, or else where the SDK installs, since the editor's PATH often isn't the shell's.
        static string Dotnet()
        {
            var set = EditorPrefs.GetString(DotnetKey, "");
            if (set.Length > 0)
                return set;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return new[]
                {
                    Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? Path.Combine(root, "dotnet") : null,
                    Path.Combine(home, ".dotnet", "dotnet"),
                    "/usr/local/share/dotnet/dotnet",
                    "/usr/share/dotnet/dotnet",
                    "/usr/lib64/dotnet/dotnet",
                    Path.Combine(programs, "dotnet", "dotnet"),
                }
                .Where(path => path != null)
                .SelectMany(path => new[] { path, path + ".exe" })
                .FirstOrDefault(File.Exists) ?? "dotnet";
        }
    }
}
