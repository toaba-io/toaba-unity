using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Editor;
using Toaba.Http;

namespace Toaba.Tests
{
    public class FunctionsDeployTests
    {
        const string Serving = "3f9a1c0b7e2d4a6f8b5c3e1d9a7f6b4c2e0d8a6f4b2c0e9d7a5f3b1c8e6d4a20";
        const string Failing = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string Channels = "/v1/functions/apps/app_1/channels/";

        LoginFixture fixture;
        TestServer server;
        EditorLogin login;
        string folder;
        List<string> steps;
        List<string> uploaded;

        [SetUp]
        public void SetUp()
        {
            fixture = new LoginFixture();
            server = fixture.Server;
            fixture.Keep("test", 60);
            login = fixture.NewLogin();
            folder = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));
            steps = new List<string>();
            uploaded = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            fixture.Dispose();
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        FunctionsBundle Bundle(params string[] functions)
        {
            var publish = Path.Combine(folder, "publish");
            Directory.CreateDirectory(Path.Combine(publish, "runtimes"));
            File.WriteAllText(Path.Combine(publish, "functions.json"), Json.Serialize(new { Format = 1, Level = 1, Functions = functions }));
            File.WriteAllText(Path.Combine(publish, "Functions.dll"), "dll");
            File.WriteAllText(Path.Combine(publish, "runtimes", "native.so"), "so");
            return FunctionsBundle.Pack(publish, Path.Combine(folder, "bundle.zip"), "Functions");
        }

        static object Deploy(string sha256, string state, string message = null, params string[] functions) => new
        {
            Id = $"fdp_{sha256.Substring(0, 4)}_{state}",
            BundleSha256 = sha256,
            State = state,
            Message = message,
            Functions = functions,
            CreateTime = "2026-12-17T09:00:00Z",
        };

        static string Deployment(object serving, object latest) => Json.Serialize(new { Data = new { Serving = serving, Latest = latest } });

        void AnswerServing(string sha256, params string[] functions)
        {
            var ready = Deploy(sha256, "ready", null, functions);
            server.Answer(200, Deployment(ready, ready));
        }

        void AnswerDeploying(string serving, string sha256) =>
            server.Answer(200, Deployment(Deploy(serving, "ready", null, "hello"), Deploy(sha256, "deploying")));

        void AnswerStarted(string sha256) => server.Answer(202, $"{{\"data\":{{\"bundle_sha256\":\"{sha256}\"}}}}");

        Task<string> DeployAsync(string channel, FunctionsBundle bundle, CancellationToken cancellation = default) =>
            FunctionsDeploy.DeployAsync(login, "app_1", channel, bundle, steps.Add, uploaded.Add, cancellation);

        [Test]
        public async Task A_deploy_uploads_the_zip_waits_until_it_serves_and_says_what_changed()
        {
            var bundle = Bundle("hello", "scores");
            AnswerServing(Serving, "hello", "old");
            AnswerStarted(bundle.Sha256);
            AnswerDeploying(Serving, bundle.Sha256);
            AnswerServing(bundle.Sha256, "hello", "scores");

            var line = await DeployAsync("main", bundle);

            var hash = bundle.Sha256.Substring(0, 8);
            Assert.That(line, Is.EqualTo(
                $"Channel main serves functions {hash}. Players get them within 30 seconds.\nAdded scores. Removed old. 2 functions in all."));
            var requests = server.Requests;
            Assert.That(requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
            {
                ("GET", Channels + "main/deployment"),
                ("PUT", Channels + "main/bundle"),
                ("GET", Channels + "main/deployment"),
                ("GET", Channels + "main/deployment"),
            }));
            Assert.That(requests.Select(request => request.Headers["Authorization"]), Is.All.EqualTo("Bearer toaba_oat_test"));
            Assert.That(requests[1].Headers["Content-Type"], Is.EqualTo("application/zip"));
            Assert.That(requests[1].Bytes, Is.EqualTo(File.ReadAllBytes(bundle.Zip)));
            Assert.That(fixture.Waits, Is.EqualTo(new[] { TimeSpan.FromMilliseconds(500) }));
            Assert.That((steps.Count, steps[0], steps[2]), Is.EqualTo((3, "Reading channel main", $"Starting {hash} on channel main")));
            Assert.That(steps[1], Does.StartWith("Uploading "));
            Assert.That(uploaded, Is.EqualTo(new[] { $"Functions {hash} carry on deploying to channel main. Refresh to see when they serve." }));
        }

        [Test]
        public async Task A_failed_start_says_why_and_that_the_channel_runs_what_it_ran_before()
        {
            var bundle = Bundle("hello");
            server.AnswerNotFound();
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);
            server.Answer(200, Deployment(null, Deploy(bundle.Sha256, "failed", "Missing ScoreTable", "hello")));
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);
            server.Answer(200, Deployment(Deploy(Serving, "ready", null, "hello"), Deploy(bundle.Sha256, "failed", null, "hello")));

            var dev = await Expect.Throws<InvalidOperationException>(() => DeployAsync("dev", bundle));
            var main = await Expect.Throws<InvalidOperationException>(() => DeployAsync("main", bundle));

            var hash = bundle.Sha256.Substring(0, 8);
            Assert.That(FunctionsDeploy.Explain(dev), Is.EqualTo(
                $"Functions {hash} failed to start:\nMissing ScoreTable\nChannel dev runs what it ran before."));
            Assert.That(FunctionsDeploy.Explain(main), Is.EqualTo(
                $"Functions {hash} failed to start:\nNo reason given.\nChannel main still serves functions 3f9a1c0b."));
            Assert.That(server.Requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
            {
                ("GET", Channels + "dev/deployment"),
                ("GET", Channels + "main/deployment"),
                ("PUT", Channels + "dev/bundle"),
                ("GET", Channels + "dev/deployment"),
                ("GET", Channels + "main/deployment"),
                ("PUT", Channels + "main/bundle"),
                ("GET", Channels + "main/deployment"),
            }));
        }

        [Test]
        public async Task A_build_the_channel_already_serves_uploads_nothing()
        {
            var bundle = Bundle("hello");
            AnswerServing(bundle.Sha256, "hello");

            var line = await DeployAsync("main", bundle);

            Assert.That(line, Is.EqualTo("Channel main already serves this build: nothing to deploy."));
            Assert.That(server.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task Cancelling_before_the_upload_sends_nothing_and_after_it_stops_waiting_with_what_carries_on()
        {
            var bundle = Bundle("hello");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            await Expect.Throws<OperationCanceledException>(() => DeployAsync("main", bundle, cancelled.Token));
            Assert.That(server.Requests, Is.Empty);

            using var cancel = new CancellationTokenSource();
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);

            await Expect.Throws<OperationCanceledException>(() => FunctionsDeploy.DeployAsync(
                login, "app_1", "main", bundle, steps.Add, line =>
                {
                    uploaded.Add(line);
                    cancel.Cancel();
                }, cancel.Token));

            Assert.That(server.Requests.Select(request => request.Method), Is.EqualTo(new[] { "GET", "PUT" }));
            Assert.That(uploaded, Is.EqualTo(new[]
            {
                $"Functions {bundle.Sha256.Substring(0, 8)} carry on deploying to channel main. Refresh to see when they serve.",
            }));
        }

        [Test]
        public async Task The_wait_reads_again_after_a_server_error_and_ends_on_any_other()
        {
            var bundle = Bundle("hello");
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);
            server.Answer(503, "{\"error\":\"service_unavailable\"}");
            AnswerServing(bundle.Sha256, "hello");
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);
            server.Answer(403, "{\"error\":\"forbidden\"}");

            await DeployAsync("main", bundle);
            var refused = await Expect.Throws<ToabaException>(() => DeployAsync("main", bundle));

            Assert.That(FunctionsDeploy.Explain(refused), Does.StartWith("Your login needs permission to deploy the app's functions."));
            Assert.That(server.Requests.Count, Is.EqualTo(7));
        }

        [Test]
        public async Task The_wait_ends_after_ten_minutes_and_says_the_deploy_carries_on()
        {
            var bundle = Bundle("hello");
            login = new EditorLogin(server.Url, fixture.Store, Instant.Wait(fixture.Waits), () => LoginFixture.Now.AddMinutes(6 * fixture.Waits.Count));
            AnswerServing(Serving, "hello");
            AnswerStarted(bundle.Sha256);
            AnswerDeploying(Serving, bundle.Sha256);
            AnswerDeploying(Serving, bundle.Sha256);
            AnswerDeploying(Serving, bundle.Sha256);

            var error = await Expect.Throws<InvalidOperationException>(() => DeployAsync("main", bundle));

            Assert.That(error.Message, Is.EqualTo(
                $"Functions {bundle.Sha256.Substring(0, 8)} are still deploying to channel main after 10 minutes. The deploy carries on: refresh to see when they serve."));
            Assert.That((server.Requests.Count, fixture.Waits.Count), Is.EqualTo((5, 2)));
        }

        [Test]
        public async Task A_refused_upload_says_what_to_do()
        {
            var bundle = Bundle("hello");
            var cases = new (int Status, string Body, string Expected)[]
            {
                (404, "{\"error\":\"not_found\"}", "Channel qa doesn't exist. Create it on the dashboard's Channels page."),
                (400, "{\"error\":\"validation_failed\",\"errors\":{\"bundle\":[\"has no functions.json\"]}}",
                    "Toaba refused the build: bundle has no functions.json."),
                (413, "{\"error\":\"bundle_too_large\"}", "The build is over 100 MB, the most Toaba takes."),
                (403, "{\"error\":\"forbidden\"}",
                    "Your login needs permission to deploy the app's functions. Signing in again picks up permissions granted since you signed in."),
                (503, "{\"error\":\"service_unavailable\"}", "Couldn't deploy the functions (service_unavailable). Try again."),
            };

            foreach (var (status, body, expected) in cases)
            {
                server.AnswerNotFound();
                server.AnswerNotFound();
                server.Answer(status, body);
                var error = await Expect.Throws<ToabaException>(() => DeployAsync("qa", bundle));
                Assert.That(FunctionsDeploy.Explain(error), Does.StartWith(expected), body);
            }
        }

        [Test]
        public async Task A_channel_runs_its_own_functions_or_else_mains()
        {
            var now = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
            var edited = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
            var check = new FunctionsCheck { Project = "Functions", Sources = edited, Count = 3 };
            var build = new FunctionsBuild { Project = "Functions", Sources = edited, Sha256 = Serving };
            AnswerServing(Serving, "hello", "scores");
            server.Answer(200, Deployment(null, Deploy(Failing, "failed", "Missing ScoreTable")));
            AnswerServing(Serving, "hello");
            server.AnswerNotFound();
            server.AnswerNotFound();
            server.Answer(200, Deployment(null, Deploy(Failing, "deploying")));

            var beta = await FunctionsDeploy.ReadAsync(login, "app_1", "beta");
            var dev = await FunctionsDeploy.ReadAsync(login, "app_1", "dev");
            var qa = await FunctionsDeploy.ReadAsync(login, "app_1", "qa");
            var main = await FunctionsDeploy.ReadAsync(login, "app_1", "main");

            Assert.That(
                new[] { beta, dev, qa, main }.Select(read =>
                    (FunctionsSection.Line(check, build, read), read.Pending == null ? null : FunctionsSection.PendingLine(read.Pending, now))),
                Is.EqualTo(new (string, string)[]
                {
                    ("<b>3 functions</b> in the project · channel <b>beta</b> runs this build.", null),
                    ("<b>3 functions</b> in the project · channel <b>dev</b> runs this build, from main.",
                        "Functions 01234567 failed to start 1 h ago:\nMissing ScoreTable"),
                    ("<b>3 functions</b> in the project · channel <b>qa</b> has no functions deployed yet.", null),
                    ("<b>3 functions</b> in the project · channel <b>main</b> has no functions deployed yet.",
                        "Functions 01234567 are deploying, started 1 h ago."),
                }));
            Assert.That(server.Requests.Select(request => request.Path), Is.EqualTo(new[]
            {
                Channels + "beta/deployment",
                Channels + "dev/deployment",
                Channels + "main/deployment",
                Channels + "qa/deployment",
                Channels + "main/deployment",
                Channels + "main/deployment",
            }));
        }

        [Test]
        public void The_status_says_whether_the_channel_runs_the_projects_last_build()
        {
            var built = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
            var build = new FunctionsBuild { Project = "Functions", Sources = built, Sha256 = Serving };
            var serving = new ChannelFunctions("main", new FunctionsDeployment { Serving = new Deployment { BundleSha256 = Serving } }, null);
            FunctionsCheck Check(DateTime sources, int? count) => new FunctionsCheck { Project = "Functions", Sources = sources, Count = count };

            Assert.That(new[]
            {
                FunctionsSection.Line(Check(built, 1), build, serving),
                FunctionsSection.Line(Check(built.AddMinutes(5), 2), build, serving),
                FunctionsSection.Line(Check(built, 2), new FunctionsBuild { Project = "Functions", Sources = built, Sha256 = Failing }, serving),
                FunctionsSection.Line(Check(built, 2), null, serving),
                FunctionsSection.Line(null, build, serving),
                FunctionsSection.Line(Check(built, null), null, new ChannelFunctions("dev", null, null)),
            }, Is.EqualTo(new[]
            {
                "<b>1 function</b> in the project · channel <b>main</b> runs this build.",
                "<b>2 functions</b> in the project · channel <b>main</b> runs an older build.",
                "<b>2 functions</b> in the project · channel <b>main</b> runs another build.",
                "<b>2 functions</b> in the project · channel <b>main</b> runs another build.",
                "Channel <b>main</b> runs this build.",
                "Channel <b>dev</b> has no functions deployed yet.",
            }));
        }

        [Test]
        public async Task The_channels_are_the_apps()
        {
            server.Answer(200, "{\"data\":[{\"name\":\"main\",\"create_time\":\"2026-12-01T10:00:00Z\"},{\"name\":\"dev\",\"create_time\":\"2026-12-02T10:00:00Z\"}]}");

            var channels = await FunctionsDeploy.ChannelsAsync(login, "app_1");

            Assert.That(channels, Is.EqualTo(new[] { "main", "dev" }));
            Assert.That(server.Requests.Single().Path, Is.EqualTo("/v1/iam/apps/app_1/channels"));
        }

        [Test]
        public void The_changes_name_the_functions_added_and_removed()
        {
            Assert.That(new[]
            {
                FunctionsDeploy.Changes(new[] { "a", "b" }, new[] { "b", "a" }),
                FunctionsDeploy.Changes(new[] { "a" }, Array.Empty<string>()),
                FunctionsDeploy.Changes(Array.Empty<string>(), new[] { "b", "a" }),
            }, Is.EqualTo(new[]
            {
                "Same 2 functions.",
                "Added a. 1 function in all.",
                "Removed a, b. 0 functions in all.",
            }));
        }
    }
}
