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
    public class StateTests
    {
        const string RevisionHeader = "X-Toaba-State-Revision";
        const string Time = "2026-12-06T09:58:30.114210Z";
        const string Later = "2026-12-06T10:01:00Z";
        static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        GameDataBackend backend;
        MemoryStore store;
        PlayersService players;
        StateService state;
        ClockService clock;
        double seconds;
        GameObject host;
        List<string> warnings;
        int changes;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            store = new MemoryStore();
            warnings = new List<string>();
            seconds = 1000;
            changes = 0;
            GameDataSchema_.Register_(definitionsSha256: backend.Definitions);
            Launch();
        }

        [TearDown]
        public void TearDown()
        {
            backend.ListHeld?.TrySetResult(true);
            ToabaClient.Shared = null;
            backend.Dispose();
            if (host != null)
                UnityEngine.Object.DestroyImmediate(host);
        }

        void Launch(AppLifecycle lifecycle = null)
        {
            var api = backend.Api();
            var client = new ToabaClient("app_1", api, store);
            players = client.Players;
            client.GameData = new GameDataService("app_1", api, players, backend.Folder, "1.4.0", _ => { }, _ => null);
            clock = new StatusService("app_1", new ApiClient("pk_test", backend.Server.Url, realtime: () => seconds)).Clock;
            client.State = state = new StateService(players, clock, lifecycle, warnings.Add);
            state.Changed += () => changes++;
            ToabaClient.Shared = client;
        }

        // Loads game data with currencies 1 to 3 and shard 4, and signs in.
        async Task SignedInAsync()
        {
            backend.Deploy("change_1",
                (6, 0, new[] { Instance(1), Instance(2), Instance(3) }),
                (7, 0, new[] { Instance(4) }));
            await GameData.LoadAsync();
            await players.SignInAnonymouslyAsync();
        }

        void Frame(double passed)
        {
            seconds += passed;
            state.Poll();
        }

        void SyncedAt(DateTimeOffset time) => clock.Set(time, seconds, seconds);

        Counter Bought => State.Counter(Currency(1).BoughtToday);

        async Task LoadedAsync()
        {
            await SignedInAsync();
            await State.LoadAsync();
            backend.Server.ClearRequests();
            changes = 0;
        }

        static Currency Currency(long number) => GameData.Get<Currency>(number);

        void Answer(string revision) => backend.Functions = _ => revision == null
            ? TestServer.Response.Text(200, "{\"title\":\"Sword\"}")
            : TestServer.Response.Text(200, "{\"title\":\"Sword\"}", (RevisionHeader, revision));

        TestServer.Request[] Listed(string list) =>
            backend.StateRequests().Where(request => request.Path == StatePath + "/" + list).ToArray();

        static string Query(TestServer.Request request, string name) => ApiClient.ParseQuery(request.Target)[name];

        Task Loaded()
        {
            var loaded = new TaskCompletionSource<bool>();
            state.Changed += () =>
            {
                if (state.IsLoaded)
                    loaded.TrySetResult(true);
            };
            return loaded.Task;
        }

        static async Task<T> Run<T>(Func<Awaitable<T>> call) => await call();

        static async Task Run(Func<Awaitable> call) => await call();

        // Holds the next list requests at Toaba until the returned source completes.
        TaskCompletionSource<bool> HoldLists() => backend.ListHeld = new TaskCompletionSource<bool>();

        // Signs pl_2 in under profile second, then returns to the default profile, signed out.
        async Task SecondPlayerSavedAsync()
        {
            players.SwitchProfile("second");
            backend.PlayerId = "pl_2";
            await players.SignInAnonymouslyAsync();
            players.SwitchProfile("default");
            backend.PlayerId = "pl_1";
        }

        [Test]
        public async Task Loading_reads_every_page_of_both_lists_at_the_revision_the_state_has()
        {
            backend.Revision = 7;
            backend.Items.AddRange(new[] { (2L, 0L, 5L), (3L, 4L, 6L), (1L, 500L, 7L) });
            backend.Counters.AddRange(new[] { (33L, 1L, 9L, 6L, Time, Later), (33L, 3L, 2L, 7L, Time, null), (32L, 0L, 1L, 7L, Time, null) });
            await SignedInAsync();

            await State.LoadAsync();

            foreach (var pages in new[] { Listed("items"), Listed("counters") })
            {
                Assert.That(pages.Select(page => Query(page, "page_token")), Is.EqualTo(new[] { null, "2" }));
                Assert.That(pages.Select(page => (Query(page, "page_size"), Query(page, "filter"))), Is.All.EqualTo(("1000", (string)null)));
            }
            Assert.That(State.IsLoaded, Is.True);
            Assert.That(new[] { 1, 2, 3 }.Select(number => State.Quantity(Currency(number))), Is.EqualTo(new[] { 500L, 0L, 4L }));
            var bought = State.Counter(Currency(1).BoughtToday);
            Assert.That((bought.Value, bought.UpdateTime, bought.ExpireTime),
                Is.EqualTo((9L, (DateTimeOffset?)DateTimeOffset.Parse(Time), (DateTimeOffset?)DateTimeOffset.Parse(Later))));
            Assert.That(State.Counter(Currency(3).BoughtToday).ExpireTime, Is.Null);
            Assert.That(State.Counter(Currency(3).BoughtToday).Value, Is.EqualTo(2));
            Assert.That(State.Counter(new PlayerCounter(32, 0)).Value, Is.EqualTo(1));
            Assert.That(State.Counter(Currency(2).BoughtToday), Is.EqualTo(default(Counter)));
            Assert.That(state.Snapshot.Revision, Is.EqualTo(7));
            Assert.That(State.Owned<Currency>().Select(currency => currency.Number), Is.EqualTo(new[] { 1L, 3L }));
            Assert.That(State.Owned<Currency>(), Is.SameAs(State.Owned<Currency>()));
            Assert.That(State.Owned<Shard>(), Is.Empty);
        }

        [Test]
        public void Reads_before_loading_throw_state_not_loaded()
        {
            var reads = new TestDelegate[]
            {
                () => State.Quantity(new Currency()),
                () => State.Counter(new PlayerCounter(33, 1)),
                () => State.Owned<Currency>(),
            };

            foreach (var read in reads)
                Assert.That(Assert.Throws<ToabaException>(read).Code, Is.EqualTo(ErrorCodes.StateNotLoaded));
        }

        [Test]
        public async Task A_function_call_returns_once_caught_up_and_holds_the_revision_its_answer_told()
        {
            backend.Revision = 3;
            backend.Items.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 6;
            backend.Items[0] = (1, 7, 5);
            backend.Items.Add((2, 2, 6));
            backend.Counters.Add((33, 1, 4, 5, Time, null));
            Answer("5");

            await Functions.CallAsync("shop/buy");

            Assert.That((State.Quantity(Currency(1)), State.Quantity(Currency(2))), Is.EqualTo((7L, 2L)));
            Assert.That(State.Counter(Currency(1).BoughtToday).Value, Is.EqualTo(4));
            Assert.That((state.Snapshot.Revision, changes), Is.EqualTo((5L, 1)));
            Assert.That(Listed("items").Concat(Listed("counters")).Select(request => Query(request, "filter")),
                Is.EqualTo(new[] { "state_revision > 3", "state_revision > 3" }));
        }

        [Test]
        public async Task An_answer_not_ahead_of_the_state_held_or_without_a_revision_sends_no_request()
        {
            backend.Revision = 5;
            await LoadedAsync();

            foreach (var revision in new[] { "5", "4", null })
            {
                Answer(revision);
                await Functions.CallAsync("shop/buy");
            }

            Assert.That(backend.StateRequests(), Is.Empty);
            Assert.That((changes, state.Snapshot.Revision), Is.EqualTo((0, 5L)));
        }

        [Test]
        public async Task One_list_failing_adopts_nothing_and_doesnt_fail_the_call_and_the_next_answer_catches_up()
        {
            backend.Revision = 3;
            backend.Items.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 4;
            backend.Items[0] = (1, 8, 4);
            backend.FailingList = "counters";
            Answer("4");

            var weapon = await Functions.CallAsync<Weapon>("shop/buy");

            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision, changes), Is.EqualTo((10L, 3L, 0)));
            Assert.That(warnings, Has.Count.EqualTo(1));

            backend.FailingList = null;
            backend.Server.ClearRequests();
            await Functions.CallAsync("shop/buy");

            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision, changes), Is.EqualTo((8L, 4L, 1)));
            Assert.That(Query(Listed("items").Single(), "filter"), Is.EqualTo("state_revision > 3"));
        }

        [Test]
        public async Task Signing_out_during_a_catch_up_leaves_the_state_cleared_and_the_call_answered()
        {
            backend.Revision = 3;
            await LoadedAsync();
            backend.Revision = 4;
            backend.Items.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();

            var call = Run(() => Functions.CallAsync<Weapon>("shop/buy"));
            await backend.ListAsked.Task;
            var signOut = Run(() => players.SignOutAsync());
            held.SetResult(true);
            await signOut;

            Assert.That((await call).Title, Is.EqualTo("Sword"));
            Assert.That((State.IsLoaded, changes), Is.EqualTo((false, 1)));
        }

        [Test]
        public async Task A_player_switch_during_a_catch_up_leaves_only_the_new_players_state()
        {
            await SecondPlayerSavedAsync();
            backend.Revision = 3;
            await LoadedAsync();
            backend.Revision = 4;
            backend.Items.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();

            var call = Run(() => Functions.CallAsync<Weapon>("shop/buy"));
            await backend.ListAsked.Task;
            var loaded = Loaded();
            players.SwitchProfile("second");
            backend.ListHeld = null;
            backend.Revision = 1;
            backend.Items[0] = (2, 5, 1);
            held.SetResult(true);

            Assert.That((await call).Title, Is.EqualTo("Sword"));
            Assert.That(await Expect.Done(loaded), Is.True);
            Assert.That((state.Snapshot.Player, state.Snapshot.Revision), Is.EqualTo(("pl_2", 1L)));
            Assert.That((State.Quantity(Currency(1)), State.Quantity(Currency(2))), Is.EqualTo((0L, 5L)));
        }

        [Test]
        public async Task Cancelling_a_call_during_its_catch_up_still_answers_it_and_catches_up()
        {
            backend.Revision = 3;
            await LoadedAsync();
            backend.Revision = 4;
            backend.Items.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();
            var cancel = new CancellationTokenSource();

            var call = Run(() => Functions.CallAsync<Weapon>("shop/buy", null, cancel.Token));
            await backend.ListAsked.Task;
            cancel.Cancel();
            held.SetResult(true);

            Assert.That((await call).Title, Is.EqualTo("Sword"));
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision), Is.EqualTo((3L, 4L)));
        }

        [Test]
        public async Task Two_calls_answered_during_one_catch_up_share_it()
        {
            backend.Revision = 3;
            await LoadedAsync();
            backend.Revision = 4;
            backend.Items.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();

            var first = Run(() => Functions.CallAsync("shop/buy"));
            var second = Run(() => Functions.CallAsync("shop/sell"));
            await backend.ListAsked.Task;
            await Task.Delay(200);
            held.SetResult(true);
            await first;
            await second;

            Assert.That((Listed("items").Length, Listed("counters").Length, changes), Is.EqualTo((1, 1, 1)));
        }

        [Test]
        public async Task A_resumed_calls_answer_is_caught_up_to_before_ResumeAsync_returns()
        {
            backend.Revision = 3;
            await LoadedAsync();
            store.Values["pl_1.calls"] = Json.Serialize(new[]
            {
                new PendingCall
                {
                    Key = "k1", Name = "shop/buy", Route = "shop/buy", Body = "{}",
                    Started = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60,
                },
            });
            backend.Revision = 4;
            backend.Items.Add((1, 3, 4));
            Answer("4");

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed.Single().Error, Is.Null);
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision), Is.EqualTo((3L, 4L)));
        }

        [Test]
        public async Task Returning_to_the_game_catches_up_to_the_revision_the_state_has()
        {
            host = new GameObject("Toaba");
            var lifecycle = host.AddComponent<AppLifecycle>();
            Launch(lifecycle);
            backend.Revision = 3;
            backend.Items.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 9;
            backend.Items[0] = (1, 1, 9);
            var changed = Loaded();

            lifecycle.Changed(false);
            lifecycle.Changed(true);

            Assert.That(await Expect.Done(changed), Is.True);
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision), Is.EqualTo((1L, 9L)));
            Assert.That(Query(Listed("counters").Single(), "filter"), Is.EqualTo("state_revision > 3"));
        }

        [Test]
        public async Task Returning_to_the_game_loads_again_after_a_reload_failed()
        {
            host = new GameObject("Toaba");
            var lifecycle = host.AddComponent<AppLifecycle>();
            Launch(lifecycle);
            await SecondPlayerSavedAsync();
            await LoadedAsync();
            backend.FailingList = "items";
            players.SwitchProfile("second");
            await Expect.Throws<ToabaException>(async () => await State.LoadAsync());
            backend.FailingList = null;
            backend.Items.Add((1, 6, 1));
            var loaded = Loaded();

            lifecycle.Changed(false);
            lifecycle.Changed(true);

            Assert.That(await Expect.Done(loaded), Is.True);
            Assert.That((state.Snapshot.Player, State.Quantity(Currency(1))), Is.EqualTo(("pl_2", 6L)));
        }

        [Test]
        public async Task Signing_out_clears_the_state_and_raises_Changed()
        {
            await LoadedAsync();

            await players.SignOutAsync();

            Assert.That((State.IsLoaded, changes), Is.EqualTo((false, 1)));
            Assert.That(backend.StateRequests(), Is.Empty);
        }

        [Test]
        public async Task Another_player_signing_in_gets_their_state_loaded()
        {
            backend.Items.Add((1, 10, 3));
            await LoadedAsync();
            players.SwitchProfile("second");
            backend.PlayerId = "pl_2";
            backend.Revision = 1;
            backend.Items[0] = (2, 5, 1);
            var loaded = Loaded();

            await players.SignInAnonymouslyAsync();

            Assert.That(await Expect.Done(loaded), Is.True);
            Assert.That((state.Snapshot.Player, state.Snapshot.Revision, changes), Is.EqualTo(("pl_2", 1L, 2)));
            Assert.That((State.Quantity(Currency(1)), State.Quantity(Currency(2))), Is.EqualTo((0L, 5L)));
        }

        [Test]
        public async Task A_refreshed_token_changes_nothing()
        {
            backend.TokenSeconds = 60;
            await LoadedAsync();

            await players.GetAccessTokenAsync();

            Assert.That(backend.Server.Requests.Count(request => request.Path == "/v1/auth/sessions/refresh"), Is.EqualTo(1));
            Assert.That(backend.StateRequests(), Is.Empty);
            Assert.That((State.IsLoaded, changes), Is.EqualTo((true, 0)));
        }

        [Test]
        public async Task A_counter_reads_its_value_until_its_expire_time_then_0_with_one_Changed()
        {
            SyncedAt(Now);
            backend.Revision = 6;
            backend.Counters.Add((33, 1, 9, 6, Time, Later));
            backend.Counters.Add((33, 3, 2, 6, Time, Later));
            backend.Counters.Add((32, 0, 1, 6, Time, null));
            await LoadedAsync();

            Frame(59.5);

            Assert.That((Bought.Value, Bought.ExpireTime, changes), Is.EqualTo((9L, (DateTimeOffset?)DateTimeOffset.Parse(Later), 0)));

            Frame(0.5);

            Assert.That((Bought.Value, Bought.UpdateTime, Bought.ExpireTime, changes),
                Is.EqualTo((0L, (DateTimeOffset?)DateTimeOffset.Parse(Time), (DateTimeOffset?)null, 1)));
            Assert.That(State.Counter(Currency(3).BoughtToday).Value, Is.EqualTo(0));

            Frame(3600);
            SyncedAt(Now.AddYears(10));

            var kept = State.Counter(new PlayerCounter(32, 0));
            Assert.That((kept.Value, kept.ExpireTime, changes), Is.EqualTo((1L, (DateTimeOffset?)null, 1)));
            Assert.That(backend.StateRequests(), Is.Empty);
        }

        [Test]
        public async Task A_counter_whose_expire_time_passed_before_loading_reads_0_with_only_the_loads_Changed()
        {
            SyncedAt(Now.AddMinutes(5));
            backend.Revision = 6;
            backend.Counters.Add((33, 1, 9, 6, Time, Later));
            await SignedInAsync();

            await State.LoadAsync();
            Frame(1);

            Assert.That((Bought.Value, Bought.ExpireTime, changes), Is.EqualTo((0L, (DateTimeOffset?)null, 1)));
        }

        [Test]
        public async Task A_catch_up_that_sets_a_later_expire_time_lapses_the_counter_then()
        {
            SyncedAt(Now);
            backend.Revision = 6;
            backend.Counters.Add((33, 1, 9, 6, Time, Later));
            await LoadedAsync();
            backend.Revision = 7;
            backend.Counters[0] = (33, 1, 4, 7, Time, "2026-12-06T11:00:00Z");
            Answer("7");

            await Functions.CallAsync("shop/buy");
            Frame(60);

            Assert.That((Bought.Value, changes), Is.EqualTo((4L, 1)));

            Frame(3540);

            Assert.That((Bought.Value, changes), Is.EqualTo((0L, 2)));
        }

        [Test]
        public async Task A_catch_up_after_the_clock_synced_back_keeps_a_lapsed_counter_at_0()
        {
            SyncedAt(Now);
            backend.Revision = 6;
            backend.Counters.Add((33, 1, 9, 6, Time, Later));
            await LoadedAsync();
            backend.Revision = 7;
            backend.Items.Add((1, 3, 7));
            Answer("7");
            var held = HoldLists();

            var call = Run(() => Functions.CallAsync("shop/buy"));
            await backend.ListAsked.Task;
            Frame(60);
            SyncedAt(Now.AddSeconds(30));
            held.SetResult(true);
            await call;
            Frame(1);

            Assert.That((Bought.Value, Bought.ExpireTime, State.Quantity(Currency(1)), changes),
                Is.EqualTo((0L, (DateTimeOffset?)null, 3L, 2)));
        }

        [Test]
        public async Task Before_the_clock_syncs_a_counter_reads_its_stored_value_and_lapses_once_it_syncs()
        {
            backend.Revision = 6;
            backend.Counters.Add((33, 1, 9, 6, Time, Later));
            await LoadedAsync();

            Frame(600);

            Assert.That((Bought.Value, changes), Is.EqualTo((9L, 0)));

            SyncedAt(Now.AddMinutes(5));
            Frame(1);

            Assert.That((Bought.Value, changes), Is.EqualTo((0L, 1)));
        }

        sealed class Weapon
        {
            public string Title;
        }
    }
}
