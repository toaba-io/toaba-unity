using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using UnityEngine;

namespace Toaba.Tests
{
    public class ContentTests
    {
        sealed class Reports : IProgress<ContentProgress>
        {
            public readonly List<(long Done, long Total)> All = new List<(long, long)>();

            public void Report(ContentProgress progress) => All.Add((progress.BytesDone, progress.BytesTotal));
        }

        ContentBackend backend;
        List<TimeSpan> waits;
        ContentService content;
        ContentSet set;

        [SetUp]
        public void SetUp()
        {
            backend = new ContentBackend();
            waits = new List<TimeSpan>();
            Launch();
        }

        [TearDown]
        public void TearDown() => backend.Dispose();

        // A new service over the same folder, as after the game restarts.
        void Launch(long? freeSpace = null)
        {
            content = new ContentService("app_1", backend.Api(waits), backend.Folder, _ => freeSpace);
            set = content.Set("production", "main", "latest");
        }

        // Leaves a download of the file on the device as if it had stopped there.
        void StartedDownload(string content, string arrived)
        {
            Directory.CreateDirectory(Path.Combine(backend.Folder, "files"));
            File.WriteAllText(Path.Combine(backend.Folder, "files", ContentBackend.Sha256(content) + ".part"), arrived);
        }

        static string LocalPath(ContentSet set, string path)
        {
            Assert.That(set.TryGetLocalPath(path, out var localPath), Is.True, path);
            return localPath;
        }

        static string Read(ContentSet set, string path) => File.ReadAllText(LocalPath(set, path));

        static (int, long, int, long) Counts(ContentUpdate update) =>
            (update.FileCount, update.TotalBytes, update.DownloadCount, update.DownloadBytes);

        [Test]
        public async Task A_check_counts_what_is_left_to_download_and_a_304_reuses_the_stored_manifest()
        {
            backend.Release("latest", ("a.bundle", "aaaa"), ("b.bundle", "bbbbbb"), ("copy.bundle", "aaaa"));
            StartedDownload("bbbbbb", "bb");

            var before = await set.CheckAsync();
            var underB = await set.CheckAsync("b.");
            await set.DownloadAsync();
            // The game restarts.
            Launch();

            Assert.That(Read(set, "a.bundle"), Is.EqualTo("aaaa"));
            var after = await set.CheckAsync();
            Assert.That(backend.Server.Requests.Last().Headers["If-None-Match"], Is.EqualTo(backend.ETag("latest")));
            Assert.That(Counts(before), Is.EqualTo((3, 14L, 2, 8L)));
            Assert.That(Counts(underB), Is.EqualTo((1, 6L, 1, 4L)));
            Assert.That(Counts(after), Is.EqualTo((3, 14L, 0, 0L)));
        }

        [Test]
        public async Task Files_are_found_by_path_and_the_same_bytes_are_stored_once()
        {
            const string awkward = "levels/World 1 (beta)/rock & roll #1 100%.bundle";
            backend.Release("latest", (awkward, "rock"), ("other.bundle", "other"), ("same.bundle", "other"));
            var reports = new Reports();

            await set.DownloadAsync(reports);

            Assert.That(Read(set, awkward), Is.EqualTo("rock"));
            Assert.That(Read(set, "other.bundle"), Is.EqualTo("other"));
            Assert.That(LocalPath(set, "same.bundle"), Is.EqualTo(LocalPath(set, "other.bundle")));
            Assert.That(set.TryGetLocalPath("unknown.bundle", out _), Is.False);
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(2));
            Assert.That(reports.All.First(), Is.EqualTo((0L, 9L)));
            Assert.That(reports.All.Last(), Is.EqualTo((9L, 9L)));
            Assert.That(set.GetUrl(awkward), Is.EqualTo(
                $"{backend.Server.Url}{ContentBackend.Tags}latest/files/levels/World%201%20%28beta%29/rock%20%26%20roll%20%231%20100%25.bundle?apikey=pk_test"));
        }

        [Test]
        public async Task A_partial_file_resumes_and_a_whole_one_is_only_verified()
        {
            backend.Release("latest", ("resumed", "0123456789"), ("whole", "complete"), ("wrong", "right bytes"));
            StartedDownload("0123456789", "0123");
            StartedDownload("complete", "complete");
            StartedDownload("right bytes", "wrong bytes");

            await set.DownloadAsync();

            Assert.That(Read(set, "resumed"), Is.EqualTo("0123456789"));
            Assert.That(Read(set, "whole"), Is.EqualTo("complete"));
            Assert.That(Read(set, "wrong"), Is.EqualTo("right bytes"));
            Assert.That(backend.ContentRequests("0123456789").Single().Headers["Range"], Is.EqualTo("bytes=4-"));
            Assert.That(backend.ContentRequests("complete"), Is.Empty);
            Assert.That(backend.ContentRequests("right bytes").Single().Headers.ContainsKey("Range"), Is.False);
        }

        [Test]
        public async Task A_tag_that_moves_during_a_download_ends_on_its_new_release()
        {
            backend.Release("latest", ("kept", "same"), ("level", "old"));
            backend.AfterManifest = () => backend.Release("latest", ("kept", "same"), ("level", "new!"), ("extra", "more"));

            await set.DownloadAsync();

            Assert.That(Read(set, "kept"), Is.EqualTo("same"));
            Assert.That(Read(set, "level"), Is.EqualTo("new!"));
            Assert.That(Read(set, "extra"), Is.EqualTo("more"));
            // Each file was downloaded once, the new level included.
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(3));
        }

        [Test]
        public async Task A_failing_file_is_retried_with_backoff_until_its_budget_runs_out()
        {
            backend.Release("latest", ("a", "aaaa"));
            backend.FailingObjects = 2;

            await set.DownloadAsync();

            Assert.That(Read(set, "a"), Is.EqualTo("aaaa"));
            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1, 2 }));

            backend.Release("latest", ("b", "bbbb"));
            backend.FailingObjects = 100;
            waits.Clear();

            var error = await Expect.Throws<ToabaException>(async () => await set.DownloadAsync());

            Assert.That(error.Status, Is.EqualTo(503));
            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1, 2, 4 }));
            Assert.That(backend.ContentRequests("bbbb"), Has.Length.EqualTo(4));
            // The set stays on the release it has.
            Assert.That(Read(set, "a"), Is.EqualTo("aaaa"));
            Assert.That(set.TryGetLocalPath("b", out _), Is.False);
        }

        [Test]
        public async Task An_unknown_tag_and_a_file_the_release_lost_are_not_found()
        {
            backend.Release("latest", ("a", "aaaa"));
            backend.Lost.Add("a");

            var tag = await Expect.Throws<ToabaException>(
                async () => await content.Set("production", "main", "unknown").CheckAsync());
            var file = await Expect.Throws<ToabaException>(async () => await set.DownloadAsync());

            Assert.That(tag.Code, Is.EqualTo(ErrorCodes.NotFound));
            Assert.That(file.Code, Is.EqualTo(ErrorCodes.NotFound));
        }

        [Test]
        public async Task A_private_bucket_is_read_with_its_token_which_isnt_sent_to_the_stored_files()
        {
            backend.Token = "toaba_bkt_1";
            backend.Release("latest", ("a", "aaaa"), ("resumed", "0123456789"));
            StartedDownload("0123456789", "0123");
            content.SetBucketToken("production", "main", "toaba_bkt_1");

            await set.DownloadAsync();

            Assert.That(Read(set, "a"), Is.EqualTo("aaaa"));
            Assert.That(Read(set, "resumed"), Is.EqualTo("0123456789"));
            var toToaba = backend.Server.Requests.Where(request => request.Path.StartsWith(ContentBackend.Tags)).ToArray();
            Assert.That(toToaba, Has.Length.EqualTo(3));
            Assert.That(toToaba.Select(request => request.Headers["Authorization"]), Is.All.EqualTo("Bearer toaba_bkt_1"));
            Assert.That(backend.ObjectRequests().Select(request => request.Headers.ContainsKey("Authorization")), Is.All.False);
            Assert.That(backend.ContentRequests("0123456789").Single().Headers["Range"], Is.EqualTo("bytes=4-"));
        }

        [Test]
        public async Task A_private_bucket_read_without_a_valid_token_is_unauthenticated()
        {
            backend.Token = "toaba_bkt_1";
            backend.Release("latest", ("a", "aaaa"));

            var manifest = await Expect.Throws<ToabaException>(async () => await set.CheckAsync());

            content.SetBucketToken("production", "main", "toaba_bkt_1");
            backend.AfterManifest = () => backend.Token = "toaba_bkt_2";
            var file = await Expect.Throws<ToabaException>(async () => await set.DownloadAsync());

            Assert.That((manifest.Code, manifest.Status), Is.EqualTo((ErrorCodes.Unauthenticated, 401)));
            Assert.That((file.Code, file.Status), Is.EqualTo((ErrorCodes.Unauthenticated, 401)));
            Assert.That(waits, Is.Empty);
            Assert.That(backend.ObjectRequests(), Is.Empty);
        }

        [Test]
        public async Task A_download_the_disk_has_no_room_for_is_refused_before_it_starts()
        {
            backend.Release("latest", ("a", "aaaa"));
            Launch(freeSpace: 3);

            var error = await Expect.Throws<ToabaException>(async () => await set.DownloadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.DiskFull));
            Assert.That(backend.ObjectRequests(), Is.Empty);
        }

        [Test]
        public async Task Without_a_connection_a_check_is_a_network_error()
        {
            backend.Server.Dispose();

            var error = await Expect.Throws<ToabaException>(async () => await set.CheckAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NetworkError));
        }

        [Test]
        public async Task A_cancelled_download_throws_OperationCanceledException()
        {
            backend.Release("latest", ("a", "aaaa"));

            await Expect.Throws<OperationCanceledException>(
                async () => await set.DownloadAsync(cancellation: new CancellationToken(true)));
        }

        [Test]
        public async Task A_new_release_evicts_the_old_files_that_no_other_set_needs()
        {
            backend.Release("latest", ("shared", "shared"), ("old", "old"));
            backend.Release("event", ("shared", "shared"));
            var other = content.Set("production", "main", "event");
            await set.DownloadAsync();
            await other.DownloadAsync();
            var old = LocalPath(set, "old");

            backend.Release("latest", ("new", "new"));
            await set.DownloadAsync();

            Assert.That(File.Exists(old), Is.False);
            Assert.That(Read(set, "new"), Is.EqualTo("new"));
            Assert.That(set.TryGetLocalPath("shared", out _), Is.False);
            Assert.That(Read(other, "shared"), Is.EqualTo("shared"));
        }

        [Test]
        public async Task A_file_fetched_on_its_own_leaves_the_set_on_its_release()
        {
            backend.Release("latest", ("kept", "kept"), ("old", "old"));
            await set.DownloadAsync();
            backend.Release("latest", ("kept", "kept"), ("new", "new!"));

            var first = set.GetLocalPathAsync("new");
            var second = set.GetLocalPathAsync("new");
            var local = await first;
            await second;
            await set.CleanAsync();

            Assert.That(File.ReadAllText(local), Is.EqualTo("new!"));
            Assert.That(await set.GetLocalPathAsync("kept"), Is.EqualTo(LocalPath(set, "kept")));
            Assert.That(backend.ContentRequests("new!"), Has.Length.EqualTo(1));
            Assert.That(Read(set, "old"), Is.EqualTo("old"));
            Assert.That(set.TryGetLocalPath("new", out _), Is.False);
            var error = await Expect.Throws<ToabaException>(async () => await set.GetLocalPathAsync("unknown"));
            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NotFound));
        }

        [Test]
        public async Task A_set_leaves_the_device_when_removed_when_unused_and_after_150_days_unopened()
        {
            var files = new Dictionary<string, string>();
            foreach (var tag in new[] { "latest", "pack", "old", "event" })
            {
                backend.Release(tag, (tag, tag));
                var downloaded = content.Set("production", "main", tag);
                await downloaded.DownloadAsync();
                files[tag] = LocalPath(downloaded, tag);
            }

            await content.Set("production", "main", "pack").RemoveAsync();

            Assert.That(files.Keys.Where(tag => File.Exists(files[tag])), Is.EquivalentTo(new[] { "latest", "old", "event" }));

            Launch();
            content.Set("production", "main", "event");
            await content.RemoveUnusedSetsAsync();

            Assert.That(files.Keys.Where(tag => File.Exists(files[tag])), Is.EquivalentTo(new[] { "latest", "event" }));

            foreach (var manifest in Directory.GetFiles(Path.Combine(backend.Folder, "sets")))
                File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow.AddDays(-151));
            Launch();
            await set.CleanAsync();

            Assert.That(files.Keys.Where(tag => File.Exists(files[tag])), Is.EquivalentTo(new[] { "latest" }));
        }
    }
}
