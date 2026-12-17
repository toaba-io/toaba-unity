using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Editor;
using Toaba.Http;

namespace Toaba.Tests
{
    public class GameDataGeneratorTests
    {
        LoginFixture fixture;
        TestServer server;
        EditorLogin login;
        string folder;

        [SetUp]
        public void SetUp()
        {
            fixture = new LoginFixture();
            server = fixture.Server;
            fixture.Keep("test", 60);
            login = fixture.NewLogin();
            folder = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"), "Generated");
        }

        [TearDown]
        public void TearDown()
        {
            fixture.Dispose();
            var parent = Path.GetDirectoryName(folder);
            if (Directory.Exists(parent))
                Directory.Delete(parent, true);
        }

        GameDataGenerator Generator(string bookmark = "production", string gameNamespace = null) =>
            new GameDataGenerator(login, "app_1", bookmark, gameNamespace);

        void AnswerChannel(string id, string effectiveBookmark) => server.Answer(
            200,
            $"{{\"data\":{{\"id\":\"{id}\",\"bookmark\":null,\"effective_bookmark\":"
            + (effectiveBookmark == null ? "null" : $"\"{effectiveBookmark}\"")
            + ",\"update_time\":\"2026-12-01T10:00:00Z\"}}");

        void AnswerFiles(params (string Path, string Content)[] files) => server.Answer(
            200,
            Json.Serialize(new
            {
                Data = new
                {
                    Target = "csharp",
                    Format = 1,
                    Bookmark = "production",
                    DefinitionsSha256 = "7ab1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b1",
                    Files = files.Select(file => new { file.Path, file.Content }),
                },
            }),
            ("Cache-Control", "no-store"));

        void Put(string file, string content)
        {
            var target = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(target, content);
        }

        string Read(string file) => File.ReadAllText(Path.Combine(folder, file));

        // Every file under the folder, relative to it, with its content.
        Dictionary<string, string> Contents() => Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(file => file.Substring(folder.Length + 1).Replace('\\', '/'), File.ReadAllText)
            : new Dictionary<string, string>();

        [Test]
        public async Task A_generation_reads_the_bookmark_main_serves_unless_one_is_set_and_asks_for_its_code_with_the_login()
        {
            AnswerChannel("main", "live");
            AnswerFiles(("GameData.g.cs", "// one"));
            AnswerFiles(("GameData.g.cs", "// two"));

            await Generator(" ").GenerateAsync(folder);
            await Generator(" staging ", "My.Game").GenerateAsync(folder);

            var requests = server.Requests;
            Assert.That(requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
            {
                ("GET", "/v1/game_data/apps/app_1/channels/main"),
                ("GET", "/v1/game_code/apps/app_1/bookmarks/live/code"),
                ("GET", "/v1/game_code/apps/app_1/bookmarks/staging/code"),
            }));
            var queries = requests.Where(request => request.Path.EndsWith("/code")).Select(request => ApiClient.ParseQuery(request.Target));
            Assert.That(queries.Select(query => (query["target"], query["format"], query["namespace"])), Is.EqualTo(new[]
            {
                ("csharp", "1", "GameDefinitions"),
                ("csharp", "1", "My.Game"),
            }));
            Assert.That(requests.Select(request => request.Headers["Authorization"]), Is.All.EqualTo("Bearer toaba_oat_test"));
            Assert.That(requests.Select(request => request.Headers.ContainsKey("apikey")), Is.All.False);
        }

        [Test]
        public async Task A_game_that_reads_nothing_yet_or_a_bookmark_without_a_deploy_is_explained()
        {
            server.AnswerNotFound();
            AnswerChannel("main", null);
            AnswerChannel("main", "live");
            server.AnswerNotFound();
            server.AnswerNotFound();
            var main = Generator(null);
            var staging = Generator("staging");

            var noMain = await Expect.Throws<ToabaException>(async () => await main.GenerateAsync(folder));
            var nothingServed = await Expect.Throws<ToabaException>(async () => await main.GenerateAsync(folder));
            var servedWithoutDeploy = await Expect.Throws<ToabaException>(async () => await main.GenerateAsync(folder));
            var noDeploy = await Expect.Throws<ToabaException>(async () => await staging.GenerateAsync(folder));

            Assert.That(new[] { noMain, nothingServed, servedWithoutDeploy, noDeploy }.Select(error => error.Code), Is.All.EqualTo(ErrorCodes.NotFound));
            Assert.That(new[] { noMain, nothingServed, servedWithoutDeploy }.Select(main.Explain), Is.All.EqualTo(GameDataGenerator.NothingServed));
            Assert.That(staging.Explain(noDeploy), Is.EqualTo(
                "Bookmark staging has no deploy yet. Deploy game data to it in the dashboard, or pick What your game reads in the Toaba window."));
            Assert.That(server.Requests.Count, Is.EqualTo(5));
            Assert.That(Directory.Exists(folder), Is.False);
        }

        [Test]
        public async Task The_answers_files_are_written_into_the_folder_and_an_unchanged_answer_changes_nothing()
        {
            AnswerFiles(("GameData.g.cs", "namespace GameDefinitions { }\n"), ("Values/Hero.g.cs", "// two\n"));
            AnswerFiles(("GameData.g.cs", "namespace GameDefinitions { }\n"), ("Values/Hero.g.cs", "// two\n"));

            var (code, changed) = await Generator().GenerateAsync(folder);

            Assert.That(Contents(), Is.EqualTo(new Dictionary<string, string>
            {
                ["GameData.g.cs"] = "namespace GameDefinitions { }\n",
                ["Values/Hero.g.cs"] = "// two\n",
            }));
            Assert.That((code.Bookmark, code.Files.Count, changed), Is.EqualTo(("production", 2, true)));
            Assert.That((await Generator().GenerateAsync(folder)).Changed, Is.False);
        }

        [Test]
        public async Task The_code_is_also_written_into_the_functions_project_with_one_request()
        {
            var functions = Path.Combine(Path.GetDirectoryName(folder), "Functions", "GameData");
            Directory.CreateDirectory(functions);
            File.WriteAllText(Path.Combine(functions, "Old.g.cs"), "// old");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(functions), "Greetings.cs"), "// mine");
            AnswerFiles(("GameData.g.cs", "// code\n"), ("Values/Hero.g.cs", "// hero\n"));

            var (_, changed) = await new GameDataGenerator(login, "app_1", "production", null, functions).GenerateAsync(folder);

            var written = Directory.GetFiles(functions, "*", SearchOption.AllDirectories)
                .ToDictionary(file => file.Substring(functions.Length + 1).Replace('\\', '/'), File.ReadAllText);
            Assert.That(written, Is.EqualTo(Contents()));
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(functions), "Greetings.cs")), Is.EqualTo("// mine"));
            Assert.That((changed, server.Requests.Count), Is.EqualTo((true, 1)));
        }

        [Test]
        public async Task Generated_files_the_answer_doesnt_name_are_deleted_and_every_other_file_is_kept()
        {
            Put("GameData.g.cs", "// old");
            Put("GameData.g.cs.meta", "guid: kept");
            Put("Old.g.cs", "// old");
            Put("Old.g.cs.meta", "guid: old");
            Put("Gone/Old.g.cs", "// old");
            Put("Gone/Old.g.cs.meta", "guid: gone");
            Put("Gone.meta", "guid: gone folder");
            Put("Extra/Two.g.cs", "// old");
            Put("Extra/Two.g.cs.meta", "guid: kept two");
            Put("Extra.meta", "guid: kept folder");
            Put("Hero.cs", "partial class Hero { }");
            Put("Hero.cs.meta", "guid: hero");
            Put("Game.asmref", "{ \"reference\": \"Game\" }");
            Put("Game.asmref.meta", "guid: asmref");
            AnswerFiles(("GameData.g.cs", "// new"), ("Extra/Two.g.cs", "// new two"));

            await Generator().GenerateAsync(folder);

            Assert.That(Contents(), Is.EqualTo(new Dictionary<string, string>
            {
                ["GameData.g.cs"] = "// new",
                ["GameData.g.cs.meta"] = "guid: kept",
                ["Extra/Two.g.cs"] = "// new two",
                ["Extra/Two.g.cs.meta"] = "guid: kept two",
                ["Extra.meta"] = "guid: kept folder",
                ["Hero.cs"] = "partial class Hero { }",
                ["Hero.cs.meta"] = "guid: hero",
                ["Game.asmref"] = "{ \"reference\": \"Game\" }",
                ["Game.asmref.meta"] = "guid: asmref",
            }));
            Assert.That(Directory.Exists(Path.Combine(folder, "Gone")), Is.False);
        }

        [Test]
        public async Task A_path_with_a_bad_name_or_not_a_generated_file_refuses_the_whole_answer()
        {
            var unsafePaths = new[]
            {
                "../Escape.g.cs", "Values/../Hero.g.cs", "./Hero.g.cs", "Values//Hero.g.cs", "/Hero.g.cs",
                "Values\\Hero.g.cs", "C:Hero.g.cs", "Hero\u0001.g.cs", "Hero.cs",
            };
            Put("GameData.g.cs", "// old");
            Put("GameData.g.cs.meta", "guid: kept");
            Put("Hero.cs", "// mine");
            var before = Contents();

            foreach (var unsafePath in unsafePaths)
            {
                AnswerFiles(("GameData.g.cs", "// new"), (unsafePath, "// escaped"));

                var error = await Expect.Throws<ToabaException>(async () => await Generator().GenerateAsync(folder));

                Assert.That(error.Code, Is.EqualTo(ErrorCodes.UnexpectedResponse), unsafePath);
                Assert.That(Contents(), Is.EqualTo(before), unsafePath);
            }
            Assert.That(File.Exists(Path.Combine(Path.GetDirectoryName(folder), "Escape.g.cs")), Is.False);
        }

        [Test]
        public async Task Errors_the_developer_can_fix_say_how_and_the_rest_say_to_try_again()
        {
            var cases = new (int Status, string Body, string Expected)[]
            {
                (404, "{\"error\":\"not_found\"}", "Bookmark production has no deploy yet. Deploy game data to it in the dashboard"),
                (400, "{\"error\":\"names_clash\",\"clashes\":[\"\\\"MaxHp\\\" from template 1 \\\"max_hp\\\", template 2 \\\"MaxHp\\\"\"]}",
                    "Rename one of each, deploy, and generate again:\n- \"MaxHp\" from template 1 \"max_hp\", template 2 \"MaxHp\""),
                (400, "{\"error\":\"validation_failed\",\"errors\":{\"namespace\":[\"starts with a digit\"]}}",
                    "The namespace 1st was refused: starts with a digit. Change it under Game data in Project Settings → Toaba."),
                (403, "{\"error\":\"forbidden\"}",
                    "Your login needs permission to read the app's game data. Signing in again picks up permissions granted since you signed in."),
                (400, "{\"error\":\"validation_failed\",\"errors\":{\"format\":[\"isn't a format of the target\"]}}",
                    "(validation_failed). Try again."),
                (429, "{\"message\":\"API rate limit exceeded\"}", "(rate_limited). Try again."),
                (503, "{\"error\":\"service_unavailable\"}", "(service_unavailable). Try again."),
            };
            var generator = Generator(gameNamespace: "1st");

            foreach (var (status, body, expected) in cases)
            {
                server.Answer(status, body);
                var error = await Expect.Throws<ToabaException>(async () => await generator.GenerateAsync(folder));
                Assert.That(generator.Explain(error), Does.Contain(expected), body);
            }

            server.Dispose();
            var offline = await Expect.Throws<ToabaException>(async () => await generator.GenerateAsync(folder));
            Assert.That(generator.Explain(offline), Does.Contain("(network_error). Try again."));
            Assert.That(Directory.Exists(folder), Is.False);
        }

        [Test]
        public async Task A_refused_login_is_forgotten_and_says_to_sign_in_again()
        {
            server.Answer(401, "{\"error\":\"unauthenticated\"}");
            var generator = Generator();

            var error = await Expect.Throws<ToabaException>(async () => await generator.GenerateAsync(folder));

            Assert.That(generator.Explain(error), Is.EqualTo(EditorLogin.Ended));
            Assert.That((login.Login, fixture.Kept), Is.EqualTo(((Login)null, (Login)null)));
        }
    }
}
