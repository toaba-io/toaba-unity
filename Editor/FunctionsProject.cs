using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>The functions project: creating it, and building it with the developer's own dotnet.</summary>
    internal static class FunctionsProject
    {
        internal const string DotnetKey = "Toaba.Dotnet";
        internal const string Created = "Assets/Functions";
        internal const string Types = "GameData";
        internal const string Sample = "Greetings.cs";
        const string Excluded = "Functions.asmdef";
        const string Props = "Directory.Build.props";
        const string PackageVersion = "0.7.0";
        const string Description = "Temp/ToabaFunctions.json";

        const string ProjectFile = @"<Project Sdk=""Microsoft.NET.Sdk"">

  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include=""Toaba.Functions"" Version=""" + PackageVersion + @""" />
  </ItemGroup>

</Project>
";

        const string ExcludedAssembly = @"{
    ""name"": ""Functions"",
    ""autoReferenced"": false,
    ""noEngineReferences"": true,
    ""defineConstraints"": [
        ""TOABA_FUNCTIONS_PROJECT""
    ]
}
";

        const string BuildProps = @"<Project>

  <PropertyGroup>
    <UseArtifactsOutput>true</UseArtifactsOutput>
    <ArtifactsPath>$([MSBuild]::GetDirectoryNameOfFileAbove($(MSBuildThisFileDirectory), ProjectSettings/ProjectVersion.txt))/Library/Toaba/Functions</ArtifactsPath>
  </PropertyGroup>

</Project>
";

        const string SampleFunction = @"using Toaba.Functions;

public static class Greetings
{
    [Function(""hello"")]
    public static string Hello(string name, FunctionContext context)
    {
        context.Log($""Greeting {name}"");
        return $""Hello {name}, you are player {context.PlayerId}"";
    }
}
";

        /// <summary>Writes a project file and a sample function into a new folder Assets/Functions of the Unity project in <paramref name="root"/>, kept out of the game, and answers the folder.</summary>
        public static string Create(string root)
        {
            var folder = Path.Combine(root, Created);
            if (Directory.Exists(folder))
                throw new InvalidOperationException(
                    $"A folder {Created} is already there. Pick it with Use existing, or rename it and create the project again.");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Functions.csproj"), ProjectFile);
            File.WriteAllText(Path.Combine(folder, Sample), SampleFunction);
            Exclude(folder);
            return folder;
        }

        /// <summary>
        /// Adds what the folder lacks of an assembly definition Unity never compiles and the props
        /// that put dotnet's builds in the Unity project's Library.
        /// </summary>
        static void Exclude(string folder)
        {
            foreach (var (name, content) in new[] { (Excluded, ExcludedAssembly), (Props, BuildProps) })
                if (!File.Exists(Path.Combine(folder, name)))
                    File.WriteAllText(Path.Combine(folder, name), content);
        }

        /// <summary>Whether Unity imports the folder, given relative to the Unity project.</summary>
        public static bool Imported(string relative)
        {
            var names = relative.Replace('\\', '/').Split('/');
            return names[0] is "Assets" or "Packages"
                   && !names.Any(name => name.EndsWith("~", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal));
        }

        /// <summary>The folder the game data types go to in the project, or null when no project is set.</summary>
        public static string TypesFolder(string project) => string.IsNullOrEmpty(project) ? null : Path.Combine(project, Types);

        /// <summary>The picked folder relative to the Unity project in <paramref name="root"/>, once it holds one project. A folder Unity imports gets what keeps it out of the game.</summary>
        public static string Use(string root, string picked)
        {
            var relative = Path.GetRelativePath(root, picked).Replace('\\', '/');
            Find(picked);
            if (Imported(relative))
                Exclude(picked);
            return relative;
        }

        /// <summary>Why the folder isn't a functions project, or null when it is one.</summary>
        public static string Problem(string folder)
        {
            try
            {
                Find(folder);
                return null;
            }
            catch (InvalidOperationException error)
            {
                return error.Message;
            }
        }

        /// <summary>The one .csproj in the folder.</summary>
        public static string Find(string folder)
        {
            if (!Directory.Exists(folder))
                throw new InvalidOperationException($"{folder} isn't there. Create the functions project, or use an existing one.");
            var projects = Directory.GetFiles(folder, "*.csproj");
            return projects.Length switch
            {
                1 => projects[0],
                0 => throw new InvalidOperationException($"{folder} holds no .csproj. Pick the folder of your functions project."),
                _ => throw new InvalidOperationException($"{folder} holds several projects. Pick a folder that holds only your functions project."),
            };
        }

        /// <summary>
        /// When the project's sources last changed: its .cs files, its project file and its folders,
        /// whose time moves when a file is added or deleted. Builds in bin and obj and Unity's .meta files don't count.
        /// </summary>
        public static DateTime LastEdit(string project) =>
            new FileSystemEnumerable<DateTime>(
                    project, (ref FileSystemEntry entry) => entry.LastWriteTimeUtc.UtcDateTime,
                    new EnumerationOptions { RecurseSubdirectories = true })
                {
                    ShouldRecursePredicate = (ref FileSystemEntry entry) => !Built(entry.FileName),
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
                        ? !Built(entry.FileName)
                        : entry.FileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                          || entry.FileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase),
                }
                .Append(Directory.GetLastWriteTimeUtc(project))
                .Max();

        static bool Built(ReadOnlySpan<char> folder) =>
            folder.Equals("bin", StringComparison.Ordinal) || folder.Equals("obj", StringComparison.Ordinal);

        internal static string Count(int functions) => functions == 1 ? "1 function" : $"{functions} functions";

        static string Name(string csproj) => Path.GetFileNameWithoutExtension(csproj);

        /// <summary>Builds the project, which describes its functions into a file, and reads that.</summary>
        public static Task<JObject> DescribeAsync(string project, CancellationToken cancellation)
        {
            var csproj = Find(project);
            return DescribedBuildAsync(csproj, cancellation, "build", csproj, "-nologo", "-v:q", "-clp:NoSummary");
        }

        /// <summary>
        /// Publishes the project in Release, as Toaba runs it, into <paramref name="temp"/>, and zips the
        /// build there. Its functions are described too.
        /// </summary>
        public static async Task<(FunctionsBundle Bundle, JObject Description)> PublishAsync(
            string project, string temp, CancellationToken cancellation)
        {
            var csproj = Find(project);
            var output = Path.Combine(temp, "publish");
            var description = await DescribedBuildAsync(
                csproj, cancellation, "publish", csproj, "--configuration", "Release", "--nologo", "--output", output);
            var bundle = await Task.Run(() => FunctionsBundle.Pack(output, Path.Combine(temp, "bundle.zip"), Name(csproj)), cancellation);
            return (bundle, description);
        }

        /// <summary>Deletes a folder of the project's Temp, leaving it when it can't.</summary>
        public static void Delete(string temp)
        {
            try
            {
                FileUtil.DeleteFileOrDirectory(temp);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }

        static async Task<JObject> DescribedBuildAsync(string csproj, CancellationToken cancellation, params string[] arguments)
        {
            var description = Path.GetFullPath(Description);
            File.Delete(description);
            await DotnetAsync(Name(csproj), cancellation, arguments.Append($"-p:ToabaFunctionsDescription={description}"));
            return File.Exists(description)
                ? JObject.Parse(File.ReadAllText(description))
                : throw new InvalidOperationException(
                    $"The build of {Name(csproj)} didn't describe its functions. Update its Toaba.Functions package, then try again.");
        }

        static async Task DotnetAsync(string name, CancellationToken cancellation, IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo(Dotnet())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            using var run = new Process { StartInfo = start, EnableRaisingEvents = true };
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            run.Exited += (_, _) => exited.TrySetResult(true);
            try
            {
                run.Start();
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException(
                    $"Couldn't run {start.FileName}. Install the .NET SDK, or set where dotnet is in Preferences → Toaba.");
            }
            var output = Task.WhenAll(run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
            using (cancellation.Register(() => run.Kill()))
                await exited.Task;
            cancellation.ThrowIfCancellationRequested();

            if (run.ExitCode != 0)
                throw new InvalidOperationException($"The build of {name} failed:\n\n" + string.Join("\n", Errors(await output)));
        }

        // The compiler's errors, each once and without the project's path, or else the output's last lines.
        internal static IEnumerable<string> Errors(IEnumerable<string> output)
        {
            var lines = output.SelectMany(text => text.Split('\n')).Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
            var errors = lines
                .Where(line => line.Contains(": error "))
                .Select(line => line.EndsWith(".csproj]", StringComparison.Ordinal) && line.LastIndexOf(" [", StringComparison.Ordinal) is var at && at > 0
                    ? line.Substring(0, at)
                    : line)
                .Distinct()
                .ToList();
            return errors.Count > 0 ? errors : lines.Skip(Math.Max(0, lines.Count - 20));
        }

        // The one set in Preferences, or else where the SDK or mise installs, since the editor's PATH often isn't the shell's.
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
                    Path.Combine(home, ".local", "share", "mise", "dotnet-root", "dotnet"),
                }
                .Where(path => path != null)
                .SelectMany(path => new[] { path, path + ".exe" })
                .FirstOrDefault(File.Exists) ?? "dotnet";
        }
    }

    /// <summary>A published build, zipped as Toaba takes it, with the functions its functions.json lists.</summary>
    internal sealed class FunctionsBundle
    {
        const string Manifest = "functions.json";
        static readonly DateTimeOffset ZipTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

        /// <summary>The zip's path.</summary>
        public readonly string Zip;

        public readonly string Sha256;
        public readonly IReadOnlyList<string> Functions;

        FunctionsBundle(string zip, IReadOnlyList<string> functions)
        {
            Zip = zip;
            Functions = functions;
            using var stream = File.OpenRead(zip);
            Sha256 = Crypto.Hex(Crypto.Sha256(stream));
        }

        /// <summary>Zips the folder <c>dotnet publish</c> wrote into <paramref name="zip"/>. The same files make the same zip, so a build already serving is found.</summary>
        public static FunctionsBundle Pack(string publish, string zip, string name)
        {
            var manifest = Path.Combine(publish, Manifest);
            if (!File.Exists(manifest))
                throw new InvalidOperationException(
                    $"The build of {name} produced no {Manifest}. The project needs a reference to the Toaba.Functions package.");
            var functions = JObject.Parse(File.ReadAllText(manifest))["functions"].Values<string>().ToList();
            using (var archive = new ZipArchive(File.Create(zip), ZipArchiveMode.Create))
            {
                var files = Directory.EnumerateFiles(publish, "*", SearchOption.AllDirectories)
                    .Select(file => (Name: Path.GetRelativePath(publish, file).Replace('\\', '/'), File: file))
                    .OrderBy(file => file.Name, StringComparer.Ordinal);
                foreach (var (entryName, file) in files)
                {
                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    entry.LastWriteTime = ZipTime;
                    using var into = entry.Open();
                    using var from = File.OpenRead(file);
                    from.CopyTo(into);
                }
            }
            return new FunctionsBundle(zip, functions);
        }
    }
}
