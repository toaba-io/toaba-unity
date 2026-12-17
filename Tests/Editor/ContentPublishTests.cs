using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Toaba.Editor;
using Toaba.Http;

namespace Toaba.Tests
{
    public class ContentPublishTests
    {
        const string Bucket = "/v1/storage/apps/app_1/environments/production/buckets/main";
        const string Platform = "StandaloneLinux64";

        LoginFixture fixture;
        TestServer server;
        EditorLogin login;
        string folder;
        List<string> steps;
        object bucket;
        object[] entries;
        object summary;
        Func<TestServer.Request, TestServer.Response> put;
        Func<TestServer.Request, TestServer.Response> prepare;

        [SetUp]
        public void SetUp()
        {
            fixture = new LoginFixture();
            server = fixture.Server;
            fixture.Keep("test", 60);
            login = fixture.NewLogin();
            folder = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"), "ServerData", Platform);
            Directory.CreateDirectory(folder);
            steps = new List<string>();
            bucket = Listed("main");
            entries = Array.Empty<object>();
            summary = Summary(0);
            put = _ => TestServer.Response.Text(200, "");
            prepare = Prepared;
            server.Respond = Answer;
        }

        [TearDown]
        public void TearDown()
        {
            fixture.Dispose();
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(folder)), true);
        }

        static object Listed(string id, long? maxFileSizeBytes = null, string[] allowedContentTypes = null, params object[] tags) => new
        {
            Id = id, Name = id, WriteAccess = "open", MaxFileSizeBytes = maxFileSizeBytes, AllowedContentTypes = allowedContentTypes, Tags = tags,
        };

        static object Entry(string path, string content) => new
        {
            Path = path,
            CurrentVersion = new { Sha256 = ObjectBackend.Sha256(content), SizeBytes = content.Length, ContentType = "application/octet-stream" },
        };

        static object Tag(string id, string release, long number, long revision) => new
        {
            Id = id, Release = new { Id = release, ReleaseNum = number }, Revision = revision, UpdateTime = "2026-12-17T09:00:00Z",
        };

        static object Summary(int changed) => new { Added = 0, Changed = changed, Removed = 0, Unchanged = 1, SizeDelta = 0 };

        static TestServer.Response Data(object data, int status = 200) => TestServer.Response.Text(status, Json.Serialize(new { Data = data }));

        TestServer.Response Answer(TestServer.Request request) => (request.Method, request.Path) switch
        {
            ("GET", Bucket) when bucket != null => Data(bucket),
            ("GET", Bucket + "/entries") => TestServer.Response.Text(200, Json.Serialize(new { Data = entries, NextPageToken = "" })),
            ("POST", Bucket + "/uploads/prepare") => prepare(request),
            ("PUT", var path) when path.StartsWith("/put/") => put(request),
            ("POST", Bucket + "/uploads/complete") => Data(JObject.Parse(request.Body)["items"]
                .Select(item => new { Path = item["token"].ToString().Substring(2), Status = "committed" })),
            ("POST", Bucket + "/uploads/cancel") => TestServer.Response.Text(204, ""),
            ("GET", Bucket + "/compare") => TestServer.Response.Text(200, Json.Serialize(new { Data = Array.Empty<object>(), Summary = summary })),
            ("POST", Bucket + "/releases") => Data(new { Id = "rel_7", ReleaseNum = 7, Name = "x" }, 201),
            ("PUT", var path) when path.StartsWith(Bucket + "/tags/") => Data(new { Id = "x" }),
            _ => TestServer.Response.NotFound(),
        };

        TestServer.Response Prepared(TestServer.Request request) => Data(JObject.Parse(request.Body)["items"].Select(item => new
        {
            Path = item["path"].ToString(),
            Upload = new
            {
                Token = "t_" + item["path"],
                Url = server.Url + "/put/" + item["path"],
                Headers = new Dictionary<string, string> { ["content-type"] = item["content_type"].ToString(), ["x-amz-checksum-sha256"] = "sum" },
            },
        }));

        void Write(string name, string content) => File.WriteAllText(Path.Combine(folder, name), content);

        Task<string> PublishAsync(string tag = "live-1-4", CancellationToken cancellation = default) =>
            ContentPublish.PublishAsync(login, "app_1", new ContentTarget("production", "main", tag), folder, Platform, steps.Add, cancellation);

        IEnumerable<TestServer.Request> Sent(string method, string path) =>
            server.Requests.Where(request => request.Method == method && request.Path == path);

        [Test]
        public async Task A_release_uploads_new_and_changed_files_catalog_last_keeps_the_old_ones_and_moves_the_tag()
        {
            Write("a.bundle", "aaa");
            Write("same.bundle", "same");
            Write("catalog_1.json", "{}");
            Write("catalog_1.hash", "h1");
            entries = new[]
            {
                Entry(Platform + "/same.bundle", "same"),
                Entry(Platform + "/a.bundle", "old"),
                Entry(Platform + "/old.bundle", "gone"),
            };
            summary = Summary(2);
            bucket = Listed("main", tags: new[] { Tag("latest", "rel_6", 6, 5), Tag("live-1-4", "rel_6", 6, 2) });

            var line = await PublishAsync();

            Assert.That(line, Is.EqualTo("3 files uploaded; tag live-1-4 serves release 7."));
            Assert.That(server.Requests.Where(request => request.Path.StartsWith("/v1/")).Select(request => request.Headers["Authorization"]),
                Is.All.EqualTo("Bearer toaba_oat_test"));
            var listing = ApiClient.ParseQuery(Sent("GET", Bucket + "/entries").Single().Target);
            Assert.That((listing["prefix"], listing["recursive"]), Is.EqualTo((Platform + "/", "true")));
            var prepared = Sent("POST", Bucket + "/uploads/prepare").Select(request => JObject.Parse(request.Body)["items"]).ToList();
            Assert.That(prepared.Select(items => items.Single()["path"].ToString()),
                Is.EqualTo(new[] { Platform + "/a.bundle", Platform + "/catalog_1.json", Platform + "/catalog_1.hash" }));
            Assert.That(prepared.Select(items => items.Single()).Select(item => (item["sha256"].ToString(), (long)item["size_bytes"], item["content_type"].ToString())),
                Is.EqualTo(new[]
                {
                    (ObjectBackend.Sha256("aaa"), 3L, "application/octet-stream"),
                    (ObjectBackend.Sha256("{}"), 2L, "application/json"),
                    (ObjectBackend.Sha256("h1"), 2L, "application/octet-stream"),
                }));
            var puts = Sent("PUT", "/put/" + Platform + "/a.bundle").Single();
            Assert.That(puts.Body, Is.EqualTo("aaa"));
            Assert.That(puts.Headers["Content-Type"], Is.EqualTo("application/octet-stream"));
            Assert.That(puts.Headers["x-amz-checksum-sha256"], Is.EqualTo("sum"));
            Assert.That(puts.Headers.ContainsKey("Authorization"), Is.False);
            Assert.That(Sent("PUT", "/put/" + Platform + "/catalog_1.json").Single().Body, Is.EqualTo("{}"));
            Assert.That(Sent("POST", Bucket + "/uploads/complete").Select(request => JObject.Parse(request.Body)), Is.EqualTo(new[]
            {
                JObject.Parse("{\"items\":[{\"token\":\"t_StandaloneLinux64/a.bundle\"}]}"),
                JObject.Parse("{\"items\":[{\"token\":\"t_StandaloneLinux64/catalog_1.json\"}]}"),
                JObject.Parse("{\"items\":[{\"token\":\"t_StandaloneLinux64/catalog_1.hash\"}]}"),
            }));
            Assert.That(server.Requests.Where(request => request.Path.StartsWith(Bucket + "/entries/")), Is.Empty);
            Assert.That(JObject.Parse(Sent("POST", Bucket + "/releases").Single().Body),
                Is.EqualTo(JObject.Parse("{\"name\":\"live-1-4 StandaloneLinux64\"}")));
            Assert.That(JObject.Parse(Sent("PUT", Bucket + "/tags/live-1-4").Single().Body),
                Is.EqualTo(JObject.Parse("{\"release_id\":\"rel_7\",\"expected_revision\":2}")));
            Assert.That(steps.First(), Is.EqualTo("Reading bucket production/main"));
            Assert.That(steps, Has.Some.EqualTo("Uploading 3 of 3 files, 7 B"));
        }

        [Test]
        public async Task The_latest_tag_follows_the_release_by_itself()
        {
            Write("a.bundle", "aaa");
            summary = Summary(1);

            Assert.That(await PublishAsync(ContentPublish.Latest), Is.EqualTo("1 file uploaded; tag latest serves release 7."));
            Assert.That(server.Requests.Where(request => request.Method == "PUT" && request.Path.Contains("/tags/")), Is.Empty);
        }

        [Test]
        public async Task Without_changes_no_release_is_cut_and_the_tag_points_at_the_latest_release()
        {
            Write("same.bundle", "same");
            entries = new[] { Entry(Platform + "/same.bundle", "same") };
            bucket = Listed("main", tags: new[] { Tag("latest", "rel_6", 6, 5), Tag("live-1-4", "rel_6", 6, 2) });

            Assert.That(await PublishAsync(), Is.EqualTo("No file changed; tag live-1-4 already serves release 6."));
            Assert.That(await PublishAsync("live-1-5"), Is.EqualTo("No file changed; tag live-1-5 serves release 6."));
            Assert.That(await PublishAsync(ContentPublish.Latest), Is.EqualTo("No file changed; tag latest already serves release 6."));

            Assert.That(Sent("POST", Bucket + "/uploads/prepare"), Is.Empty);
            Assert.That(Sent("POST", Bucket + "/releases"), Is.Empty);
            Assert.That(Sent("PUT", Bucket + "/tags/live-1-4"), Is.Empty);
            Assert.That(JObject.Parse(Sent("PUT", Bucket + "/tags/live-1-5").Single().Body),
                Is.EqualTo(JObject.Parse("{\"release_id\":\"rel_6\",\"expected_revision\":null}")));
        }

        [Test]
        public async Task Files_outside_the_buckets_limits_stop_the_release_before_it_uploads()
        {
            Write("big.bundle", "12345");
            Write("catalog.json", "{}");
            bucket = Listed("main", 4, new[] { "application/*" });
            var limited = await Expect.Throws<InvalidOperationException>(() => PublishAsync());
            bucket = Listed("main", allowedContentTypes: new[] { "application/octet-stream" });
            var typed = await Expect.Throws<InvalidOperationException>(() => PublishAsync());

            Assert.That(limited.Message, Is.EqualTo(
                "The limits of bucket main refuse 1 file, so nothing was uploaded:\nStandaloneLinux64/big.bundle: 5 B, over 4 B"));
            Assert.That(typed.Message, Is.EqualTo(
                "The limits of bucket main refuse 1 file, so nothing was uploaded:\nStandaloneLinux64/catalog.json: application/json isn't a type it takes"));
            Assert.That(Sent("POST", Bucket + "/uploads/prepare"), Is.Empty);
        }

        [Test]
        public async Task A_build_that_wrote_nothing_releases_nothing()
        {
            Directory.Delete(folder);

            var empty = await Expect.Throws<InvalidOperationException>(() => PublishAsync());

            Assert.That(empty.Message, Is.EqualTo($"The Addressables build wrote no files to {folder}."));
            Assert.That(Sent("POST", Bucket + "/uploads/prepare"), Is.Empty);
        }

        [Test]
        public async Task A_refused_batch_names_the_files_over_the_orgs_limit()
        {
            Write("a.bundle", "aaa");
            Write("b.bundle", "bbb");
            prepare = _ => TestServer.Response.Text(400, Json.Serialize(new
            {
                Error = "validation_failed",
                Message = "Validation failed",
                Errors = new Dictionary<string, string[]>
                {
                    ["items.1.size_bytes"] = new[] { "must be at most 2 bytes, the organization's file size limit" },
                },
            }));

            var refused = await Expect.Throws<InvalidOperationException>(() => PublishAsync());

            Assert.That(refused.Message, Is.EqualTo("Toaba refused StandaloneLinux64/b.bundle (3 B): over the org's 2 B file size limit."));
            Assert.That(ContentPublish.Refusal(new Dictionary<string, IReadOnlyList<string>> { ["items.0.path"] = new[] { "can't be blank" } },
                new[] { new LocalFile("a.txt", "a.txt", 1, "aa", "text/plain") }), Is.Null);
        }

        [Test]
        public async Task An_upload_is_tried_three_times_then_the_batch_is_cancelled()
        {
            Write("a.bundle", "aaa");
            put = _ => TestServer.Response.Text(500, "");

            var failed = await Expect.Throws<ToabaException>(() => PublishAsync());

            Assert.That(failed.Message, Is.EqualTo("Couldn't upload StandaloneLinux64/a.bundle: the storage answered 500."));
            Assert.That(Sent("PUT", "/put/" + Platform + "/a.bundle").Count(), Is.EqualTo(3));
            Assert.That(fixture.Waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2) }));
            Assert.That(JObject.Parse(Sent("POST", Bucket + "/uploads/cancel").Single().Body),
                Is.EqualTo(JObject.Parse("{\"items\":[{\"token\":\"t_StandaloneLinux64/a.bundle\"}]}")));
            Assert.That(Sent("POST", Bucket + "/uploads/complete"), Is.Empty);
            Assert.That(Sent("POST", Bucket + "/releases"), Is.Empty);

            put = _ => TestServer.Response.Text(403, "");
            await Expect.Throws<ToabaException>(() => PublishAsync());

            Assert.That(Sent("PUT", "/put/" + Platform + "/a.bundle").Count(), Is.EqualTo(4));
        }

        [Test]
        public async Task A_missing_bucket_changes_nothing()
        {
            Write("a.bundle", "aaa");
            bucket = null;

            var missing = await Expect.Throws<InvalidOperationException>(() => PublishAsync());

            Assert.That(missing.Message, Is.EqualTo("Environment production has no bucket main."));
            Assert.That(server.Requests.Select(request => request.Path).Distinct(), Is.EqualTo(new[] { Bucket }));
        }

        [Test]
        public void Errors_say_what_to_do()
        {
            Assert.That(ContentPublish.Explain(new ToabaException(ErrorCodes.Forbidden, "Forbidden", 403)),
                Does.StartWith("Your login needs permission to release the app's content."));
            Assert.That(ContentPublish.Explain(new ToabaException(ErrorCodes.StorageUnavailable, "Unavailable", 503)),
                Is.EqualTo("Toaba's storage isn't taking files right now. Release again shortly."));
            Assert.That(ContentPublish.Explain(new ToabaException(ErrorCodes.NetworkError, "Couldn't reach Toaba")),
                Does.StartWith("Couldn't release the content (network_error). Try again."));
            Assert.That(ContentPublish.Explain(new InvalidOperationException("Pick a bucket.")), Is.EqualTo("Pick a bucket."));
        }

        [Test]
        public void Only_new_and_changed_files_are_uploaded()
        {
            LocalFile File(string path, string sha256, string type = "application/octet-stream") => new LocalFile(path, path, 10, sha256, type);
            BucketEntry Stored(string path, string sha256, string type = "application/octet-stream") => new BucketEntry
            {
                Path = path, CurrentVersion = new FileVersion { Sha256 = sha256, ContentType = type },
            };

            var uploads = ContentPublish.Uploads(
                new[] { File("new", "aa"), File("same", "bb"), File("edited", "cc"), File("retyped", "dd", "application/json") },
                new[] { Stored("same", "bb"), Stored("edited", "00"), Stored("retyped", "dd"), Stored("gone", "ee") });

            Assert.That(uploads.Select(file => file.Path), Is.EqualTo(new[] { "new", "edited", "retyped" }));
        }

        [Test]
        public void Batches_stay_under_their_file_and_byte_limits()
        {
            IReadOnlyList<LocalFile> Sized(params long[] sizes) => sizes.Select(size => new LocalFile("f", "f", size, "aa", "x/y")).ToList();

            Assert.That(ContentPublish.Batches(Sized(1, 1, 1, 1, 1), 2, 100).Select(batch => batch.Count), Is.EqualTo(new[] { 2, 2, 1 }));
            Assert.That(ContentPublish.Batches(Sized(101, 50, 50, 1), 200, 100).Select(batch => batch.Count), Is.EqualTo(new[] { 1, 2, 1 }));
            Assert.That(ContentPublish.Batches(Sized(), 200, 100), Is.Empty);
        }

        [Test]
        public void A_tag_takes_only_what_Toaba_takes()
        {
            Assert.That(new[] { "live-1-4", "live", "b2", "latest" }.Select(ContentPublish.IsTag), Is.All.True);
            Assert.That(new[] { "live-1.4", "Live", "1-live", "live--1", "", new string('a', 64) }.Select(ContentPublish.IsTag), Is.All.False);
        }

        [Test]
        public void The_status_says_what_the_tag_serves()
        {
            var now = new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero);
            var bucket = new ContentBucket
            {
                Id = "main", WriteAccess = "open",
                Tags = new List<ContentTag>
                {
                    new ContentTag { Id = "latest", Release = new ReleaseRef { Id = "rel_7", ReleaseNum = 7 }, UpdateTime = now.AddHours(-2) },
                },
            };

            Assert.That(ContentSection.Serving(bucket, "latest", now), Is.EqualTo("Tag <b>latest</b> serves release 7, moved there 2 h ago."));
            Assert.That(ContentSection.Serving(bucket, "beta", now), Is.EqualTo("Tag <b>beta</b> serves nothing yet. Build & Release creates it."));
            bucket.WriteAccess = ContentPublish.PromotionOnly;
            Assert.That(ContentSection.Serving(bucket, "latest", now), Is.EqualTo(ContentPublish.PromotionOnlyLine("main")));
        }
    }
}
