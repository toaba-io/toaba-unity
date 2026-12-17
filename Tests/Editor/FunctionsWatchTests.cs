using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Toaba.Editor;

namespace Toaba.Tests
{
    public class FunctionsWatchTests
    {
        static readonly DateTime Start = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

        string project;

        [SetUp]
        public void SetUp() => project = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(project))
                Directory.Delete(project, true);
        }

        void Put(string file, int minutes)
        {
            var target = Path.Combine(project, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(target, "");
            File.SetLastWriteTimeUtc(target, Start.AddMinutes(minutes));
        }

        void Settle()
        {
            foreach (var folder in Directory.EnumerateDirectories(project, "*", SearchOption.AllDirectories).Append(project))
                Directory.SetLastWriteTimeUtc(folder, Start);
        }

        [Test]
        public void The_last_edit_is_the_newest_source_or_folder_outside_bin_and_obj_and_meta_files_dont_count()
        {
            Put("Functions.csproj", 1);
            Put("Greetings.cs", 2);
            Put("Shop/Offers.cs", 3);
            Put("GameData/Banner.g.cs", 4);
            Put("README.md", 50);
            Put("bin/Debug/Functions.dll", 60);
            Put("obj/project.assets.json", 60);
            Put("obj/Debug/Functions.AssemblyInfo.cs", 60);
            Put("Greetings.cs.meta", 70);
            Put("Shop.meta", 70);
            Put("Functions.asmdef.meta", 70);
            Settle();

            Assert.That(FunctionsProject.LastEdit(project), Is.EqualTo(Start.AddMinutes(4)));

            File.SetLastWriteTimeUtc(Path.Combine(project, "Functions.csproj"), Start.AddMinutes(5));
            Assert.That(FunctionsProject.LastEdit(project), Is.EqualTo(Start.AddMinutes(5)));

            Directory.SetLastWriteTimeUtc(Path.Combine(project, "Shop"), Start.AddMinutes(6));
            Assert.That(FunctionsProject.LastEdit(project), Is.EqualTo(Start.AddMinutes(6)));
        }

        [Test]
        public void Unity_importing_a_file_of_the_project_checks_it()
        {
            Assert.That(new[]
            {
                FunctionsWatch.Touched("Assets/Functions", new[] { "Assets/Toaba/Generated/Functions/Shop.g.cs", "Assets/Functions/Greetings.cs" }),
                FunctionsWatch.Touched("Assets/Functions", new[] { "Assets/Functions/GameData/Hero.g.cs" }),
                FunctionsWatch.Touched("Assets/Functions", new[] { "Assets/Functions", "Assets/FunctionsOld/Greetings.cs" }),
                FunctionsWatch.Touched("Functions", new[] { "Assets/Functions/Greetings.cs" }),
                FunctionsWatch.Touched(null, new[] { "Assets/Functions/Greetings.cs" }),
            }, Is.EqualTo(new[] { true, true, false, false, false }));
            Assert.That(new[] { "Assets/Functions", "Packages/Tools/Functions", "Functions", "Assets/Functions~", "Assets/.functions", "../Server" }
                .Select(FunctionsProject.Imported), Is.EqualTo(new[] { true, true, false, false, false, false }));
        }

        [Test]
        public void The_invocations_are_stale_when_the_project_changed_since_its_last_check_or_they_are_missing()
        {
            var check = new FunctionsCheck { Project = "Functions", Sources = Start, Count = 1 };

            Assert.That(new[]
            {
                FunctionsWatch.Stale(check, Start, true),
                FunctionsWatch.Stale(check, Start.AddSeconds(-1), true),
                FunctionsWatch.Stale(check, Start.AddSeconds(1), true),
                FunctionsWatch.Stale(check, Start, false),
                FunctionsWatch.Stale(null, Start, true),
            }, Is.EqualTo(new[] { false, false, true, true, true }));
        }

        [Test]
        public void A_failed_build_shows_its_first_error()
        {
            const string error = "/src/Functions/Scores.cs(12,5): error CS0103: The name 'gold' does not exist in the current context";

            Assert.That(new[]
            {
                FunctionsWatch.FirstError($"The build of Functions failed:\n\n{error}\n/src/Functions/Shop.cs(1,1): error CS1002: ; expected"),
                FunctionsWatch.FirstError("Couldn't run dotnet. Install the .NET SDK, or set where dotnet is in Preferences → Toaba."),
            }, Is.EqualTo(new[]
            {
                error,
                "Couldn't run dotnet. Install the .NET SDK, or set where dotnet is in Preferences → Toaba.",
            }));
        }
    }
}
