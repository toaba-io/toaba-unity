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
using Generated = GameDefinitions;

namespace Toaba.Tests
{
    public class StateTests
    {
        const string RevisionHeader = "X-Toaba-State-Revision";
        const string ChangedHeader = "X-Toaba-State-Changed";
        const string Time = "2026-12-06T09:58:30.114210Z";
        const string Later = "2026-12-06T10:01:00Z";
        const string Created = "2026-12-01T09:12:45.201337Z";
        static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        GameDataBackend backend;
        MemoryStore store;
        PlayersService players;
        StateService state;
        ClockService clock;
        double seconds;
        Foreground foreground;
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
            foreground = new Foreground();
            Launch();
        }

        [TearDown]
        public void TearDown()
        {
            backend.Dispose();
            foreground.Dispose();
        }

        void Launch(AppLifecycle lifecycle = null)
        {
            var client = backend.Launch(store);
            players = client.Players;
            clock = new StatusService("app_1", new ApiClient("pk_test", backend.Server.Url, realtime: () => seconds)).Clock;
            client.State = state = new StateService(players, clock, lifecycle, warnings.Add);
            state.Changed += () => changes++;
        }

        // Currencies 1 to 3 and shard 4.
        static (long, int, Dictionary<string, object>[])[] Currencies() =>
            new[] { (6L, 0, new[] { Instance(1), Instance(2), Instance(3) }), (7L, 0, new[] { Instance(4) }) };

        // Units 1 and 2.
        static (long, int, Dictionary<string, object>[])[] Units() => new[] { (3L, 0, new[] { Instance(1), Instance(2) }) };

        // Unit 1 and currency 2.
        static (long, int, Dictionary<string, object>[])[] UnitAndCurrency() =>
            new[] { (3L, 0, new[] { Instance(1) }), (8L, 0, new[] { Instance(2) }) };

        // Loads game data of the tables, the currencies by default, and signs in. generated: registers
        // the generated code with player data first.
        async Task SignedInAsync(bool generated = false, params (long, int, Dictionary<string, object>[])[] tables)
        {
            if (generated)
                Generated.GameDataSchema_.Register_();
            backend.Deploy("change_1", tables.Length > 0 ? tables : Currencies());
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

        async Task LoadedAsync(bool generated = false, params (long, int, Dictionary<string, object>[])[] tables)
        {
            await SignedInAsync(generated, tables);
            await State.LoadAsync();
            backend.Server.ClearRequests();
            changes = 0;
        }

        static Currency Currency(long number) => GameData.Get<Currency>(number);

        void Answer(string revision, string changed = null) => backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}",
            new[] { (RevisionHeader, revision), (ChangedHeader, changed) }.Where(header => header.Item2 != null).ToArray());

        int[] ListRequests() => new[] { Listed("collectibles").Length, Listed("counters").Length, Listed("records").Length };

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
        public async Task Loading_reads_every_page_of_each_list_at_the_revision_the_state_has()
        {
            backend.Revision = 7;
            backend.Collectibles.AddRange(new[] { (2L, 0L, 5L), (3L, 4L, 6L), (1L, 500L, 7L) });
            backend.Counters.AddRange(new[] { (33L, 1L, 9L, 6L, Time, Later), (33L, 3L, 2L, 7L, Time, null), (32L, 0L, 1L, 7L, Time, null) });
            backend.Records.AddRange(new[]
            {
                (40L, "a", Values(("x", 1)), 5L, Created, Time), (40L, "b", Values(), 6L, Created, Time), (41L, "", Values(), 7L, Created, Time),
            });
            await SignedInAsync();

            await State.LoadAsync();

            foreach (var pages in new[] { Listed("collectibles"), Listed("counters"), Listed("records") })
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
            Assert.Throws<InvalidOperationException>(() => State.All<Generated.OwnedUnit>());
        }

        [Test]
        public async Task Bought_reads_the_offers_own_counter()
        {
            backend.Revision = 2;
            backend.Counters.AddRange(new[] { (19L, 50L, 4L, 1L, Time, (string)null), (20L, 50L, 1L, 2L, Time, null) });
            await LoadedAsync(false, (10L, 0, new[] { Instance(50, ("k1e2y3g4", "gems")), Instance(51, ("k1e2y3g4", "gift")) }));

            IOffer gems = GameData.Find<GemPack>("gems");

            Assert.That((State.Bought(gems), State.Bought(GameData.Find<GemPack>("gift"))), Is.EqualTo((4L, 0L)));
        }

        [Test]
        public async Task Collectibles_in_a_record_resolve_in_the_game_data_in_use()
        {
            backend.Revision = 1;
            backend.Records.Add((33, "a", Values(
                ("r1e2w3a4", new[] { Values(("collectible", 2), ("quantity", 5)) }),
                ("l1o2w3n4", new[] { new[] { Values(("collectible", 2), ("quantity", 1)) }, new Dictionary<string, object>[0] })), 1, Created, Created));
            await LoadedAsync(true, UnitAndCurrency());

            var everything = State.Find<Generated.Everything>("a");

            Assert.That(everything.Reward, Is.EqualTo(new Collectibles((GameData.Get<Generated.Currency>(2), 5))));
            Assert.That(everything.Rewards.Select(reward => reward.Count), Is.EqualTo(new[] { 1, 0 }));
        }

        [Test]
        public async Task An_answer_cut_short_while_loading_is_an_unexpected_response()
        {
            await SignedInAsync();
            backend.EmptyList = "counters";

            var error = await Expect.Throws<ToabaException>(async () => await State.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.UnexpectedResponse));
        }

        [Test]
        public async Task Loading_while_signed_out_throws_not_signed_in()
        {
            var error = await Expect.Throws<ToabaException>(async () => await State.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NotSignedIn));
        }

        [Test]
        public void Reads_before_loading_throw_state_not_loaded()
        {
            var reads = new TestDelegate[]
            {
                () => State.Quantity(new Currency()),
                () => State.Counter(new PlayerCounter(33, 1)),
                () => State.Owned<Currency>(),
                () => State.Bought(new GemPack()),
                () => State.All<Generated.OwnedUnit>(),
                () => State.Find<Generated.OwnedUnit>("a"),
                () => State.Get<Generated.Preferences>(),
            };

            foreach (var read in reads)
                Assert.That(Assert.Throws<ToabaException>(read).Code, Is.EqualTo(ErrorCodes.StateNotLoaded));
            Assert.That(State.TryFind<Generated.OwnedUnit>("a", out _), Is.False);
        }

        [Test]
        public async Task Records_read_into_their_generated_classes_by_key_and_unknown_templates_are_left_out()
        {
            backend.Revision = 4;
            backend.Records.AddRange(new[]
            {
                (31L, "b", Values(
                    ("u4n1t0id", 1),
                    ("l3v3l0id", 7),
                    ("b0o5t0id", new[] { Values(("b5n4m3q2", 30)) }),
                    ("g3a4r0id", Values(("g1u2n3i4", 2), ("g1r2a3r4", "r4r3r4r3"), ("g1l2v3l4", new[] { 1, 2 })))), 4L, Created, Time),
                (99L, "a0", Values(("u4n1t0id", 1)), 4L, Created, Time),
                (31L, "a", Values(("u4n1t0id", 2)), 3L, Created, Created),
            });
            await SignedInAsync(true, Units());

            await State.LoadAsync();

            var all = State.All<Generated.OwnedUnit>();
            Assert.That(all.Select(unit => unit.Key), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(State.All<Generated.OwnedUnit>(), Is.SameAs(all));
            var (a, b) = (all[0], all[1]);
            Assert.That((a.Unit.Value.Number, a.Level, a.Boosts.Count, a.Gear, a.Key_), Is.EqualTo((2L, 1, 0, (Generated.Gear)null, (string)null)));
            Assert.That((a.CreateTime, a.UpdateTime), Is.EqualTo(((DateTimeOffset?)DateTimeOffset.Parse(Created), (DateTimeOffset?)DateTimeOffset.Parse(Created))));
            Assert.That((b.Unit.Value.Number, b.Level, b.UpdateTime), Is.EqualTo((1L, 7, (DateTimeOffset?)DateTimeOffset.Parse(Time))));
            Assert.That(b.Boosts.Select(boost => boost.Hp), Is.EqualTo(new[] { 30 }));
            Assert.That((b.Gear.Unit.Value.Number, b.Gear.Rarity, b.Gear.Stats.Hp, b.Gear.Write_), Is.EqualTo((2L, Generated.Rarity.Rare, 0, 0)));
            Assert.That(b.Gear.Levels, Is.EqualTo(new[] { 1, 2 }));
            Assert.That(State.Find<Generated.OwnedUnit>("b"), Is.SameAs(b));
            Assert.That((State.TryFind<Generated.OwnedUnit>("a", out var found), found), Is.EqualTo((true, a)));
            Assert.That((State.TryFind<Generated.OwnedUnit>("a0", out found), found), Is.EqualTo((false, (Generated.OwnedUnit)null)));
            Assert.That(Assert.Throws<ToabaException>(() => State.Find<Generated.OwnedUnit>("a0")).Code, Is.EqualTo(ErrorCodes.NotFound));
        }

        [Test]
        public async Task A_catch_up_changes_adds_and_deletes_records_and_raises_Changed()
        {
            backend.Revision = 3;
            backend.Records.AddRange(new[]
            {
                (31L, "a", Values(("u4n1t0id", 1)), 2L, Created, Created),
                (31L, "b", Values(("u4n1t0id", 2)), 3L, Created, Created),
            });
            await LoadedAsync(true, Units());
            var before = State.All<Generated.OwnedUnit>();
            backend.Revision = 5;
            backend.Records[0] = (31, "a", Values(("u4n1t0id", 1), ("l3v3l0id", 3)), 4, Created, Time);
            backend.Records[1] = (31, "b", null, 5, Created, Time);
            backend.Records.Add((31, "c", Values(("u4n1t0id", 2)), 5, Time, Time));
            Answer("5");

            await Functions.CallAsync("shop/buy");

            Assert.That(State.All<Generated.OwnedUnit>().Select(unit => (unit.Key, unit.Level)), Is.EqualTo(new[] { ("a", 3), ("c", 1) }));
            Assert.That(State.Find<Generated.OwnedUnit>("a").UpdateTime, Is.EqualTo(DateTimeOffset.Parse(Time)));
            Assert.That(before.Select(unit => (unit.Key, unit.Level)), Is.EqualTo(new[] { ("a", 1), ("b", 1) }));
            Assert.That((state.Snapshot.Revision, changes), Is.EqualTo((5L, 1)));
            Assert.That(Query(Listed("records").Last(), "filter"), Is.EqualTo("state_revision > 3"));
        }

        [Test]
        public async Task A_singleton_reads_its_defaults_until_the_player_has_it()
        {
            backend.Revision = 1;
            await LoadedAsync(true, Units());
            var absent = State.Get<Generated.Preferences>();
            backend.Revision = 2;
            backend.Records.Add((32, "", Values(("m0u5i0id", false), ("p1t2a3g4", new[] { "fast" })), 2, Created, Time));
            Answer("2");

            await Functions.CallAsync("shop/buy");

            var stored = State.Get<Generated.Preferences>();
            Assert.That((absent.Music, absent.Language, absent.Tags.Count, absent.CreateTime), Is.EqualTo((true, "en", 0, (DateTimeOffset?)null)));
            Assert.That((stored.Music, stored.Language, stored.Gear, stored.CreateTime),
                Is.EqualTo((false, "en", (Generated.Gear)null, (DateTimeOffset?)DateTimeOffset.Parse(Created))));
            Assert.That(stored.Tags, Is.EqualTo(new[] { "fast" }));
        }

        [Test]
        public async Task A_records_wrong_typed_values_warn_once_each_time_it_changes_and_missing_required_ones_dont()
        {
            const string owned = "Player data of template OwnedUnit (31), record \"a\": parameter ";
            const string preferences = "Player data of template Preferences (32): parameter ";
            backend.Revision = 3;
            backend.Records.AddRange(new[]
            {
                (31L, "a", Values(
                    ("l3v3l0id", "high"),
                    ("g3a4r0id", Values(("g1s2t3a4", Values(("b5n4m3q2", "full"))), ("g1w2r3t4", 1), ("g1l2v3l4", new[] { 1 })))), 2L, Created, Created),
                (31L, "b", Values(("u4n1t0id", 1)), 3L, Created, Created),
                (32L, "", Values(("m0u5i0id", "loud")), 3L, Created, Created),
            });
            await LoadedAsync(true, Units());

            Assert.That(warnings, Is.Empty);
            State.All<Generated.OwnedUnit>();
            State.Find<Generated.OwnedUnit>("a");
            State.Get<Generated.Preferences>();
            State.Get<Generated.Preferences>();

            var read = new[]
            {
                owned + "l3v3l0id holds a text where a 32-bit integer was expected.",
                owned + "g3a4r0id.g1s2t3a4.b5n4m3q2 holds a text where a 32-bit integer was expected.",
                preferences + "m0u5i0id holds a text where a boolean was expected.",
            };
            Assert.That(warnings, Is.EqualTo(read));

            backend.Revision = 4;
            backend.Records[0] = (31, "a", Values(("u4n1t0id", 1), ("l3v3l0id", "max")), 4, Created, Time);
            Answer("4");
            await Functions.CallAsync("shop/buy");
            State.All<Generated.OwnedUnit>();
            State.Get<Generated.Preferences>();

            Assert.That(warnings, Is.EqualTo(read.Append(owned + "l3v3l0id holds a text where a 32-bit integer was expected.")));
        }

        [Test]
        public async Task Records_and_their_list_stay_the_same_instances_until_a_record_of_their_template_changes()
        {
            backend.Revision = 3;
            backend.Records.AddRange(new[]
            {
                (31L, "a", Values(("u4n1t0id", 1)), 2L, Created, Created),
                (31L, "b", Values(("u4n1t0id", 2)), 3L, Created, Created),
            });
            await LoadedAsync(true, Units());
            var first = State.All<Generated.OwnedUnit>();
            var preferences = State.Get<Generated.Preferences>();

            backend.Revision = 4;
            backend.Collectibles.Add((1, 3, 4));
            Answer("4");
            await Functions.CallAsync("shop/buy");

            Assert.That(State.All<Generated.OwnedUnit>(), Is.SameAs(first));
            Assert.That(State.Get<Generated.Preferences>(), Is.SameAs(preferences));

            backend.Revision = 5;
            backend.Records.Add((32, "", Values(("m0u5i0id", false)), 5, Created, Created));
            Answer("5");
            await Functions.CallAsync("shop/buy");

            Assert.That(State.All<Generated.OwnedUnit>(), Is.SameAs(first));
            Assert.That(State.Get<Generated.Preferences>(), Is.Not.SameAs(preferences));

            backend.Revision = 6;
            backend.Records[1] = (31, "b", Values(("u4n1t0id", 2), ("l3v3l0id", 4)), 6, Created, Time);
            Answer("6");
            await Functions.CallAsync("shop/buy");

            var second = State.All<Generated.OwnedUnit>();
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That((second[0], second[1].Level), Is.EqualTo((first[0], 4)));
            Assert.That(second[1], Is.Not.SameAs(first[1]));
            Assert.That(State.Find<Generated.OwnedUnit>("a"), Is.SameAs(first[0]));
        }

        [Test]
        public async Task A_function_call_returns_once_caught_up_and_holds_the_revision_its_answer_told()
        {
            backend.Revision = 3;
            backend.Collectibles.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 6;
            backend.Collectibles[0] = (1, 7, 5);
            backend.Collectibles.Add((2, 2, 6));
            backend.Counters.Add((33, 1, 4, 5, Time, null));
            Answer("5");

            await Functions.CallAsync("shop/buy");

            Assert.That((State.Quantity(Currency(1)), State.Quantity(Currency(2))), Is.EqualTo((7L, 2L)));
            Assert.That(State.Counter(Currency(1).BoughtToday).Value, Is.EqualTo(4));
            Assert.That((state.Snapshot.Revision, changes), Is.EqualTo((5L, 1)));
            Assert.That(Listed("collectibles").Concat(Listed("counters")).Select(request => Query(request, "filter")),
                Is.EqualTo(new[] { "state_revision > 3", "state_revision > 3" }));
        }

        [Test]
        public async Task An_answer_one_revision_ahead_reads_again_only_the_lists_it_names()
        {
            backend.Revision = 3;
            backend.Collectibles.Add((2, 10, 3));
            backend.Counters.Add((11, 2, 4, 3, Time, null));
            backend.Records.Add((31, "a", Values(("u4n1t0id", 1)), 3, Created, Created));
            await LoadedAsync(true, UnitAndCurrency());
            var gold = GameData.Get<Generated.Currency>(2);
            var units = State.All<Generated.OwnedUnit>();
            backend.Revision = 4;
            backend.Collectibles[0] = (2, 7, 4);
            Answer("4", "collectibles");

            await Functions.CallAsync("shop/buy");

            Assert.That(ListRequests(), Is.EqualTo(new[] { 1, 0, 0 }));
            Assert.That((State.Quantity(gold), State.Counter(gold.BoughtToday).Value), Is.EqualTo((7L, 4L)));
            Assert.That(State.All<Generated.OwnedUnit>(), Is.SameAs(units));
            Assert.That((state.Snapshot.Revision, changes), Is.EqualTo((4L, 1)));
        }

        [Test]
        public async Task An_answer_reads_again_only_the_lists_it_names_one_revision_ahead_and_all_three_otherwise()
        {
            backend.Revision = 3;
            await LoadedAsync();

            foreach (var (revision, changed, requests) in new[]
            {
                ("5", "collectibles", new[] { 1, 1, 1 }),
                ("6", "collectibles, stock", new[] { 1, 1, 1 }),
                ("7", "collectibles, records", new[] { 1, 0, 1 }),
            })
            {
                backend.Server.ClearRequests();
                backend.Revision = long.Parse(revision);
                Answer(revision, changed);
                await Functions.CallAsync("shop/buy");

                Assert.That(ListRequests(), Is.EqualTo(requests));
                Assert.That(state.Snapshot.Revision, Is.EqualTo(backend.Revision));
            }
        }

        [Test]
        public async Task An_answer_two_revisions_ahead_during_a_narrow_read_reads_its_own_lists_after_it()
        {
            backend.Revision = 3;
            await LoadedAsync(true, UnitAndCurrency());
            var gold = GameData.Get<Generated.Currency>(2);
            backend.Revision = 4;
            backend.Collectibles.Add((2, 7, 4));
            Answer("4", "collectibles");
            var deferred = backend.ListDeferred = new TaskCompletionSource<bool>();

            var first = Run(() => Functions.CallAsync("shop/buy"));
            await backend.ListAsked.Task;
            backend.Revision = 5;
            backend.Records.Add((31, "a", Values(("u4n1t0id", 1)), 5, Created, Created));
            Answer("5", "records");
            var second = Run(() => Functions.CallAsync("shop/sell"));
            await Task.Delay(200);
            backend.ListDeferred = null;
            deferred.SetResult(true);
            await first;
            await second;

            Assert.That(ListRequests(), Is.EqualTo(new[] { 1, 0, 1 }));
            Assert.That((State.Quantity(gold), State.Find<Generated.OwnedUnit>("a").Key), Is.EqualTo((7L, "a")));
            Assert.That(state.Snapshot.Revision, Is.EqualTo(5L));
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
        public async Task One_list_failing_uses_nothing_and_doesnt_fail_the_call_and_the_next_answer_catches_up()
        {
            backend.Revision = 3;
            backend.Collectibles.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 4;
            backend.Collectibles[0] = (1, 8, 4);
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
            Assert.That(Query(Listed("collectibles").Single(), "filter"), Is.EqualTo("state_revision > 3"));
        }

        [Test]
        public async Task Signing_out_during_a_catch_up_leaves_the_state_cleared_and_the_call_answered()
        {
            backend.Revision = 3;
            await LoadedAsync();
            backend.Revision = 4;
            backend.Collectibles.Add((1, 3, 4));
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
            backend.Collectibles.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();

            var call = Run(() => Functions.CallAsync<Weapon>("shop/buy"));
            await backend.ListAsked.Task;
            var loaded = Loaded();
            players.SwitchProfile("second");
            backend.ListHeld = null;
            backend.Revision = 1;
            backend.Collectibles[0] = (2, 5, 1);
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
            backend.Collectibles.Add((1, 3, 4));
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
            backend.Collectibles.Add((1, 3, 4));
            Answer("4");
            var held = HoldLists();

            var first = Run(() => Functions.CallAsync("shop/buy"));
            var second = Run(() => Functions.CallAsync("shop/sell"));
            await backend.ListAsked.Task;
            await Task.Delay(200);
            held.SetResult(true);
            await first;
            await second;

            Assert.That(ListRequests(), Is.EqualTo(new[] { 1, 1, 1 }));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public async Task A_resumed_calls_answer_is_caught_up_to_before_ResumeAsync_returns()
        {
            backend.Revision = 3;
            await LoadedAsync();
            store.SaveCalls("pl_1", PendingCalls.Call("k1", "shop/buy"));
            backend.Revision = 4;
            backend.Collectibles.Add((1, 3, 4));
            Answer("4");

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed.Single().Error, Is.Null);
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision), Is.EqualTo((3L, 4L)));
        }

        [Test]
        public async Task Returning_to_the_game_catches_up_to_the_revision_the_state_has()
        {
            Launch(foreground.Lifecycle);
            backend.Revision = 3;
            backend.Collectibles.Add((1, 10, 3));
            await LoadedAsync();
            backend.Revision = 9;
            backend.Collectibles[0] = (1, 1, 9);
            var changed = Loaded();

            foreground.Resume();

            Assert.That(await Expect.Done(changed), Is.True);
            Assert.That((State.Quantity(Currency(1)), state.Snapshot.Revision), Is.EqualTo((1L, 9L)));
            Assert.That(Query(Listed("counters").Single(), "filter"), Is.EqualTo("state_revision > 3"));
        }

        [Test]
        public async Task Returning_to_the_game_loads_again_after_a_reload_failed()
        {
            Launch(foreground.Lifecycle);
            await SecondPlayerSavedAsync();
            await LoadedAsync();
            backend.FailingList = "collectibles";
            players.SwitchProfile("second");
            await Expect.Throws<ToabaException>(async () => await State.LoadAsync());
            backend.FailingList = null;
            backend.Collectibles.Add((1, 6, 1));
            var loaded = Loaded();

            foreground.Resume();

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
            backend.Collectibles.Add((1, 10, 3));
            await LoadedAsync();
            players.SwitchProfile("second");
            backend.PlayerId = "pl_2";
            backend.Revision = 1;
            backend.Collectibles[0] = (2, 5, 1);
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

            Assert.That(backend.Server.Requests.Count(request => request.Path == PlayersService.RefreshPath), Is.EqualTo(1));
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
            backend.Collectibles.Add((1, 3, 7));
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
