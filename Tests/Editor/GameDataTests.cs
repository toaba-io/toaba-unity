using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using Toaba.Tests.GameDefinitions;
using UnityEngine;
using static Toaba.Tests.GameDataBackend;

namespace Toaba.Tests
{
    public class GameDataTests
    {
        GameDataBackend backend;
        List<TimeSpan> waits;
        List<string> warnings;
        MemoryStore store;
        PlayersService players;
        GameDataService gameData;
        Foreground foreground;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            waits = new List<TimeSpan>();
            warnings = new List<string>();
            store = new MemoryStore();
            foreground = new Foreground();
            GameDataSchema_.Register_(definitionsSha256: backend.Definitions);
            Launch();
        }

        [TearDown]
        public void TearDown()
        {
            ToabaClient.Shared = null;
            backend.Dispose();
            foreground.Dispose();
        }

        // A new client over the same folder and saved session, as after the game restarts, read through Toaba.GameData.
        void Launch(string gameVersion = "1.4.0", AppLifecycle lifecycle = null)
        {
            var api = backend.Api(waits);
            var client = new ToabaClient("app_1", api, store);
            players = client.Players;
            gameData = new GameDataService("app_1", api, players, backend.Folder, gameVersion, warnings.Add, _ => null, lifecycle);
            client.GameData = gameData;
            ToabaClient.Shared = client;
        }

        // Waits for the next download made in the background.
        Task<bool> NextUpdate()
        {
            var downloaded = new TaskCompletionSource<bool>();
            gameData.UpdateDownloaded += () => downloaded.TrySetResult(true);
            return downloaded.Task;
        }

        // Points staging at bookmark next-release, which serves hero Aria II.
        void StagingDeployed()
        {
            backend.Target = ("staging", "next-release");
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            backend.Target = ("main", "production");
        }

        // Completes once the next channel request has reached Toaba, before it's answered.
        Task ChannelAsked()
        {
            var asked = new TaskCompletionSource<bool>();
            backend.AfterBookmark = () => asked.TrySetResult(true);
            return asked.Task;
        }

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

        static Dictionary<string, object> Hero(long id, string key, params (string Id, object Value)[] values) =>
            Instance(id, values.Prepend(("z9x8c7v6", Stats(1))).Prepend(("k3x9ab2f", key)).ToArray());

        static Dictionary<string, object> Stats(int hp) => new Dictionary<string, object> { ["b5n4m3q2"] = hp };

        static IEnumerable<string> Keys() => GameData.All<Hero>().Select(hero => hero.Key);

        [Test]
        public async Task The_first_launch_waits_for_the_whole_deploy_and_later_launches_start_from_the_device()
        {
            backend.Deploy("change_1",
                Part(2, 1, Hero(1001, "Cid")),
                Part(2, 0, Hero(2, "Bo"), Hero(1, "Aria")),
                Part(4, 0, Instance(1, ("n1n2n3n4", 60))),
                Part(5, 0, Instance(7, ("k3x9ab2f", "Sword")))); // read by no registered type

            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(((string)null, (string)null)));
            var first = gameData.LoadAsync();
            var second = gameData.LoadAsync();
            await first;
            await second;

            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("main", "production")));
            Assert.That(GameData.All<Hero>().Select(hero => hero.Number), Is.EqualTo(new[] { 1L, 2L, 1001L }));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Bo", "Cid" }));
            Assert.That(GameData.Get<Settings>().MaxLevel, Is.EqualTo(60));
            Assert.That(GameData.ChangeId, Is.EqualTo("change_1"));
            Assert.That(GameData.DefinitionsSha256, Is.EqualTo(backend.Definitions));
            Assert.That(backend.ChannelRequests(), Has.Length.EqualTo(1));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(5));

            // Nothing new: only the channel is asked for.
            Launch();
            await gameData.LoadAsync();
            await gameData.CheckAsync();

            Assert.That(backend.ChannelRequests(), Has.Length.EqualTo(2));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(5));
            Assert.That(gameData.HasUpdate, Is.False);

            backend.Server.Dispose();
            Launch();
            await gameData.LoadAsync();

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Bo", "Cid" }));
            Assert.That(GameData.Get<Settings>().MaxLevel, Is.EqualTo(60));
            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("main", "production")));
        }

        sealed class Weapon
        {
            public string Title;
        }

        static string CallsKey(string player) => player + ".calls";

        PendingCall[] SavedCalls(string player = "pl_1") =>
            store.Values.TryGetValue(CallsKey(player), out var json) ? Json.Deserialize<PendingCall[]>(json) : Array.Empty<PendingCall>();

        void Save(string player, params PendingCall[] calls) => store.Values[CallsKey(player)] = Json.Serialize(calls);

        static PendingCall Call(string key, string name, long age = 60, string route = null, string values = null) => new PendingCall
        {
            Key = key, Name = name, Route = route ?? name, Values = values, Body = "{\"count\":2}",
            Started = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - age,
        };

        TestServer.Request[] FunctionCalls() =>
            backend.Server.Requests.Where(request => request.Path.StartsWith("/v1/functions/")).ToArray();

        string[] SentKeys() => FunctionCalls().Select(request => request.Headers["Idempotency-Key"]).ToArray();

        async Task Sent(int count)
        {
            while (FunctionCalls().Length < count)
                await Task.Yield();
        }

        FunctionsService Service(Func<TimeSpan, CancellationToken, Awaitable> wait, Func<double> realtime = null) =>
            new FunctionsService(new ApiClient("pk_test", backend.Server.Url, wait, realtime), players, () => gameData, () => null);

        static Awaitable Never(TimeSpan wait, CancellationToken cancellation) => new AwaitableCompletionSource().Awaitable;

        [Test]
        public async Task A_function_call_sends_the_same_request_and_key_until_it_gets_an_answer()
        {
            var loaded = backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
            var answers = new Queue<TestServer.Response>(new[]
            {
                TestServer.Response.Drop(),
                TestServer.Response.Text(502, "Bad Gateway"),
                TestServer.Response.Text(503, "{\"error\":\"function_unavailable\"}"),
                TestServer.Response.Text(504, "{\"error\":\"function_timed_out\"}"),
                TestServer.Response.Text(409, "{\"error\":\"idempotency_key_in_use\"}"),
                TestServer.Response.Text(409, "{\"error\":\"function_conflict\"}"),
                TestServer.Response.Text(429, "{\"error\":\"rate_limited\"}"),
                TestServer.Response.Text(200, "{\"title\":\"Sword\"}"),
            });
            backend.Functions = _ => answers.Dequeue();

            var weapon = await Functions.CallAsync<Weapon>("weapons/sword", new { Count = 2 });
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Axe\"}");
            await Functions.CallAsync<Weapon>("weapons/sword", new { Count = 2 });

            var calls = FunctionCalls();
            var key = calls[0].Headers["Idempotency-Key"];
            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(Guid.TryParse(key, out _), Is.True);
            Assert.That(calls.Take(8).Select(call => (call.Method, call.Body, call.Headers["X-Toaba-Game-Data"], call.Headers["Idempotency-Key"])),
                Is.All.EqualTo(("POST", "{\"count\":2}", loaded, key)));
            Assert.That(calls.Skip(8).Single().Headers["Idempotency-Key"], Is.Not.EqualTo(key));
            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1, 2, 4, 8, 8, 8, 8 }));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_function_call_throws_a_final_answer_at_once()
        {
            await players.SignInAnonymouslyAsync();
            var finals = new[]
            {
                (409, "insufficient_quantity"), (409, "game_data_changed"), (422, "idempotency_key_reused"),
                (400, "validation_failed"), (404, "function_not_found"), (500, "function_failed"),
                (403, "invocation_limit_reached"),
            };

            foreach (var (status, code) in finals)
            {
                backend.Server.ClearRequests();
                backend.Functions = _ => TestServer.Response.Text(status, $"{{\"error\":\"{code}\"}}");

                var error = await Expect.Throws<ToabaException>(async () => await Functions.CallAsync("shop/buy"));

                Assert.That((error.Status, error.Code), Is.EqualTo((status, code)));
                Assert.That(FunctionCalls(), Has.Length.EqualTo(1));
            }
            Assert.That(waits, Is.Empty);
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_unanswered_for_two_minutes_throws_the_last_error_and_calling_it_again_continues_it()
        {
            await players.SignInAnonymouslyAsync();
            var now = 0.0;
            var instant = Instant.Wait(waits);
            var functions = Service((wait, cancellation) =>
            {
                now += wait.TotalSeconds;
                return instant(wait, cancellation);
            }, () => now);
            var sends = 0;
            backend.Functions = _ => TestServer.Response.Text(
                503, $"{{\"error\":\"function_unavailable\",\"message\":\"send {++sends}\"}}");

            var error = await Expect.Throws<ToabaException>(async () => await functions.CallAsync("shop/buy", new { Count = 2 }));
            var key = SentKeys()[0];
            Assert.That(SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { key }));
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            await functions.CallAsync("shop/buy", new { Count = 3 });
            Assert.That(SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { key }));
            var weapon = await functions.CallAsync<Weapon>("shop/buy", new { Count = 2 });

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NetworkError));
            Assert.That(error.Message, Does.Contain("function_unavailable: send 18"));
            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1, 2, 4 }.Concat(Enumerable.Repeat(8, 14))));
            var keys = SentKeys();
            Assert.That(keys.Take(18).Append(keys[19]), Is.All.EqualTo(key));
            Assert.That(keys[18], Is.Not.EqualTo(key));
            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task The_same_call_made_while_the_first_is_waiting_is_another_call_and_ResumeAsync_skips_both()
        {
            await players.SignInAnonymouslyAsync();
            var functions = Service(Never);
            var sends = 0;
            backend.Functions = _ => ++sends == 1 ? TestServer.Response.Drop() : TestServer.Response.Text(200, "{}");

            _ = functions.CallAsync("shop/buy", new { Count = 2 });
            await Sent(1);
            await functions.CallAsync("shop/buy", new { Count = 2 });
            var resumed = await functions.ResumeAsync();

            Assert.That(SentKeys().Distinct().Count(), Is.EqualTo(2));
            Assert.That(resumed, Is.Empty);
            Assert.That(FunctionCalls(), Has.Length.EqualTo(2));
            Assert.That(SavedCalls(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task A_cancelled_call_stays_kept_and_calling_it_again_continues_it()
        {
            await players.SignInAnonymouslyAsync();
            var cancel = new CancellationTokenSource();
            var functions = Service((wait, _) =>
            {
                waits.Add(wait);
                cancel.Cancel();
                var cancelled = new AwaitableCompletionSource();
                cancelled.SetCanceled();
                return cancelled.Awaitable;
            });
            backend.Functions = _ => TestServer.Response.Drop();

            await Expect.Throws<OperationCanceledException>(async () => await functions.CallAsync("shop/buy", null, cancel.Token));

            Assert.That(waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 1 }));
            Assert.That(FunctionCalls(), Has.Length.EqualTo(1));
            Assert.That(SavedCalls(), Has.Length.EqualTo(1));
            backend.Functions = _ => TestServer.Response.Text(200, "{}");
            await functions.CallAsync("shop/buy");
            Assert.That(SentKeys().Distinct().Count(), Is.EqualTo(1));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_is_never_sent_as_another_player()
        {
            await players.SignInAnonymouslyAsync();
            var instant = Instant.Wait(waits);
            var functions = Service((wait, cancellation) =>
            {
                players.SwitchProfile("second");
                return instant(wait, cancellation);
            });
            backend.Functions = _ => TestServer.Response.Text(503, "{\"error\":\"function_unavailable\"}");

            var error = await Expect.Throws<ToabaException>(async () => await functions.CallAsync("shop/buy"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NetworkError));
            Assert.That(FunctionCalls(), Has.Length.EqualTo(1));
            Assert.That(SavedCalls(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task A_call_the_game_closed_during_is_finished_at_the_next_launch_with_the_same_key_and_body()
        {
            await players.SignInAnonymouslyAsync();
            var sends = 0;
            backend.Functions = _ => ++sends == 1
                ? TestServer.Response.Drop()
                : TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            _ = Service(Never).CallAsync<Weapon>(
                "weapons/{weaponId}", new Dictionary<string, object> { ["weaponId"] = "sword" }, new { ItemCount = 2 }, default);
            await Sent(1);

            Launch();
            var resumed = await Functions.ResumeAsync();

            Assert.That(FunctionCalls(), Has.Length.EqualTo(2));
            Assert.That(FunctionCalls().Select(call => (call.Body, call.Headers["Idempotency-Key"])).Distinct().Single().Body,
                Is.EqualTo("{\"item_count\":2}"));
            var call = resumed.Single();
            Assert.That(call.Name, Is.EqualTo("weapons/sword"));
            Assert.That((call.Is("weapons/{weaponId}"), call.Is("weapons/sword")), Is.EqualTo((true, false)));
            Assert.That(new[] { "weaponId", "weapon_id", "WeaponId" }.Select(call.Argument<string>), Is.All.EqualTo("sword"));
            Assert.That(new[] { "itemCount", "item_count", "ItemCount" }.Select(call.Argument<int>), Is.All.EqualTo(2));
            Assert.That(call.Error, Is.Null);
            Assert.That(call.Result<Weapon>().Title, Is.EqualTo("Sword"));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task The_same_call_after_a_restart_continues_the_saved_one()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "shop/buy"));
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");

            var weapon = await Functions.CallAsync<Weapon>("shop/buy", new { Count = 2 });
            var resumed = await Functions.ResumeAsync();

            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(SentKeys(), Is.EqualTo(new[] { "k1" }));
            Assert.That(resumed, Is.Empty);
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task Resumed_calls_come_back_in_order_and_one_that_failed_throws_its_error()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "weapons/sword", age: 120), Call("k2", "shop/buy"));
            backend.Functions = request => request.Headers["Idempotency-Key"] == "k1"
                ? TestServer.Response.Text(200, "{\"title\":\"Sword\"}")
                : TestServer.Response.Text(409, "{\"error\":\"insufficient_quantity\"}");

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed.Select(call => call.Name), Is.EqualTo(new[] { "weapons/sword", "shop/buy" }));
            Assert.That(resumed[0].Result<Weapon>().Title, Is.EqualTo("Sword"));
            Assert.That((resumed[0].Is("weapons/sword"), resumed[0].Is("weapons/{id}")), Is.EqualTo((true, false)));
            Assert.That((resumed[1].Argument<int>("count"), resumed[1].Argument<string>("banner")), Is.EqualTo((2, (string)null)));
            Assert.That(resumed[1].Error.Code, Is.EqualTo(ErrorCodes.InsufficientQuantity));
            Assert.That(Assert.Throws<ToabaException>(() => resumed[1].Result<Weapon>()), Is.SameAs(resumed[1].Error));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_by_route_fills_and_escapes_its_values()
        {
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(200, "{}");

            await Functions.CallAsync(
                "players/{playerId}/offers/{slot}", new Dictionary<string, object> { ["playerId"] = "a/b c", ["slot"] = 3 }, null, default);

            Assert.That(FunctionCalls().Single().Target, Is.EqualTo("/v1/functions/players/a%2Fb%20c/offers/3"));
        }

        [Test]
        public async Task A_call_by_route_with_a_missing_or_empty_value_is_neither_kept_nor_sent()
        {
            await players.SignInAnonymouslyAsync();

            foreach (var value in new object[] { null, "" })
                await Expect.Throws<ArgumentException>(async () =>
                    await Functions.CallAsync("shop/{id}", new Dictionary<string, object> { ["id"] = value }, null, default));

            Assert.That(FunctionCalls(), Is.Empty);
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task ResumeAsync_asks_each_call_once_and_stops_when_there_is_no_connection()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "a"), Call("k2", "b"), Call("k3", "c"));
            backend.Functions = request => request.Headers["Idempotency-Key"] == "k1"
                ? TestServer.Response.Text(503, "{\"error\":\"function_unavailable\"}")
                : TestServer.Response.Drop();

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(SentKeys(), Is.EqualTo(new[] { "k1", "k2" }));
            Assert.That(waits, Is.Empty);
            Assert.That(SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { "k1", "k2", "k3" }));
        }

        [Test]
        public async Task Two_resumes_never_return_the_same_call()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "a"), Call("k2", "b"));
            using var gate = new ManualResetEventSlim();
            backend.Functions = request =>
            {
                if (request.Headers["Idempotency-Key"] == "k1")
                    gate.Wait(TimeSpan.FromSeconds(10));
                return TestServer.Response.Text(200, "{}");
            };

            var first = Functions.ResumeAsync();
            await Sent(1);
            var second = Functions.ResumeAsync();
            gate.Set();
            var names = (await first).Concat(await second).Select(call => call.Name);

            Assert.That(names, Is.EquivalentTo(new[] { "a", "b" }));
            Assert.That(SentKeys(), Is.EquivalentTo(new[] { "k1", "k2" }));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_made_again_while_ResumeAsync_works_on_another_is_continued_and_not_resumed()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "a"), Call("k2", "shop/buy"));
            using var gate = new ManualResetEventSlim();
            backend.Functions = request =>
            {
                if (request.Headers["Idempotency-Key"] == "k1")
                    gate.Wait(TimeSpan.FromSeconds(10));
                return TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            };

            var resuming = Functions.ResumeAsync();
            await Sent(1);
            var again = Functions.CallAsync<Weapon>("shop/buy", new { Count = 2 });
            gate.Set();
            var resumed = await resuming;
            var weapon = await again;

            Assert.That(resumed.Select(call => call.Name), Is.EqualTo(new[] { "a" }));
            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(SentKeys(), Is.EqualTo(new[] { "k1", "k2" }));
            Assert.That(SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_cancelled_ResumeAsync_returns_the_answers_it_got()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "a"), Call("k2", "b"));
            using var gate = new ManualResetEventSlim();
            var cancel = new CancellationTokenSource();
            backend.Functions = request =>
            {
                if (request.Headers["Idempotency-Key"] == "k2")
                    gate.Wait(TimeSpan.FromSeconds(10));
                return TestServer.Response.Text(200, "{}");
            };

            var resuming = Functions.ResumeAsync(cancel.Token);
            await Sent(2);
            cancel.Cancel();
            var resumed = await resuming;
            gate.Set();

            Assert.That(resumed.Select(call => call.Name), Is.EqualTo(new[] { "a" }));
            Assert.That(SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { "k2" }));
        }

        [Test]
        public async Task A_call_older_than_23_hours_or_from_the_future_is_dropped_unsent()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_1", Call("k1", "shop/buy", age: 23 * 60 * 60), Call("k2", "shop/buy", age: -3600));

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(FunctionCalls(), Is.Empty);
        }

        [Test]
        public async Task Another_players_calls_are_neither_resumed_nor_sent()
        {
            await players.SignInAnonymouslyAsync();
            Save("pl_2", Call("k1", "shop/buy"));

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(FunctionCalls(), Is.Empty);
            Assert.That(SavedCalls("pl_2"), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task A_function_that_read_other_game_data_starts_its_download_and_UpdateAsync_moves_to_it()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
            var newer = backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            backend.Functions = _ => TestServer.Response.Text(
                409, "{\"error\":\"game_data_changed\"}", ("X-Toaba-Game-Data", newer));
            var update = NextUpdate();

            var error = await Expect.Throws<ToabaException>(async () => await Functions.CallAsync("shop/buy"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.GameDataChanged));
            Assert.That(await Expect.Done(update), Is.True);
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
        }

        [Test]
        public async Task A_function_call_leaves_out_the_null_entries_of_a_dictionary()
        {
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(200, "{}");

            await Functions.CallAsync("buy", new Dictionary<string, object> { ["item_name"] = "sword", ["quantity"] = null });

            Assert.That(backend.Server.Requests.Last().Body, Is.EqualTo("{\"item_name\":\"sword\"}"));
        }

        [Test]
        public async Task A_function_called_with_another_channels_game_data_warns_once_in_development()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            await gameData.LoadAsync();
            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(200, "{}");
            var functions = new FunctionsService(backend.Api(waits), players, () => gameData, () => null, warnings.Add);

            await functions.CallAsync("hello");
            await functions.CallAsync("hello");

            Assert.That(warnings, Is.EqualTo(new[] { "Game data is from channel main, but this player is in staging. Apply the update." }));
        }

        [Test]
        public async Task A_signed_in_player_loads_the_channel_their_token_names()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();

            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("staging", "next-release")));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
            Assert.That((backend.ChannelRequests("staging").Length, backend.ChannelRequests().Length), Is.EqualTo((1, 0)));
        }

        [Test]
        public async Task A_player_moved_to_another_channel_after_loading_gets_its_data_as_an_update_and_the_device_keeps_it()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            var update = NextUpdate();

            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();

            Assert.That(await Expect.Done(update), Is.True);
            Assert.That((GameData.Channel, gameData.HasUpdate), Is.EqualTo(("main", true)));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
            Assert.That(await GameData.ApplyAsync(), Is.True);
            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("staging", "next-release")));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));

            Launch();
            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("staging", "next-release")));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
        }

        // Launches again and waits for the session's renewal, which a game gets within the start-up wait.
        async Task RelaunchedAsync()
        {
            Launch();
            Assert.That(await Expect.Done(Expect.NextChange(players)), Is.True);
        }

        [Test]
        public async Task A_player_moved_to_another_channel_since_the_last_launch_gets_its_data_from_the_first_load()
        {
            await players.SignInAnonymouslyAsync();
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            backend.PlayerChannel = "staging";
            await RelaunchedAsync();
            var downloads = 0;
            gameData.UpdateDownloaded += () => downloads++;

            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.Bookmark, gameData.HasUpdate, downloads),
                Is.EqualTo(("staging", "next-release", false, 0)));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
        }

        [Test]
        public async Task A_moved_player_whose_channel_cant_be_downloaded_keeps_the_deploy_waiting_on_the_device()
        {
            await players.SignInAnonymouslyAsync();
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria v2")));
            Assert.That(await gameData.CheckAsync(), Is.True);
            backend.PlayerChannel = "staging";
            await RelaunchedAsync();

            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.ChangeId, gameData.HasUpdate), Is.EqualTo(("main", "change_2", false)));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria v2" }));
        }

        [Test]
        public async Task A_signed_out_launch_with_another_channels_data_on_the_device_loads_mains()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
            Launch();
            await players.SignOutAsync();

            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.Bookmark, gameData.HasUpdate), Is.EqualTo(("main", "production", false)));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task A_renewed_token_in_the_same_channel_offers_no_update_and_signing_out_offers_mains_data()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            backend.PlayerChannel = "staging";
            backend.TokenSeconds = 60;
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();

            await players.GetAccessTokenAsync();
            await gameData.CheckAsync();

            Assert.That(backend.Server.Requests.Count(request => request.Path == "/v1/auth/sessions/refresh"), Is.EqualTo(3));
            Assert.That(backend.ChannelRequests("staging"), Has.Length.EqualTo(2));
            Assert.That((GameData.Channel, gameData.HasUpdate), Is.EqualTo(("staging", false)));

            var update = NextUpdate();
            await players.SignOutAsync();

            Assert.That(await Expect.Done(update), Is.True);
            Assert.That(await GameData.ApplyAsync(), Is.True);
            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("main", "production")));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task A_check_renews_an_expiring_token_first_and_goes_on_when_it_cant()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            StagingDeployed();
            backend.TokenSeconds = 60;
            await players.SignInAnonymouslyAsync();
            backend.PlayerChannel = "staging";
            backend.RefreshFails = true;

            Assert.That(await gameData.CheckAsync(), Is.False);
            Assert.That(backend.ChannelRequests(), Has.Length.EqualTo(1));

            backend.RefreshFails = false;
            Assert.That(await gameData.CheckAsync(), Is.True);
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That(GameData.Channel, Is.EqualTo("staging"));
        }

        [Test]
        public async Task A_channel_serving_the_deploy_in_use_takes_it_over_without_an_update()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Target = ("staging", "next-release");
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            var downloads = 0;
            gameData.UpdateDownloaded += () => downloads++;

            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            await gameData.CheckAsync();

            Assert.That((GameData.Channel, GameData.Bookmark, gameData.HasUpdate, downloads), Is.EqualTo(("staging", "next-release", false, 0)));
            Assert.That(backend.ObjectRequests(), Is.Empty);

            Launch();
            await gameData.LoadAsync();

            Assert.That((GameData.Channel, GameData.Bookmark), Is.EqualTo(("staging", "next-release")));
        }

        [Test]
        public async Task A_sign_in_during_a_check_checks_the_new_channel_and_keeps_only_its_deploy()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            StagingDeployed();
            var asked = ChannelAsked();
            var check = gameData.CheckAsync();
            await asked;

            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();

            Assert.That(await check, Is.True);
            Assert.That(backend.ChannelRequests("staging"), Has.Length.EqualTo(1));
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That((GameData.Channel, Keys().Single()), Is.EqualTo(("staging", "Aria II")));
        }

        [Test]
        public async Task A_download_for_a_channel_the_player_left_isnt_kept()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            var asked = ChannelAsked();
            var check = gameData.CheckAsync();
            await asked;

            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            var none = await Expect.Throws<ToabaException>(async () => await check);

            Assert.That((none.Code, none.Message), Is.EqualTo((ErrorCodes.NotFound, "Channel staging serves no game data yet.")));
            Assert.That(gameData.HasUpdate, Is.False);
            Assert.That(await gameData.ApplyAsync(), Is.False);
        }

        [Test]
        public async Task A_sign_in_during_the_first_download_loads_main_and_offers_the_players_channel_once_it_has_data()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            var asked = ChannelAsked();
            var load = gameData.LoadAsync();
            await asked;

            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            await load;

            Assert.That((GameData.Channel, Keys().Single()), Is.EqualTo(("main", "Aria")));
            var none = await Expect.Throws<ToabaException>(async () => await gameData.CheckAsync());
            Assert.That(none.Message, Is.EqualTo("Channel staging serves no game data yet."));
            Assert.That(gameData.HasUpdate, Is.False);

            StagingDeployed();
            Assert.That(await gameData.CheckAsync(), Is.True);
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That((GameData.Channel, Keys().Single()), Is.EqualTo(("staging", "Aria II")));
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

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Cid" }));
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
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
            await gameData.CheckAsync();

            Assert.That(backend.ObjectRequests().Select(request => request.Path), Is.EqualTo(new[] { "/objects/" + damaged }));
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
        }

        [Test]
        public async Task A_first_launch_with_no_deploy_or_no_connection_has_no_data_to_read()
        {
            var none = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());
            backend.Server.Dispose();
            var offline = await Expect.Throws<ToabaException>(async () => await gameData.LoadAsync());

            Assert.That((none.Code, none.Status, none.Message), Is.EqualTo((ErrorCodes.NotFound, 404, "The app serves no game data yet.")));
            Assert.That(offline.Code, Is.EqualTo(ErrorCodes.NetworkError));
            Assert.That(gameData.IsLoaded, Is.False);
            var reads = new TestDelegate[]
            {
                () => GameData.All<Hero>(),
                () => GameData.Get<Hero>(1),
                () => GameData.Get<Settings>(),
                () => GameData.Find<Hero>("aria"),
                () => _ = GameData.ChangeId,
            };
            var codes = reads.Select(read => Assert.Throws<ToabaException>(read).Code).ToArray();
            Assert.That(codes, Is.All.EqualTo(ErrorCodes.GameDataNotLoaded));
            Assert.That((GameData.TryGet<Hero>(1, out var hero), hero), Is.EqualTo((false, (Hero)null)));
            Assert.That(GameData.TryFind<Hero>("aria", out _), Is.False);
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
            var cid = GameData.Get<Hero>(1001);
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Cid" }));

            Assert.That(await gameData.ApplyAsync(), Is.True);

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Cid II" }));
            Assert.That(GameData.ChangeId, Is.EqualTo("change_2"));
            Assert.That(cid.Key, Is.EqualTo("Cid"));
            Assert.That(gameData.HasUpdate, Is.False);
            Assert.That(await gameData.ApplyAsync(), Is.False);

            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            await gameData.CheckAsync();
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria", "Cid II" }));
            backend.Server.Dispose();
            Launch();
            await gameData.LoadAsync();

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria III" }));
            Assert.That(GameData.ChangeId, Is.EqualTo("change_3"));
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

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria III" }));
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

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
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
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task A_file_that_fails_to_download_is_tried_again()
        {
            backend.Deploy("change_1", Part(2, 0, Hero(1, "Aria")));
            backend.FailingObjects = 2;

            await gameData.LoadAsync();

            Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }));
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
        }

        [Test]
        public async Task Returning_to_the_game_checks_for_a_new_deploy()
        {
            Launch(lifecycle: foreground.Lifecycle);
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));
            var update = NextUpdate();

            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            foreground.Resume();

            Assert.That(await Expect.Done(update), Is.True);
            Assert.That(backend.ChannelRequests(), Has.Length.EqualTo(1));
            Assert.That(await gameData.ApplyAsync(), Is.True);
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria II" }));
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
            Assert.That(GameData.ChangeId, Is.EqualTo("change_2"));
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
            await GameDataReader.ReadPartAsync(new StringReader(part), 12, 0, new GameDataDeploy(null, warnings.Add), rows);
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

        sealed class Unregistered : GameDataDocument
        {
        }

        [Test]
        public async Task Generated_types_read_each_instance_by_number_key_and_reference()
        {
            await LoadedAsync(
                Part(2, 0,
                    Hero(1, "knight", ("t7y6u5i4", "Sir"), ("q2w3e4r5", 12), ("p0q7m1zt", "r4r3r4r3"), ("w8e2r5ty", 2),
                        ("g7h8j9k0", Stats(5)), ("m5n6b7v8", 45), ("a1s2d3f4", new[] { 2, 3 })),
                    Hero(2, "mage"),
                    Hero(3, "rogue", ("e3r4t5y6", "r4r3r4r3"), ("w8e2r5ty", 99))),
                Part(4, 0, Instance(1, ("s5s6s7s8", 2))));

            var knight = GameData.Find<Hero>("knight");
            var mage = GameData.Get<Hero>(2);
            var rogue = GameData.Get<Hero>(3);

            Assert.That(GameData.All<Hero>(), Is.EqualTo(new[] { knight, mage, rogue }));
            Assert.That((knight.Number, knight.Title, knight.Attack, knight.Rarity, knight.Tier), Is.EqualTo((1L, "Sir", 12, Rarity.Rare, Rarity.Common)));
            Assert.That((knight.Stats.Hp, knight.Bonus.Hp, knight.Cooldown), Is.EqualTo((1, 5, TimeSpan.FromSeconds(45))));
            Assert.That(knight.Rival.Value, Is.SameAs(mage));
            Assert.That(knight.Friends.Select(friend => friend.Value), Is.EqualTo(new[] { mage, rogue }));
            // Absent optional values read their defaults, or null, without a warning.
            Assert.That((mage.Title, mage.Attack, mage.Rarity, mage.Tier, mage.Bonus, mage.Cooldown), Is.EqualTo(((string)null, 10, (Rarity)0, Rarity.Common, (Stats)null, TimeSpan.FromSeconds(30))));
            Assert.That(mage.Friends, Is.Empty);
            Assert.That(rogue.Tier, Is.EqualTo(Rarity.Rare));
            Assert.That(GameData.Get<Settings>().MaxLevel, Is.EqualTo(50));
            Assert.That(GameData.Get<Settings>().Starter.Value, Is.SameAs(mage));
            Assert.That(warnings, Is.Empty);

            Assert.That(GameData.TryGet<Hero>(3, out var found) && found == rogue, Is.True);
            Assert.That(GameData.TryFind<Hero>("rogue", out found) && found == rogue, Is.True);
            Assert.That(GameData.TryGet<Hero>(9, out _), Is.False);
            Assert.That(GameData.TryFind<Hero>("dragon", out _), Is.False);
            var missing = new TestDelegate[]
            {
                () => GameData.Get<Hero>(9),
                () => GameData.Find<Hero>("dragon"),
                () => _ = mage.Rival.Value,
                () => _ = rogue.Rival.Value,
                () => _ = default(Ref<Hero>).Value,
            };
            var codes = missing.Select(read => Assert.Throws<ToabaException>(read).Code).ToArray();
            Assert.That(codes, Is.All.EqualTo(ErrorCodes.NotFound));
            Assert.That(Assert.Throws<InvalidOperationException>(() => GameData.All<Unregistered>()).Message, Does.Contain("Unregistered isn't a registered game data type"));
        }

        [Test]
        public async Task A_reference_resolves_in_its_own_deploy_after_ApplyAsync_moves_to_a_newer_one()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "knight", ("w8e2r5ty", 2)), Hero(2, "mage", ("t7y6u5i4", "Mage"))));
            var rival = GameData.Get<Hero>(1).Rival;

            backend.Deploy("change_2", Part(2, 0, Hero(1, "knight", ("w8e2r5ty", 2)), Hero(2, "mage", ("t7y6u5i4", "Archmage"))));
            await gameData.CheckAsync();
            Assert.That(await GameData.ApplyAsync(), Is.True);

            Assert.That(rival.Value.Title, Is.EqualTo("Mage"));
            Assert.That(GameData.Get<Hero>(1).Rival.Value.Title, Is.EqualTo("Archmage"));
            Assert.That(await Task.Run(() => GameData.Find<Hero>("mage").Title), Is.EqualTo("Archmage"));
        }

        [Test]
        public async Task An_ownable_reference_resolves_to_the_instance_of_whichever_ownable_template_has_its_number()
        {
            await LoadedAsync(
                Part(2, 0, Hero(1, "knight")),
                Part(4, 0, Instance(1, ("r1r2r3r4", 21), ("l1l2l3l4", new[] { 22, 21, 1, 99 }))),
                Part(6, 0, Instance(21)),
                Part(7, 0, Instance(22)));

            var settings = GameData.Get<Settings>();
            var gold = GameData.Get<Currency>(21);

            Assert.That(settings.Reward.Value, Is.SameAs(gold));
            Assert.That(settings.Loot.Take(2).Select(loot => loot.Value), Is.EqualTo(new IOwnable[] { GameData.Get<Shard>(22), gold }));
            // A hero isn't ownable, and no instance is numbered 99.
            var missing = settings.Loot.Skip(2).Select(loot => Assert.Throws<ToabaException>(() => _ = loot.Value).Code).ToArray();
            Assert.That(missing, Is.EqualTo(new[] { ErrorCodes.NotFound, ErrorCodes.NotFound }));
            Assert.That(Assert.Throws<ToabaException>(() => _ = default(Ref<IOwnable>).Value).Code, Is.EqualTo(ErrorCodes.NotFound));
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public async Task A_counter_is_kept_for_its_instance_or_once_on_a_singleton()
        {
            await LoadedAsync(Part(2, 0, Hero(1, "knight"), Hero(2, "mage")), Part(4, 0, Instance(1)), Part(6, 0, Instance(21)));

            var knight = GameData.Get<Hero>(1);

            Assert.That((knight.Wins.Number, knight.Wins.Subject), Is.EqualTo((31L, 1L)));
            Assert.That(GameData.Get<Currency>(21).BoughtToday, Is.EqualTo(new PlayerCounter(33, 21)));
            Assert.That(GameData.Get<Settings>().DailyPulls, Is.EqualTo(new PlayerCounter(32, 0)));
            Assert.That(knight.Wins == GameData.Get<Hero>(1).Wins && knight.Wins != GameData.Get<Hero>(2).Wins, Is.True);
        }

        [Test]
        public async Task A_registration_survives_the_SDKs_reset_and_a_later_one_reads_from_the_next_deploy()
        {
            // As entering Play Mode does, through ResetShared.
            ToabaClient.Shared = null;
            Launch();
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));

            GameDataSchema.Register("production", backend.Definitions, 1);
            Assert.That(Keys(), Is.EqualTo(new[] { "Aria" }));
            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            await gameData.CheckAsync();
            await GameData.ApplyAsync();

            var none = Assert.Throws<InvalidOperationException>(() => GameData.All<Hero>());
            Assert.That(none.Message, Does.Contain("No generated game data code is registered"));

            var refused = Assert.Throws<ArgumentException>(() => GameDataSchema.Register("production", backend.Definitions, 2));
            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            await gameData.CheckAsync();
            await GameData.ApplyAsync();

            Assert.That(refused.Message, Does.Contain("format 2"));
            Assert.That(Assert.Throws<InvalidOperationException>(() => GameData.All<Hero>()).Message, Does.Contain("format 2"));
        }

        [Test]
        public async Task Missing_and_mistyped_values_read_as_absent_with_one_warning_each_naming_the_template()
        {
            await LoadedAsync(Part(2, 0,
                Instance(1, ("k3x9ab2f", "knight"), ("q2w3e4r5", "ten"), ("p0q7m1zt", "n3wv4lue"), ("x0x0x0x0", 5), ("a1s2d3f4", new object[] { 2, "three" })),
                Instance(2, ("k3x9ab2f", "mage"), ("q2w3e4r5", 1.5), ("e3r4t5y6", 7))));

            var knight = GameData.Get<Hero>(1);
            var mage = GameData.Get<Hero>(2);

            // An unknown value set value reads 0, and a parameter the code doesn't know is ignored.
            Assert.That((knight.Attack, knight.Rarity, knight.Stats.Hp), Is.EqualTo((10, (Rarity)0, 0)));
            Assert.That(knight.Friends.Select(friend => friend.Number), Is.EqualTo(new[] { 2L, 0L }));
            Assert.That((mage.Attack, mage.Tier, mage.Stats.Hp), Is.EqualTo((10, Rarity.Common, 0)));
            Assert.That(warnings, Is.EqualTo(new[]
            {
                "Game data of template Hero (2), instance 1: parameter q2w3e4r5 holds a text where a 32-bit integer was expected.",
                "Game data of template Hero (2), instance 1: parameter z9x8c7v6 is required and has no value.",
                "Game data of template Hero (2), instance 1: parameter a1s2d3f4 holds a text where a reference was expected.",
                "Game data of template Hero (2), instance 2: parameter e3r4t5y6 holds an integer where a value set's value was expected.",
            }));
        }

        [Test]
        public async Task Code_generated_from_other_definitions_warns_once_per_deploy_whatever_its_bookmark()
        {
            const string different = "The game data has definitions different from the ones its code was generated from. Generate the game data code again.";
            GameDataSchema_.Register_("production", "0000");
            await LoadedAsync(Part(2, 0, Hero(1, "Aria")));

            Assert.That(warnings, Is.EqualTo(new[] { different }));

            backend.Deploy("change_2", Part(2, 0, Hero(1, "Aria II")));
            await gameData.CheckAsync();
            await gameData.ApplyAsync();
            Assert.That(warnings, Is.EqualTo(new[] { different, different }));

            // The same definitions don't warn, and code from another bookmark does.
            backend.Deploy("change_3", Part(2, 0, Hero(1, "Aria III")));
            GameDataSchema_.Register_("production", backend.Definitions);
            await gameData.CheckAsync();
            await gameData.ApplyAsync();
            Assert.That(warnings, Has.Count.EqualTo(2));
            GameDataSchema_.Register_("staging", "0000");
            backend.Deploy("change_4", Part(2, 0, Hero(1, "Aria IV")));
            await gameData.CheckAsync();
            await gameData.ApplyAsync();

            Assert.That(Keys(), Is.EqualTo(new[] { "Aria IV" }));
            Assert.That(warnings, Is.EqualTo(new[] { different, different, different }));
        }
    }
}
