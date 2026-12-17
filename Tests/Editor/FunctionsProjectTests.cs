using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Toaba.Editor;

namespace Toaba.Tests
{
    public class FunctionsProjectTests
    {
        string root;

        [SetUp]
        public void SetUp() => root = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        void Put(string file, string content)
        {
            var target = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(target, content);
        }

        [Test]
        public void Creating_writes_a_project_in_Assets_that_Unity_leaves_out_and_dotnet_builds_into_Library()
        {
            var folder = FunctionsProject.Create(root);

            Assert.That(folder, Is.EqualTo(Path.Combine(root, "Assets/Functions")));
            Assert.That(Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal),
                Is.EqualTo(new[] { "Directory.Build.props", "Functions.asmdef", "Functions.csproj", "Greetings.cs" }));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Functions.csproj")),
                Does.Contain("<PackageReference Include=\"Toaba.Functions\" Version=\"0.4.0\" />"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Greetings.cs")), Does.Contain("[Function(\"hello\")]"));
            var assembly = JObject.Parse(File.ReadAllText(Path.Combine(folder, "Functions.asmdef")));
            Assert.That(((string)assembly["name"], (bool)assembly["autoReferenced"], (bool)assembly["noEngineReferences"]), Is.EqualTo(("Functions", false, true)));
            Assert.That(assembly["defineConstraints"].Values<string>(), Is.EqualTo(new[] { "TOABA_FUNCTIONS_PROJECT" }));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Directory.Build.props")), Does.Contain("<UseArtifactsOutput>true</UseArtifactsOutput>")
                .And.Contain("ProjectSettings/ProjectVersion.txt))/Library/Toaba/Functions</ArtifactsPath>"));
            Assert.That(FunctionsProject.Find(folder), Is.EqualTo(Path.Combine(folder, "Functions.csproj")));
        }

        [Test]
        public void Creating_where_a_Functions_folder_is_changes_nothing()
        {
            Put("Assets/Functions/Mine.cs", "// mine");

            var error = Assert.Throws<InvalidOperationException>(() => FunctionsProject.Create(root));

            Assert.That(error.Message, Does.StartWith("A folder Assets/Functions is already there."));
            Assert.That(Directory.GetFiles(Path.Combine(root, "Assets/Functions")).Select(Path.GetFileName), Is.EqualTo(new[] { "Mine.cs" }));
        }

        [Test]
        public void A_project_is_a_folder_with_one_csproj_and_anything_else_says_why_not()
        {
            Put("Functions/Functions.csproj", "<Project />");
            Put("two/A.csproj", "");
            Put("two/B.csproj", "");
            Put("empty/readme.txt", "");

            Assert.That(FunctionsProject.Find(Path.Combine(root, "Functions")), Is.EqualTo(Path.Combine(root, "Functions", "Functions.csproj")));
            Assert.That(FunctionsProject.Problem(Path.Combine(root, "Functions")), Is.Null);
            Assert.That(new[] { "two", "empty", "gone" }.Select(folder => FunctionsProject.Problem(Path.Combine(root, folder))), Is.EqualTo(new[]
            {
                $"{Path.Combine(root, "two")} holds several projects. Pick a folder that holds only your functions project.",
                $"{Path.Combine(root, "empty")} holds no .csproj. Pick the folder of your functions project.",
                $"{Path.Combine(root, "gone")} isn't there. Create the functions project, or use an existing one.",
            }));
        }

        [Test]
        public void A_picked_project_is_kept_relative_and_one_Unity_imports_gets_what_leaves_it_out_of_the_game()
        {
            var apart = new[] { "Functions", "Server/Functions", "Assets/Functions~", "Assets/.functions", "Packages/Tools~/Functions" };
            var imported = new[] { "Assets/Functions", "Assets/Server/Functions", "Packages/Functions" };
            foreach (var folder in apart.Concat(imported))
                Put(folder + "/Functions.csproj", "<Project />");
            Put("Assets/Mine/Functions.csproj", "<Project />");
            Put("Assets/Mine/Functions.asmdef", "{ \"name\": \"Mine\" }");

            Assert.That(apart.Concat(imported).Append("Assets/Mine").Select(folder => FunctionsProject.Use(root, Path.Combine(root, folder))),
                Is.EqualTo(apart.Concat(imported).Append("Assets/Mine")));
            Assert.That(apart.Select(Files), Is.All.EqualTo(new[] { "Functions.csproj" }));
            Assert.That(imported.Select(Files), Is.All.EqualTo(new[] { "Directory.Build.props", "Functions.asmdef", "Functions.csproj" }));
            Assert.That(imported.Select(folder => File.ReadAllText(Path.Combine(root, folder, "Functions.asmdef"))),
                Is.All.EqualTo(File.ReadAllText(Path.Combine(FunctionsProject.Create(Path.Combine(root, "new")), "Functions.asmdef"))));
            Assert.That(File.ReadAllText(Path.Combine(root, "Assets/Mine/Functions.asmdef")), Is.EqualTo("{ \"name\": \"Mine\" }"));

            string[] Files(string folder) =>
                Directory.GetFiles(Path.Combine(root, folder)).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void The_game_data_types_go_to_the_projects_GameData_folder()
        {
            Assert.That(new[] { "Functions", "../Server", "", null }.Select(FunctionsProject.TypesFolder),
                Is.EqualTo(new[] { Path.Combine("Functions", "GameData"), Path.Combine("../Server", "GameData"), null, null }));
        }

        [Test]
        public void A_bundle_zips_the_build_the_same_way_each_time_and_lists_its_functions()
        {
            Put("publish/functions.json", "{\"format\":1,\"level\":1,\"functions\":[\"hello\",\"levels/{level}/score\"]}");
            Put("publish/Functions.dll", "dll");
            Put("publish/runtimes/linux-x64/native.so", "so");
            var publish = Path.Combine(root, "publish");

            var bundle = FunctionsBundle.Pack(publish, Path.Combine(root, "one.zip"), "Functions");
            File.SetLastWriteTimeUtc(Path.Combine(publish, "Functions.dll"), DateTime.UtcNow.AddDays(-1));
            var again = FunctionsBundle.Pack(publish, Path.Combine(root, "two.zip"), "Functions");

            Assert.That(bundle.Functions, Is.EqualTo(new[] { "hello", "levels/{level}/score" }));
            Assert.That(bundle.Sha256, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(again.Sha256, Is.EqualTo(bundle.Sha256));
            using var archive = new ZipArchive(File.OpenRead(bundle.Zip));
            Assert.That(archive.Entries.Select(entry => entry.FullName),
                Is.EqualTo(new[] { "Functions.dll", "functions.json", "runtimes/linux-x64/native.so" }));
        }

        [Test]
        public void A_build_without_functions_json_needs_the_package()
        {
            Put("publish/Functions.dll", "dll");

            var error = Assert.Throws<InvalidOperationException>(
                () => FunctionsBundle.Pack(Path.Combine(root, "publish"), Path.Combine(root, "bundle.zip"), "Functions"));

            Assert.That(error.Message, Is.EqualTo(
                "The build of Functions produced no functions.json. The project needs a reference to the Toaba.Functions package."));
        }

        [Test]
        public void A_failed_build_shows_the_compilers_errors_once()
        {
            const string error = "/src/Functions/Scores.cs(12,5): error CS0103: The name 'gold' does not exist in the current context";
            var output = $"  Determining projects to restore...\n  {error} [/src/Functions/Functions.csproj]\n\nBuild FAILED.\n\n"
                         + $"    {error} [/src/Functions/Functions.csproj]\n    0 Warning(s)\n";

            Assert.That(FunctionsProject.Errors(new[] { output, "" }), Is.EqualTo(new[] { error }));
            var other = FunctionsProject.Errors(new[] { string.Concat(Enumerable.Range(1, 30).Select(line => $"line {line}\n")) }).ToList();
            Assert.That((other.Count, other[0], other[19]), Is.EqualTo((20, "line 11", "line 30")));
        }
    }
}
