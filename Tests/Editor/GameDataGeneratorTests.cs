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

        GameDataGenerator Generator(string bookmark = "production", string gameNamespace = null, string channel = null) =>
            new GameDataGenerator(login, "app_1", channel, bookmark, gameNamespace);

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
        public async Task A_generation_reads_the_bookmark_a_channel_serves_and_asks_for_its_code_with_the_login()
        {
            AnswerChannel("main", "live");
            AnswerFiles(("GameData.g.cs", "// one"));
            AnswerChannel("qa", "qa-build");
            AnswerFiles(("GameData.g.cs", "// two"));
            AnswerFiles(("GameData.g.cs", "// three"));

            await Generator(" ").GenerateAsync(folder);
            await Generator(null, channel: " qa ").GenerateAsync(folder);
            await Generator(" staging ", "My.Game", "qa").GenerateAsync(folder);

            var requests = server.Requests;
            Assert.That(requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
            {
                ("GET", "/v1/game_data/apps/app_1/channels/main"),
                ("GET", "/v1/game_code/apps/app_1/bookmarks/live/code"),
                ("GET", "/v1/game_data/apps/app_1/channels/qa"),
                ("GET", "/v1/game_code/apps/app_1/bookmarks/qa-build/code"),
                ("GET", "/v1/game_code/apps/app_1/bookmarks/staging/code"),
            }));
            var queries = requests.Where(request => request.Path.EndsWith("/code")).Select(request => ApiClient.ParseQuery(request.Target));
            Assert.That(queries.Select(query => (query["target"], query["format"], query["namespace"])), Is.EqualTo(new[]
            {
                ("csharp", "1", "GameDefinitions"),
                ("csharp", "1", "GameDefinitions"),
                ("csharp", "1", "My.Game"),
            }));
            Assert.That(requests.Select(request => request.Headers["Authorization"]), Is.All.EqualTo("Bearer toaba_oat_test"));
            Assert.That(requests.Select(request => request.Headers.ContainsKey("apikey")), Is.All.False);
        }

        [Test]
        public async Task A_channel_that_is_missing_or_serves_nothing_is_explained()
        {
            server.Answer(404, "{\"error\":\"not_found\"}");
            AnswerChannel("main", null);
            var beta = Generator(null, channel: "beta");
            var main = Generator(null);

            var missing = await Expect.Throws<ToabaException>(async () => await beta.GenerateAsync(folder));
            var empty = await Expect.Throws<ToabaException>(async () => await main.GenerateAsync(folder));

            Assert.That((missing.Code, missing.Status), Is.EqualTo((ErrorCodes.NotFound, 404)));
            Assert.That(beta.Explain(missing), Is.EqualTo("The app has no channel beta. Pick a channel or bookmark in the Toaba window."));
            Assert.That(main.Explain(empty), Does.StartWith("Channel main serves no game data yet. Deploy game data in the dashboard"));
            Assert.That(server.Requests.Count, Is.EqualTo(2));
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

            AnswerChannel("main", "live");
            server.Answer(404, "{\"error\":\"not_found\"}");
            var fromMain = Generator(null);
            var none = await Expect.Throws<ToabaException>(async () => await fromMain.GenerateAsync(folder));
            Assert.That(fromMain.Explain(none), Does.Contain("Channel main serves no game data yet. Deploy game data in the dashboard"));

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
