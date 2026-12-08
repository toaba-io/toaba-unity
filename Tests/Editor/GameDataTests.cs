using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using static Toaba.Tests.GameDataBackend;

namespace Toaba.Tests
{
    public class GameDataTests
    {
        GameDataBackend backend;
        List<TimeSpan> waits;
        List<string> warnings;
        GameDataService gameData;
        GameObject host;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            waits = new List<TimeSpan>();
            warnings = new List<string>();
            Launch();
        }

        [TearDown]
        public void TearDown()
        {
            backend.Dispose();
            if (host != null)
                UnityEngine.Object.DestroyImmediate(host);
        }

        // A new service over the same folder, as after the game restarts.
        void Launch(string gameVersion = "1.4.0", AppLifecycle lifecycle = null) =>
            gameData = new GameDataService(
                "app_1", backend.Api(waits), "production", backend.Folder, gameVersion, warnings.Add, _ => null, lifecycle);

        // Loads a first deploy of the parts, then forgets the requests that took.
        async Task LoadedAsync(params (long Template, int Part, Dictionary<string, object>[] Instances)[] parts)
        {
            backend.Deploy("change_1", parts);
            await gameData.LoadAsync();
            await gameData.CheckAsync();
            backend.Server.ClearRequests();
        }

        static (long Template, int Part, Dictionary<string, object>[] Instances) Part(
            long template, int part, params Dictionary<string, object>[] instances) => (template, part, instances);

        static Dictionary<string, object> Hero(long id, string name) => Instance(id, ("k3x9ab2f", name));

        IEnumerable<string> Names(long template) =>
            gameData.Snapshot.Rows(template).Select(row => row.Value("k3x9ab2f").Text());

        [Test]
        public async Task The_first_launch_waits_for_the_whole_deploy_and_later_launches_start_from_the_device()
        {
            backend.Deploy("change_1",
                Part(2, 1, Hero(1001, "Cid")),
                Part(2, 0, Hero(2, "Bo"), Hero(1, "Aria")),
                Part(5, 0, Hero(7, "Sword")));

            var first = gameData.LoadAsync();
            var second = gameData.LoadAsync();
            await first;
            await second;

            Assert.That(gameData.Snapshot.Templates, Is.EqualTo(new[] { 2L, 5L }));
            Assert.That(gameData.Snapshot.Rows(2).Select(row => row.Number), Is.EqualTo(new[] { 1L, 2L, 1001L }));
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Bo", "Cid" }));
            Assert.That(gameData.Snapshot.Rows(9), Is.Empty);
            Assert.That(gameData.Snapshot.Change, Is.EqualTo("change_1"));
            Assert.That(gameData.Snapshot.DeployTime, Is.EqualTo(new DateTimeOffset(2026, 11, 15, 10, 42, 7, 120, TimeSpan.Zero)));
            Assert.That(gameData.Snapshot.DefinitionsSha256, Is.EqualTo(backend.Definitions));
            Assert.That(backend.BookmarkRequests(), Has.Length.EqualTo(1));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(4));

            // Nothing new: only the bookmark is asked for.
            Launch();
            await gameData.LoadAsync();
            await gameData.CheckAsync();

            Assert.That(backend.BookmarkRequests(), Has.Length.EqualTo(2));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(4));
            Assert.That(gameData.HasUpdate, Is.False);

            backend.Server.Dispose();
            Launch();
            await gameData.LoadAsync();

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Bo", "Cid" }));
            Assert.That(Names(5), Is.EqualTo(new[] { "Sword" }));
        }

        // Overwrites a stored file with zeros of the same length.
        void Damage(string sha256)
        {
            var stored = Path.Combine(backend.Folder, "files", sha256);
            File.WriteAllBytes(stored, new byte[new FileInfo(stored).Length]);
        }

        [Test]
        public async Task A_damaged_file_of_the_deploy_in_use_is_downloaded_again_at_the_next_launch()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")), Part(2, 1, Hero(1001, "Cid")));
            var damaged = backend.Parts[(2, 1)];
            Damage(damaged);

            Launch();
            await gameData.LoadAsync();

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Cid" }));
            Assert.That(backend.ObjectRequests().Select(request => request.Path), Is.EqualTo(new[] { "/objects/" + damaged }));
        }

        [Test]
        public async Task A_damaged_file_of_a_pending_deploy_is_downloaded_again_and_the_deploy_applies()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            await gameData.CheckAsync();
            var damaged = backend.Parts[(2, 0)];
            Damage(damaged);
            backend.Server.ClearRequests();

            Launch();
            await gameData.LoadAsync();
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria" }));
            await gameData.CheckAsync();

            Assert.That(backend.ObjectRequests().Select(request => request.Path), Is.EqualTo(new[] { "/objects/" + damaged }));
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria II" }));
        }

        [Test]
        public async Task A_first_launch_with_no_deploy_or_no_connection_has_no_data()
        {
            var none = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());
            backend.Server.Dispose();
            var offline = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());

            Assert.That((none.Code, none.Status), Is.EqualTo((ErrorCodes.NotFound, 404)));
            Assert.That(offline.Code, Is.EqualTo(ErrorCodes.NetworkError));
            Assert.That(gameData.IsLoaded, Is.False);
            Assert.Throws<InvalidOperationException>(() => _ = gameData.Snapshot);
        }

        [Test]
        public async Task A_new_deploy_downloads_only_its_changed_part_and_is_used_from_the_next_launch_or_ApplyAsync()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")), Part(2, 1, Hero(1001, "Cid")));
            var downloads = 0;
            gameData.UpdateDownloaded += () => downloads++;

            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria")), Part(2, 1, Hero(1001, "Cid II")));
            await gameData.CheckAsync();

            var fetched = backend.ObjectRequests().Select(request => request.Path).ToArray();
            Assert.That(fetched, Has.Length.EqualTo(2));
            Assert.That(fetched, Does.Contain("/objects/" + backend.Parts[(2, 1)]));
            Assert.That((downloads, gameData.HasUpdate), Is.EqualTo((1, true)));
            var oldRows = gameData.Snapshot.Rows(2);
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Cid" }));

            Assert.That(await gameData.ApplyAsync(), Is.True);

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Cid II" }));
            Assert.That(gameData.Snapshot.Change, Is.EqualTo("change_2"));
            Assert.That(oldRows[1].Value("k3x9ab2f").Text(), Is.EqualTo("Cid"));
            Assert.That(gameData.HasUpdate, Is.False);
            Assert.That(await gameData.ApplyAsync(), Is.False);

            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            await gameData.CheckAsync();
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria", "Cid II" }));
            backend.Server.Dispose();
            Launch();
            await gameData.LoadAsync();

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria III" }));
            Assert.That(gameData.Snapshot.Change, Is.EqualTo("change_3"));
        }

        [Test]
        public async Task A_file_gone_during_a_download_restarts_it_from_the_bookmarks_new_deploy()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            var gone = backend.Parts[(2, 0)];
            backend.AfterBookmark = () =>
            {
                backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
                backend.Gone.Add(gone);
            };

            await gameData.CheckAsync();
            await gameData.ApplyAsync();

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria III" }));
            Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1) }));
        }

        [Test]
        public async Task A_file_that_doesnt_match_its_hash_fails_the_load_until_it_does()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            backend.Tampered[backend.Parts[(2, 0)]] = Encoding.UTF8.GetBytes("{\"format\":1}");

            var error = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.HashMismatch));
            Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }));
            Assert.That(gameData.IsLoaded, Is.False);

            backend.Tampered.Clear();
            await gameData.LoadAsync();

            Assert.That(Names(2), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task A_part_download_that_stopped_resumes_where_it_stopped()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            var sha256 = backend.Parts[(2, 0)];
            Directory.CreateDirectory(Path.Combine(backend.Folder, "files"));
            File.WriteAllBytes(Path.Combine(backend.Folder, "files", sha256 + ".part"), backend.Object(sha256).Take(10).ToArray());

            await gameData.LoadAsync();

            Assert.That(backend.ObjectRequests(sha256).Single().Headers["Range"], Is.EqualTo("bytes=10-"));
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task A_file_that_fails_to_download_is_tried_again()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            backend.FailingObjects = 2;

            await gameData.LoadAsync();

            Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }));
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task Returning_to_the_game_checks_for_a_new_deploy()
        {
            host = new GameObject("Toaba");
            var lifecycle = host.AddComponent<AppLifecycle>();
            Launch(lifecycle: lifecycle);
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            var downloaded = new TaskCompletionSource<bool>();
            gameData.UpdateDownloaded += () => downloaded.TrySetResult(true);

            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            lifecycle.Changed(false);
            lifecycle.Changed(true);

            Assert.That(await Task.WhenAny(downloaded.Task, Task.Delay(TimeSpan.FromSeconds(10))), Is.SameAs(downloaded.Task));
            Assert.That(backend.BookmarkRequests(), Has.Length.EqualTo(1));
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That(Names(2), Is.EqualTo(new[] { "Aria II" }));
        }

        [Test]
        public async Task A_build_below_the_minimum_version_keeps_the_data_it_has()
        {
            backend.MinClientVersion = "1.5";
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));

            var error = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.UpdateRequired));
            Assert.That(backend.ObjectRequests(), Is.Empty);

            backend.MinClientVersion = "1.4";
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            await gameData.LoadAsync();
            await gameData.CheckAsync();
            backend.MinClientVersion = "1.5";
            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            backend.Server.ClearRequests();
            await gameData.CheckAsync();

            Assert.That(backend.ObjectRequests(), Is.Empty);
            Assert.That(gameData.HasUpdate, Is.False);
            Assert.That(gameData.Snapshot.Change, Is.EqualTo("change_2"));
        }

        [Test]
        public async Task Data_in_an_unknown_format_asks_for_a_newer_SDK()
        {
            backend.Format = 2;
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));

            var error = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.UnexpectedResponse));
            Assert.That(error.Message, Does.Contain("Update the SDK"));
        }

        [Test]
        public async Task Values_read_as_their_type_and_another_type_reads_as_null_with_one_warning_per_template_and_parameter()
        {
            const string part = @"{""format"":1,""instances"":[
                {""a1s2d3f4"":[16,18],""b0"":true,""d0"":2.5,""h1"":""0001-01-01T00:00:00Z"",""h2"":""2026-11-15T10:42:07.123456+00:00"",
                 ""id"":15,""k3x9ab2f"":""Axe"",""m5"":30,""p0q7m1zt"":""c0mm0n01"",""w8e2r5ty"":16,""x0"":4,""big"":5000000000,
                 ""z9x8c7v6"":{""b5n4m3q2"":40},""l0"":[{""b5n4m3q2"":1},{""b5n4m3q2"":""two""}]},
                {""id"":16,""k3x9ab2f"":7,""z9x8c7v6"":{""b5n4m3q2"":""forty""}}],""part"":0,""template"":12}";
            var rows = new List<GameDataRow>();
            await GameDataSnapshot.ReadPartAsync(new StringReader(part), 12, 0, new GameDataLog(warnings.Add), rows);
            var axe = rows[0];

            Assert.That(axe.Number, Is.EqualTo(15));
            Assert.That(axe.Value("k3x9ab2f").Text(), Is.EqualTo("Axe"));
            Assert.That(axe.Value("w8e2r5ty").Integer(), Is.EqualTo(16));
            Assert.That(axe.Value("d0").Decimal(), Is.EqualTo(2.5));
            Assert.That(axe.Value("x0").Decimal(), Is.EqualTo(4.0));
            Assert.That(axe.Value("b0").Boolean(), Is.True);
            Assert.That(axe.Value("h1").Time(), Is.EqualTo(new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            var time = axe.Value("h2").Time().Value;
            Assert.That((time, time.Kind), Is.EqualTo((new DateTime(2026, 11, 15, 10, 42, 7, DateTimeKind.Utc).AddTicks(1234560), DateTimeKind.Utc)));
            Assert.That(axe.Value("m5").Duration(), Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(axe.Value("p0q7m1zt").Choice(), Is.EqualTo("c0mm0n01"));
            Assert.That(axe.Value("w8e2r5ty").Reference(), Is.EqualTo(16));
            Assert.That(axe.Value("z9x8c7v6").Component().Value("b5n4m3q2").Integer(), Is.EqualTo(40));
            Assert.That(axe.Value("z9x8c7v6").Component().Number, Is.EqualTo(0));
            Assert.That(axe.Value("a1s2d3f4").List().Select(value => value.Reference()), Is.EqualTo(new long?[] { 16, 18 }));
            Assert.That(axe.Value("l0").List().Select(value => value.Component().Value("b5n4m3q2").Integer()), Is.EqualTo(new int?[] { 1, null }));

            // Absent values read as null, and only a required one warns.
            Assert.That(axe.Value("t7y6u5i4").Absent, Is.True);
            Assert.That(axe.Value("t7y6u5i4").Text(), Is.Null);
            Assert.That(axe.Value("t7y6u5i4").List(), Is.Empty);
            Assert.That(axe.Value("t7y6u5i4").Component(), Is.Null);
            Assert.That(warnings, Has.Count.EqualTo(1));
            Assert.That(axe.Required("t7y6u5i4").Integer(), Is.Null);
            Assert.That(GameDataRow.Empty.Required("b5n4m3q2").Absent, Is.True);
            Assert.That(default(GameDataValue).Integer(), Is.Null);

            // Another type reads as null, with one warning per template and parameter.
            Assert.That(axe.Value("big").Integer(), Is.Null);
            Assert.That(axe.Value("big").Decimal(), Is.EqualTo(5000000000.0));
            Assert.That(axe.Value("k3x9ab2f").Integer(), Is.Null);
            Assert.That(rows[1].Value("k3x9ab2f").Text(), Is.Null);
            Assert.That(rows[1].Value("z9x8c7v6").Component().Value("b5n4m3q2").Integer(), Is.Null);
            Assert.That(warnings, Is.EqualTo(new[]
            {
                "Game data of template 12, instance 15: parameter l0.b5n4m3q2 holds a text where a 32-bit integer was expected.",
                "Game data of template 12, instance 15: parameter t7y6u5i4 is required and has no value.",
                "Game data of template 12, instance 15: parameter big holds an integer where a 32-bit integer was expected.",
                "Game data of template 12, instance 15: parameter k3x9ab2f holds a text where a 32-bit integer was expected.",
                "Game data of template 12, instance 16: parameter z9x8c7v6.b5n4m3q2 holds a text where a 32-bit integer was expected.",
            }));
        }
    }
}
