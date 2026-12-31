using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using Toaba.Tests.GameDefinitions;
using UnityEngine;
using static Toaba.Tests.GameDataBackend;

namespace Toaba.Tests
{
    public class LiveValuesTests
    {
        const string Attack = "q2w3e4r5";
        static readonly DateTimeOffset Now = new DateTimeOffset(2027, 10, 29, 12, 0, 0, TimeSpan.Zero);

        GameDataBackend backend;
        MemoryStore store;
        List<string> warnings;
        List<TimeSpan> waits;
        Foreground foreground;
        PlayersService players;
        GameDataService gameData;
        double realtime;
        bool startWaitEnds;
        Func<int> updates;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            store = new MemoryStore();
            warnings = new List<string>();
            waits = new List<TimeSpan>();
            foreground = new Foreground();
            realtime = 1000;
            startWaitEnds = false;
            backend.Deploy("change_1",
                (2, 0, new[]
                {
                    Hero(1, "Aria", (Attack, 20), ("m5n6b7v8", 60)),
                    Hero(2, "Bo", ("w8e2r5ty", 1)),
                }),
                (4, 0, new[] { Instance(10, ("n1n2n3n4", 60)) }));

            var api = new ApiClient("pk_test", backend.Server.Url, Wait, () => realtime);
            var client = backend.Launch(store, log: warnings.Add, lifecycle: foreground.Lifecycle, api: api);
            client.Clock.Set(Now, realtime, realtime);
            players = client.Players;
            gameData = client.GameData;
            updates = GameDataEvents.Downloads(gameData);
        }

        [TearDown]
        public void TearDown()
        {
            backend.Dispose();
            foreground.Dispose();
        }

        // Returns at once, except the wait for what's live at launch, which ends only when the test says.
        Awaitable Wait(TimeSpan wait, CancellationToken cancellation)
        {
            waits.Add(wait);
            var done = new AwaitableCompletionSource();
            if (wait != TimeSpan.FromSeconds(3) || startWaitEnds)
                done.SetResult();
            return done.Awaitable;
        }

        void Live(string version, params (long, string, object)[] overrides) => LiveUntil(null, version, overrides);

        void LiveUntil(DateTimeOffset? end, string version, params (long, string, object)[] overrides) =>
            backend.Live["pl_1"] = (version, end?.ToString("O"), overrides);

        async Task LoadedAsync()
        {
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
        }

        // Moves time on and lets the game's next frame see it.
        void Pass(TimeSpan time)
        {
            realtime += time.TotalSeconds;
            gameData.Poll();
        }

        static int AttackOf(long hero) => GameData.Get<Hero>(hero).Attack;

        [Test]
        public async Task The_first_load_has_the_live_values_however_they_are_read()
        {
            Live("v1",
                (1, Attack, 99), (1, "z9x8c7v6", Values(("b5n4m3q2", 7))), (1, "a1s2d3f4", new[] { 2 }), (1, "m5n6b7v8", null),
                (2, "t7y6u5i4", "Sir"), (10, "n1n2n3n4", 80),
                (999, Attack, 1), (1, "zzzzzzzz", 1));

            await LoadedAsync();

            var aria = GameData.Get<Hero>(1);
            Assert.That((aria.Attack, aria.Stats.Hp, aria.Friends.Single().Value.Title), Is.EqualTo((99, 7, "Sir")));
            Assert.That(aria.Cooldown, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(GameData.Find<Hero>("Aria"), Is.SameAs(aria));
            Assert.That(GameData.Get<Hero>(2).Rival.Value, Is.SameAs(aria));
            Assert.That(GameData.All<Hero>().Select(hero => hero.Attack), Is.EqualTo(new[] { 99, 10 }));
            Assert.That(GameData.Get<Settings>().MaxLevel, Is.EqualTo(80));
            Assert.That((GameData.HasUpdate, updates()), Is.EqualTo((false, 0)));
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public async Task A_campaign_starts_and_ends_as_an_update_within_a_minute_of_its_dates()
        {
            LiveUntil(Now.AddHours(1), "v0");
            await LoadedAsync();
            LiveUntil(Now.AddHours(2), "v1", (1, Attack, 99));

            Pass(TimeSpan.FromMinutes(59));
            Pass(TimeSpan.Zero);
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(1));

            Pass(TimeSpan.FromMinutes(1));
            Pass(TimeSpan.FromMinutes(1));
            await Expect.Until(() => GameData.HasUpdate);
            Assert.That((backend.LiveRequests().Length, updates(), AttackOf(1)), Is.EqualTo((2, 1, 20)));

            Assert.That(await GameData.ApplyAsync(), Is.True);
            Assert.That((AttackOf(1), GameData.HasUpdate), Is.EqualTo((99, false)));

            Live("v0");
            Pass(TimeSpan.FromHours(1));
            Pass(TimeSpan.FromMinutes(1));
            await Expect.Until(() => GameData.HasUpdate);
            await GameData.ApplyAsync();
            Assert.That((AttackOf(1), updates()), Is.EqualTo((20, 2)));
        }

        [Test]
        public async Task The_first_load_waits_three_seconds_at_most_and_a_later_answer_is_an_update()
        {
            startWaitEnds = true;
            backend.LiveDeferred = new TaskCompletionSource<bool>();
            Live("v1", (1, Attack, 99));

            await LoadedAsync();
            Assert.That((AttackOf(1), GameData.HasUpdate, waits.Single().TotalSeconds), Is.EqualTo((20, false, 3.0)));

            backend.LiveDeferred.SetResult(true);
            await Expect.Until(() => updates() == 1);
            await GameData.ApplyAsync();
            Assert.That(AttackOf(1), Is.EqualTo(99));
        }

        [Test]
        public async Task Signing_in_after_the_load_and_signing_out_change_the_values()
        {
            Live("v1", (1, Attack, 99));
            await gameData.LoadAsync();
            Assert.That((AttackOf(1), backend.LiveRequests().Length), Is.EqualTo((20, 0)));

            await players.SignInAnonymouslyAsync();
            await Expect.Until(() => updates() == 1);
            await GameData.ApplyAsync();
            Assert.That(AttackOf(1), Is.EqualTo(99));

            await players.SignOutAsync();
            await Expect.Until(() => updates() == 2);
            await GameData.ApplyAsync();
            Assert.That(AttackOf(1), Is.EqualTo(20));
        }

        [Test]
        public async Task Returning_to_the_game_asks_at_once_and_a_failed_request_is_made_again_within_a_minute()
        {
            await LoadedAsync();
            Live("v1", (1, Attack, 99));

            backend.LiveFails = true;
            foreground.Resume();
            await Expect.Until(() => backend.LiveRequests().Length == 2);
            await gameData.CheckAsync();
            backend.LiveFails = false;
            await Expect.Until(() =>
            {
                Pass(TimeSpan.FromMinutes(1));
                return GameData.HasUpdate;
            });

            await GameData.ApplyAsync();
            Assert.That(AttackOf(1), Is.EqualTo(99));
        }

        [Test]
        public async Task A_request_that_failed_at_launch_is_made_again_within_a_minute_and_not_at_once()
        {
            Live("v1", (1, Attack, 99));
            backend.LiveFails = true;
            await LoadedAsync();
            await gameData.CheckAsync();
            Assert.That((AttackOf(1), backend.LiveRequests().Length), Is.EqualTo((20, 1)));

            backend.LiveFails = false;
            Pass(TimeSpan.FromMinutes(1));
            await Expect.Until(() => updates() == 1);
        }

        [Test]
        public async Task A_player_who_signs_in_while_the_last_ones_request_fails_gets_their_values_at_once()
        {
            await LoadedAsync();
            backend.LiveFails = true;
            backend.LiveDeferred = new TaskCompletionSource<bool>();
            foreground.Resume();
            await Expect.Until(() => backend.LiveRequests().Length == 2);
            var held = backend.LiveDeferred;
            backend.LiveFails = false;
            backend.LiveDeferred = null;
            backend.PlayerId = "pl_2";
            backend.Live["pl_2"] = ("v2", null, new[] { (1L, Attack, (object)50) });

            await players.SignOutAsync();
            await players.SignInAnonymouslyAsync();
            held.SetResult(true);

            await Expect.Until(() => updates() == 1);
            Assert.That(await GameData.ApplyAsync(), Is.True);
            Assert.That(AttackOf(1), Is.EqualTo(50));
        }

        [Test]
        public async Task A_deploy_and_live_values_apply_together()
        {
            await LoadedAsync();
            backend.Deploy("change_2", (2, 0, new[] { Hero(1, "Aria II", (Attack, 30)) }));
            Live("v1", (1, Attack, 99));

            Assert.That(await GameData.UpdateAsync(), Is.True);

            Assert.That((GameData.ChangeId, GameData.Get<Hero>(1).Key, AttackOf(1)), Is.EqualTo(("change_2", "Aria II", 99)));
            Assert.That(await GameData.UpdateAsync(), Is.False);
        }

        [Test]
        public async Task A_call_sends_the_version_the_game_shows()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            Answers("v1");

            await Functions.CallAsync("buy");
            Live("v2", (1, Attack, 50));
            await gameData.AskAsync();
            await Functions.CallAsync("buy");
            await GameData.ApplyAsync();
            await Functions.CallAsync("buy");
            Live("v3", (1, Attack, 50)); // published again with the same values
            await gameData.AskAsync();
            await Functions.CallAsync("buy");

            Assert.That(SentVersions(), Is.EqualTo(new[] { "v1", "v1", "v2", "v3" }));
            Assert.That((GameData.HasUpdate, updates()), Is.EqualTo((false, 1)));
        }

        [Test]
        public async Task A_call_sends_no_version_of_another_players_values()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            Answers("v1");
            await players.SignOutAsync();
            backend.PlayerId = "pl_2";
            backend.LiveDeferred = new TaskCompletionSource<bool>();

            await players.SignInAnonymouslyAsync();
            await Functions.CallAsync("buy");

            Assert.That(SentVersions(), Is.EqualTo(new string[] { null }));
            backend.LiveDeferred.SetResult(true);
            await Expect.Until(() => GameData.HasUpdate);
        }

        [Test]
        public async Task A_function_with_other_live_values_makes_the_game_ask_within_a_minute()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            Live("v2", (1, Attack, 50));
            Answers("v2");

            await Functions.CallAsync("buy");
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(1));
            Pass(TimeSpan.FromMinutes(1));
            await Expect.Until(() => GameData.HasUpdate);
            await GameData.ApplyAsync();

            Assert.That((AttackOf(1), backend.LiveRequests().Length), Is.EqualTo((50, 2)));
        }

        [Test]
        public async Task A_call_that_changes_the_players_items_or_counters_makes_the_game_ask_at_once()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            Answers("v1", "collectibles");
            await Functions.CallAsync("buy");
            Pass(TimeSpan.Zero);
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(1));

            Live("v2", (1, Attack, 50));
            Answers("v2", "counters, records");
            await Functions.CallAsync("buy");
            Pass(TimeSpan.Zero);
            await Expect.Until(() => GameData.HasUpdate);

            await GameData.ApplyAsync();
            Assert.That((AttackOf(1), backend.LiveRequests().Length), Is.EqualTo((50, 2)));
        }

        [Test]
        public async Task A_request_made_before_the_players_change_is_followed_by_another()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            backend.LiveDeferred = new TaskCompletionSource<bool>();
            foreground.Resume();
            await Expect.Until(() => backend.LiveRequests().Length == 2);

            Answers("v2", "collectibles");
            await Functions.CallAsync("buy");
            backend.LiveDeferred.SetResult(true);
            await gameData.AskAsync();
            Assert.That(GameData.HasUpdate, Is.False);

            Live("v2", (1, Attack, 50));
            Pass(TimeSpan.Zero);
            await Expect.Until(() => GameData.HasUpdate);
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(3));
        }

        [Test]
        public async Task A_stored_answer_makes_the_game_ask_at_once()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            Live("v2", (1, Attack, 50));
            Answers("unknown");

            await Functions.CallAsync("buy");
            Pass(TimeSpan.Zero);
            await Expect.Until(() => GameData.HasUpdate);
            Pass(TimeSpan.Zero);
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task A_change_undone_while_the_game_asks_leaves_no_update()
        {
            Live("v1", (1, Attack, 99));
            await LoadedAsync();
            backend.LiveDeferred = new TaskCompletionSource<bool>();
            Live("v2", (1, Attack, 50));
            Answers("v2", "collectibles");
            await Functions.CallAsync("buy");
            Pass(TimeSpan.Zero);
            await Expect.Until(() => backend.LiveRequests().Length == 2);

            Live("v1", (1, Attack, 99));
            Answers("v1", "collectibles");
            await Functions.CallAsync("buy");
            backend.LiveDeferred.SetResult(true);
            await gameData.AskAsync();
            Assert.That(GameData.HasUpdate, Is.True);

            Pass(TimeSpan.Zero);
            await Expect.Until(() => !GameData.HasUpdate);
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(3));
        }

        [Test]
        public async Task UpdateAsync_waits_a_second_when_functions_are_behind_the_game()
        {
            Live("v2", (1, Attack, 50));
            await LoadedAsync();
            Answers("v1");
            await Functions.CallAsync("buy");
            waits.Clear();

            Assert.That(await GameData.UpdateAsync(), Is.False);
            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1 }));

            Answers("v3");
            await Functions.CallAsync("buy");
            Live("v3", (1, Attack, 40));
            waits.Clear();
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That((AttackOf(1), waits.Count), Is.EqualTo((40, 0)));
        }

        void Answers(string version, string changedState = "") =>
            backend.Functions = _ => TestServer.Response.Text(200, "{}",
                ("X-Toaba-LiveOps", version), ("X-Toaba-State-Changed", changedState));

        string[] SentVersions() => backend.Server.Requests
            .Where(request => request.Path == "/v1/functions/buy")
            .Select(request => request.Headers.TryGetValue("X-Toaba-LiveOps", out var version) ? version : null)
            .ToArray();
    }
}
