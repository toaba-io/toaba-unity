using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;

namespace Toaba.Tests
{
    public class StatusTests
    {
        // A Friday, half an hour before midnight UTC.
        static readonly DateTimeOffset ServerTime = new DateTimeOffset(2026, 11, 13, 23, 30, 0, TimeSpan.Zero);

        TestServer server;
        double seconds;
        bool slow;
        bool connected;
        DateTimeOffset device;
        StatusService status;
        ClockService clock;

        [SetUp]
        public void SetUp()
        {
            server = new TestServer();
            seconds = 1000;
            slow = connected = false;
            device = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
            Launch(gameVersion: "1.3.0");
        }

        void Launch(string gameVersion)
        {
            // While slow, each read of real time moves it 4 s, so a request takes 4 s.
            var api = new ApiClient("pk_test", server.Url, realtime: () => slow ? seconds += 4 : seconds);
            status = new StatusService("app_1", api, () => device, gameVersion, connected: () => connected);
            clock = status.Clock;
        }

        [TearDown]
        public void TearDown() => server.Dispose();

        // A null leaves the field out.
        TestServer.Response Answer(DateTimeOffset time, bool? maintenance = false, string minVersion = null, int? utcOffsetMinutes = null) =>
            server.Answer(200, Json.Serialize(new
            {
                Data = new
                {
                    ServerTime = time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                    Maintenance = maintenance,
                    MinVersion = minVersion,
                    UtcOffsetMinutes = utcOffsetMinutes,
                },
            }));

        void Fail() => server.Answer(503, "{\"error\": \"unavailable\"}");

        async Task SyncAt(DateTimeOffset time, bool? maintenance = false, string minVersion = null, int? utcOffsetMinutes = null)
        {
            Answer(time, maintenance, minVersion, utcOffsetMinutes);
            await clock.SyncAsync();
        }

        [Test]
        public void Unsynced_only_the_display_time_reads_the_device_clock()
        {
            Assert.That(clock.UtcNow, Is.EqualTo(device));
            Assert.That(clock.TryGetUtcNow(out _), Is.False);
            Assert.That(clock.DeviceSkew, Is.Null);
            var reads = new TestDelegate[]
            {
                () => clock.NextReset(TimeSpan.Zero, TimeSpan.Zero),
                () => clock.NextReset(DayOfWeek.Monday, TimeSpan.Zero, TimeSpan.Zero),
                () => clock.IsOpen(ServerTime, ServerTime.AddHours(1)),
                () => clock.Remaining(ServerTime),
            };

            foreach (var read in reads)
                Assert.That(Assert.Throws<ToabaException>(read).Code, Is.EqualTo(ErrorCodes.ClockNotSynced));
        }

        [Test]
        public async Task Once_synced_the_clock_follows_Toaba_and_ignores_the_device_clock()
        {
            await SyncAt(ServerTime);
            seconds += 90;
            device = device.AddYears(10);

            Assert.That(clock.TryGetUtcNow(out var now), Is.True);
            Assert.That(now, Is.EqualTo(ServerTime.AddSeconds(90)));
            Assert.That(clock.UtcNow, Is.EqualTo(now));
        }

        [Test]
        public async Task Device_clock_jumps_over_5_seconds_are_reported_once()
        {
            var jumps = new List<TimeSpan>();
            clock.DeviceClockChanged += jumps.Add;
            await SyncAt(ServerTime);

            seconds += 60;
            device = device.AddSeconds(60).AddHours(1);
            await SyncAt(ServerTime.AddSeconds(60));
            await SyncAt(ServerTime.AddSeconds(60));
            device = device.AddHours(-2);
            await SyncAt(ServerTime.AddSeconds(60));
            device = device.AddSeconds(4);
            await SyncAt(ServerTime.AddSeconds(60));

            Assert.That(jumps, Is.EqualTo(new[] { TimeSpan.FromHours(1), TimeSpan.FromHours(-2) }));
            Assert.That(clock.TryGetUtcNow(out var now), Is.True);
            Assert.That(now, Is.EqualTo(ServerTime.AddSeconds(60)));
        }

        [Test]
        public async Task Device_skew_is_how_far_the_device_is_ahead()
        {
            device = ServerTime.AddMinutes(10);
            await SyncAt(ServerTime);
            Assert.That(clock.DeviceSkew, Is.EqualTo(TimeSpan.FromMinutes(10)));

            device = ServerTime.AddMinutes(-3);
            await SyncAt(ServerTime);
            Assert.That(clock.DeviceSkew, Is.EqualTo(TimeSpan.FromMinutes(-3)));
        }

        [Test]
        public async Task Each_sync_replaces_the_last()
        {
            await SyncAt(ServerTime);
            seconds += 10;
            await SyncAt(ServerTime.AddHours(1));
            seconds += 5;

            Assert.That(clock.UtcNow, Is.EqualTo(ServerTime.AddHours(1).AddSeconds(5)));
        }

        [Test]
        public async Task A_focus_blip_keeps_the_clock_synced()
        {
            await SyncAt(ServerTime);
            Answer(ServerTime);

            status.Resume();
            Assert.That(clock.IsSynced, Is.True);
            Assert.That(status.Syncing, Is.True);
            await clock.SyncAsync();
        }

        [Test]
        public async Task A_resume_after_the_device_clock_moved_unsyncs_until_a_sync_succeeds()
        {
            await SyncAt(ServerTime);
            var jumps = new List<TimeSpan>();
            clock.DeviceClockChanged += jumps.Add;
            device = device.AddMinutes(10);
            Answer(ServerTime.AddMinutes(1));

            status.Resume();
            Assert.That(jumps, Is.EqualTo(new[] { TimeSpan.FromMinutes(10) }));
            Assert.That(clock.TryGetUtcNow(out _), Is.False);

            await clock.SyncAsync();
            Assert.That(clock.TryGetUtcNow(out var now), Is.True);
            Assert.That(now, Is.EqualTo(ServerTime.AddMinutes(1)));
        }

        [Test]
        public async Task Each_sync_updates_the_status_and_raises_only_changes()
        {
            var maintenanceChanges = new List<bool>();
            var updateChanges = new List<bool>();
            status.MaintenanceChanged += maintenanceChanges.Add;
            status.UpdateRequiredChanged += updateChanges.Add;

            await SyncAt(ServerTime, maintenance: false);
            await SyncAt(ServerTime, maintenance: true, minVersion: "1.4.0", utcOffsetMinutes: 120);
            await SyncAt(ServerTime, maintenance: true, minVersion: "1.4", utcOffsetMinutes: 120);
            Assert.That(status.MinVersion, Is.EqualTo("1.4"));

            await SyncAt(ServerTime, maintenance: null);

            Assert.That(status.InMaintenance, Is.False);
            Assert.That(status.MinVersion, Is.Null);
            Assert.That(status.UpdateRequired, Is.False);
            Assert.That(clock.UtcOffset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(maintenanceChanges, Is.EqualTo(new[] { true, false }));
            Assert.That(updateChanges, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public async Task A_failed_sync_keeps_the_last_values()
        {
            await SyncAt(ServerTime, maintenance: true, minVersion: "9", utcOffsetMinutes: 60);
            seconds += 10;

            Fail();
            await Expect.Throws<ToabaException>(async () => await clock.SyncAsync());

            Assert.That(status.InMaintenance, Is.True);
            Assert.That(status.UpdateRequired, Is.True);
            Assert.That(clock.UtcOffset, Is.EqualTo(TimeSpan.FromHours(1)));
            Assert.That(clock.UtcNow, Is.EqualTo(ServerTime.AddSeconds(10)));
        }

        [TestCase("1.4", "1.4.0", false)]
        [TestCase("1.3.9", "1.4.0", true)]
        [TestCase("1.10", "1.9", false)]
        [TestCase("1.4", "1.4.0.1", true)]
        [TestCase("1.4.0-beta", "1.4.0", false)]
        [TestCase("v1.3", "1.4", true)]
        [TestCase("1.3", "V1.4", true)]
        [TestCase("beta", "1.4.0", false)]
        [TestCase("1.0", null, false)]
        [TestCase("9." + Huge, "10", true)]
        [TestCase("1.4", Huge, true)]
        [TestCase("1." + Huge, "1.0" + Huge, false)]
        public void Versions_compare_number_by_number(string version, string minimum, bool below) =>
            Assert.That(GameVersion.IsBelow(version, minimum), Is.EqualTo(below));

        const string Huge = "123456789012345678901234567890";

        [Test]
        public async Task A_synced_handler_sees_the_status_from_the_same_answer()
        {
            (DateTimeOffset, bool, string, bool) seen = default;
            clock.Synced += () =>
                seen = (clock.NextReset(TimeSpan.Zero), status.InMaintenance, status.MinVersion, status.UpdateRequired);

            await SyncAt(ServerTime, maintenance: true, minVersion: "1.4.0", utcOffsetMinutes: 120);

            Assert.That(seen, Is.EqualTo((At(2026, 11, 15, 0, TimeSpan.FromHours(2)), true, "1.4.0", true)));
        }

        [Test]
        public async Task Huge_version_numbers_still_let_the_clock_sync()
        {
            Launch(gameVersion: Huge);
            await SyncAt(ServerTime, minVersion: Huge + ".1");

            Assert.That(clock.IsSynced, Is.True);
            Assert.That(status.UpdateRequired, Is.True);
        }

        [Test]
        public async Task Malformed_status_fields_read_as_defaults_and_the_clock_still_syncs()
        {
            server.Answer(200, "{\"data\": {\"server_time\": \"2026-11-13T23:30:00.000Z\", \"maintenance\": \"yes\", " +
                               "\"min_version\": 4, \"utc_offset_minutes\": 1.5}}");
            await clock.SyncAsync();

            Assert.That(clock.TryGetUtcNow(out var now), Is.True);
            Assert.That(now, Is.EqualTo(ServerTime));
            Assert.That(status.InMaintenance, Is.False);
            Assert.That(status.MinVersion, Is.Null);
            Assert.That(clock.UtcOffset, Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public async Task A_slow_answer_updates_maintenance_but_not_the_clock()
        {
            await SyncAt(ServerTime);
            slow = true;
            await SyncAt(ServerTime.AddHours(1), maintenance: true);
            slow = false;

            Assert.That(status.InMaintenance, Is.True);
            Assert.That(clock.UtcNow, Is.EqualTo(ServerTime.AddSeconds(seconds - 1000)));
        }

        [Test]
        public async Task It_refreshes_every_5_minutes_in_the_foreground_only()
        {
            await SyncAt(ServerTime);
            seconds += 299;
            status.Poll(foreground: true);
            seconds += 1;
            status.Poll(foreground: false);
            Assert.That(status.Syncing, Is.False);

            Answer(ServerTime.AddMinutes(5));
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.True);
            await clock.SyncAsync();
        }

        [Test]
        public async Task While_connected_a_synced_status_isnt_polled()
        {
            connected = true;
            Fail();
            await Expect.Throws<ToabaException>(async () => await clock.SyncAsync());
            seconds += 2;
            Answer(ServerTime);
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.True);
            await clock.SyncAsync();

            seconds += 3600;
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.False);

            connected = false;
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.False, "right after the connection is lost");
            seconds += 300;
            Answer(ServerTime.AddHours(1));
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.True);
            await clock.SyncAsync();
        }

        [Test]
        public async Task A_sync_that_fails_while_connected_is_polled_for()
        {
            await SyncAt(ServerTime);
            connected = true;
            Fail();
            await Expect.Throws<ToabaException>(async () => await status.SyncAgainAsync());

            seconds += 300;
            Answer(ServerTime.AddMinutes(5));
            status.Poll(foreground: true);
            Assert.That(status.Syncing, Is.True);
            await clock.SyncAsync();
        }

        [Test]
        public async Task Syncing_again_doesnt_join_a_sync_from_before_the_change()
        {
            var held = new TaskCompletionSource<bool>();
            Answer(ServerTime, maintenance: false).After = held.Task;
            Answer(ServerTime, maintenance: true);
            var before = clock.SyncAsync();
            await Expect.Until(() => server.Requests.Count == 1);

            await status.SyncAgainAsync();
            held.SetResult(true);
            await before;

            Assert.That(status.InMaintenance, Is.True);
        }

        [Test]
        public async Task Until_synced_failed_syncs_are_retried_with_backoff_up_to_5_minutes()
        {
            Fail();
            await Expect.Throws<ToabaException>(async () => await clock.SyncAsync());

            foreach (var wait in new[] { 2, 5, 15, 30, 60, 120, 300, 300 })
            {
                seconds += wait - 0.5;
                status.Poll(foreground: true);
                Assert.That(status.Syncing, Is.False, $"before {wait} s");

                seconds += 0.5;
                Fail();
                status.Poll(foreground: true);
                Assert.That(status.Syncing, Is.True, $"after {wait} s");
                await Expect.Throws<ToabaException>(async () => await clock.SyncAsync());
            }
        }

        [Test]
        public async Task Resets_fall_in_the_games_offset_across_midnight_and_weeks()
        {
            await SyncAt(ServerTime, utcOffsetMinutes: 120);
            var plusTwo = TimeSpan.FromHours(2); // Saturday 01:30 there
            var minusFive = TimeSpan.FromHours(-5); // Friday 18:30 there

            Assert.That(clock.NextReset(TimeSpan.Zero), Is.EqualTo(At(2026, 11, 15, 0, plusTwo)));
            Assert.That(clock.NextReset(DayOfWeek.Monday, TimeSpan.Zero), Is.EqualTo(At(2026, 11, 16, 0, plusTwo)));

            Assert.That(clock.NextReset(TimeSpan.Zero, plusTwo), Is.EqualTo(At(2026, 11, 15, 0, plusTwo)));
            Assert.That(clock.NextReset(TimeSpan.FromHours(4), plusTwo), Is.EqualTo(At(2026, 11, 14, 4, plusTwo)));
            Assert.That(clock.NextReset(new TimeSpan(18, 30, 0), minusFive),
                Is.EqualTo(At(2026, 11, 14, 18, minusFive).AddMinutes(30)));

            Assert.That(clock.NextReset(DayOfWeek.Monday, TimeSpan.Zero, plusTwo), Is.EqualTo(At(2026, 11, 16, 0, plusTwo)));
            Assert.That(clock.NextReset(DayOfWeek.Saturday, TimeSpan.FromHours(3), plusTwo),
                Is.EqualTo(At(2026, 11, 14, 3, plusTwo)));
            Assert.That(clock.NextReset(DayOfWeek.Saturday, TimeSpan.Zero, plusTwo), Is.EqualTo(At(2026, 11, 21, 0, plusTwo)));
        }

        [Test]
        public async Task Windows_open_at_the_start_and_close_at_the_end()
        {
            await SyncAt(ServerTime);

            Assert.That(clock.IsOpen(ServerTime, ServerTime.AddHours(1)), Is.True);
            Assert.That(clock.IsOpen(ServerTime.AddHours(-1), ServerTime), Is.False);
            Assert.That(clock.Remaining(ServerTime.AddMinutes(5)), Is.EqualTo(TimeSpan.FromMinutes(5)));
            Assert.That(clock.Remaining(ServerTime.AddMinutes(-5)), Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public async Task The_status_request_carries_no_client_context()
        {
            Answer(ServerTime);
            await new ToabaClient("app_1", new ApiClient("pk_test", server.Url), new MemoryStore()).Clock.SyncAsync();

            var request = server.Requests.Single();
            Assert.That(request.Path, Is.EqualTo("/v1/apps/app_1/status"));
            Assert.That(request.Headers.Keys, Has.None.StartsWith("x-toaba-"));
        }

        static DateTimeOffset At(int year, int month, int day, int hour, TimeSpan offset) =>
            new DateTimeOffset(year, month, day, hour, 0, 0, offset);
    }
}
