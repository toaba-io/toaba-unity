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
using static Toaba.Tests.PendingCalls;

namespace Toaba.Tests
{
    public class FunctionsTests
    {
        GameDataBackend backend;
        List<TimeSpan> waits;
        List<string> warnings;
        MemoryStore store;
        PlayersService players;
        GameDataService gameData;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            waits = new List<TimeSpan>();
            warnings = new List<string>();
            store = new MemoryStore();
            Launch();
        }

        [TearDown]
        public void TearDown() => backend.Dispose();

        void Launch()
        {
            var client = backend.Launch(store, waits, log: warnings.Add);
            players = client.Players;
            gameData = client.GameData;
        }

        // Deploys hero 1 with the key.
        string DeployHero(string change, string key) => backend.Deploy(change,
            (2, 0, new[] { Hero(1, key) }));

        sealed class Weapon
        {
            public string Title;
        }

        TestServer.Request[] FunctionCalls() =>
            backend.Server.Requests.Where(request => request.Path.StartsWith("/v1/functions/")).ToArray();

        string[] SentKeys() => FunctionCalls().Select(request => request.Headers["Idempotency-Key"]).ToArray();

        Task Sent(int count) => Expect.Until(() => FunctionCalls().Length >= count);

        FunctionsService Service(Func<TimeSpan, CancellationToken, Awaitable> wait, Func<double> realtime = null, AppLifecycle lifecycle = null) =>
            new FunctionsService(
                new Retries(new ApiClient("pk_test", backend.Server.Url, wait, realtime), players, lifecycle),
                players, new SavedValues(store), () => gameData, () => null, warnings.Add);

        static Awaitable Never(TimeSpan wait, CancellationToken cancellation) => new AwaitableCompletionSource().Awaitable;

        // Each pause is a random part, at least half, of the longest it may be.
        void AssertPauses(params double[] longest)
        {
            Assert.That(waits, Has.Count.EqualTo(longest.Length));
            foreach (var (wait, most) in waits.Zip(longest, (wait, most) => (wait.TotalSeconds, most)))
                Assert.That(wait, Is.InRange(most / 2, most));
        }

        [Test]
        public async Task A_function_call_sends_the_same_request_and_key_until_it_gets_an_answer()
        {
            var loaded = DeployHero("change_1", "Aria");
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
            waits.Clear();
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
            AssertPauses(1, 2, 4, 8, 16, 30, 30);
            Assert.That(store.SavedCalls(), Is.Empty);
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
            Assert.That(store.SavedCalls(), Is.Empty);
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
            Assert.That(store.SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { key }));
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            await functions.CallAsync("shop/buy", new { Count = 3 });
            Assert.That(store.SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { key }));
            var weapon = await functions.CallAsync<Weapon>("shop/buy", new { Count = 2 });

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NetworkError));
            Assert.That(error.Message, Does.Contain($"function_unavailable: send {sends}"));
            Assert.That(now, Is.InRange(90, 120));
            var keys = SentKeys();
            Assert.That(keys.Take(sends).Append(keys[sends + 1]), Is.All.EqualTo(key));
            Assert.That(keys[sends], Is.Not.EqualTo(key));
            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_goes_on_when_the_game_returns_however_long_it_was_away()
        {
            await players.SignInAnonymouslyAsync();
            using var foreground = new Foreground();
            var now = 0.0;
            var functions = Service(UntilCancelled, () => now, foreground.Lifecycle);
            backend.Functions = _ => TestServer.Response.Drop();
            var call = functions.CallAsync<Weapon>("shop/buy");
            await Expect.Until(() => waits.Count == 1);

            foreground.Lifecycle.Changed(false);
            now += 3600;
            foreground.Lifecycle.Changed(true);
            await Expect.Until(() => waits.Count == 2);
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            foreground.Resume();

            Assert.That((await call).Title, Is.EqualTo("Sword"));
            Assert.That(SentKeys().Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task A_call_cut_off_while_the_game_was_away_is_sent_again_at_once()
        {
            await players.SignInAnonymouslyAsync();
            using var foreground = new Foreground();
            var functions = Service(UntilCancelled, lifecycle: foreground.Lifecycle);
            var cutOff = new TaskCompletionSource<bool>();
            backend.Functions = _ =>
            {
                var drop = TestServer.Response.Drop();
                drop.After = cutOff.Task;
                return drop;
            };
            var call = functions.CallAsync<Weapon>("shop/buy");
            await Sent(1);

            foreground.Resume();
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");
            cutOff.SetResult(true);

            Assert.That((await call).Title, Is.EqualTo("Sword"));
        }

        Awaitable UntilCancelled(TimeSpan wait, CancellationToken cancellation)
        {
            waits.Add(wait);
            var done = new AwaitableCompletionSource();
            cancellation.Register(() => done.TrySetCanceled());
            return done.Awaitable;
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
            Assert.That(store.SavedCalls(), Has.Length.EqualTo(1));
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

            AssertPauses(1);
            Assert.That(FunctionCalls(), Has.Length.EqualTo(1));
            Assert.That(store.SavedCalls(), Has.Length.EqualTo(1));
            backend.Functions = _ => TestServer.Response.Text(200, "{}");
            await functions.CallAsync("shop/buy");
            Assert.That(SentKeys().Distinct().Count(), Is.EqualTo(1));
            Assert.That(store.SavedCalls(), Is.Empty);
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
            Assert.That(store.SavedCalls(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task A_resumed_call_answers_text_as_text()
        {
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Drop();
            _ = Service(Never).CallAsync<string>("hello");
            await Sent(1);

            Launch();
            backend.Functions = _ => TestServer.Response.Text(200, "Hello Momoiro");
            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed.Single().Result<string>(), Is.EqualTo("Hello Momoiro"));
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
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task The_same_call_after_a_restart_continues_the_saved_one()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "shop/buy"));
            backend.Functions = _ => TestServer.Response.Text(200, "{\"title\":\"Sword\"}");

            var weapon = await Functions.CallAsync<Weapon>("shop/buy", new { Count = 2 });
            var resumed = await Functions.ResumeAsync();

            Assert.That(weapon.Title, Is.EqualTo("Sword"));
            Assert.That(SentKeys(), Is.EqualTo(new[] { "k1" }));
            Assert.That(resumed, Is.Empty);
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task Resumed_calls_come_back_in_order_and_one_that_failed_throws_its_error()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "weapons/sword", age: 120), Call("k2", "shop/buy"));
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
            Assert.That(store.SavedCalls(), Is.Empty);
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
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task ResumeAsync_asks_a_call_once_while_the_player_is_away()
        {
            using var foreground = new Foreground();
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            await Expect.Throws<ToabaException>(async () => await Functions.CallAsync("daily"));
            backend.Server.ClearRequests();
            var service = Service(Instant.Wait(waits), lifecycle: foreground.Lifecycle);
            foreground.Lifecycle.Changed(false);

            await service.ResumeAsync();

            Assert.That(FunctionCalls(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task ResumeAsync_asks_each_call_once_and_stops_when_there_is_no_connection()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "a"), Call("k2", "b"), Call("k3", "c"));
            backend.Functions = request => request.Headers["Idempotency-Key"] == "k1"
                ? TestServer.Response.Text(503, "{\"error\":\"function_unavailable\"}")
                : TestServer.Response.Drop();

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(SentKeys(), Is.EqualTo(new[] { "k1", "k2" }));
            Assert.That(waits, Is.Empty);
            Assert.That(store.SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { "k1", "k2", "k3" }));
        }

        [Test]
        public async Task Two_resumes_never_return_the_same_call()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "a"), Call("k2", "b"));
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
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_call_made_again_while_ResumeAsync_works_on_another_is_continued_and_not_resumed()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "a"), Call("k2", "shop/buy"));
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
            Assert.That(store.SavedCalls(), Is.Empty);
        }

        [Test]
        public async Task A_cancelled_ResumeAsync_returns_the_answers_it_got()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "a"), Call("k2", "b"));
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
            Assert.That(store.SavedCalls().Select(call => call.Key), Is.EqualTo(new[] { "k2" }));
        }

        [Test]
        public async Task A_call_older_than_23_hours_or_from_the_future_is_dropped_unsent()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_1", Call("k1", "shop/buy", age: 23 * 60 * 60), Call("k2", "shop/buy", age: -3600));

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(FunctionCalls(), Is.Empty);
        }

        [Test]
        public async Task Calls_made_while_signed_out_throw_not_signed_in_and_keep_nothing()
        {
            var call = await Expect.Throws<ToabaException>(async () => await Functions.CallAsync("shop/buy"));
            var resume = await Expect.Throws<ToabaException>(async () => await Functions.ResumeAsync());

            Assert.That((call.Code, resume.Code), Is.EqualTo((ErrorCodes.NotSignedIn, ErrorCodes.NotSignedIn)));
            Assert.That(FunctionCalls(), Is.Empty);
            Assert.That(store.Values.Keys.Where(key => key.EndsWith(".calls")), Is.Empty);
        }

        [Test]
        public async Task Another_players_calls_are_neither_resumed_nor_sent()
        {
            await players.SignInAnonymouslyAsync();
            store.SaveCalls("pl_2", Call("k1", "shop/buy"));

            var resumed = await Functions.ResumeAsync();

            Assert.That(resumed, Is.Empty);
            Assert.That(FunctionCalls(), Is.Empty);
            Assert.That(store.SavedCalls("pl_2"), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task A_function_that_read_other_game_data_starts_its_download_and_UpdateAsync_moves_to_it()
        {
            DeployHero("change_1", "Aria");
            await players.SignInAnonymouslyAsync();
            await gameData.LoadAsync();
            var newer = DeployHero("change_2", "Aria II");
            backend.Functions = _ => TestServer.Response.Text(
                409, "{\"error\":\"game_data_changed\"}", ("X-Toaba-Game-Data", newer));
            var update = GameDataEvents.NextUpdate(gameData);

            var error = await Expect.Throws<ToabaException>(async () => await Functions.CallAsync("shop/buy"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.GameDataChanged));
            Assert.That(await Expect.Done(update), Is.True);
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That(GameData.All<Hero>().Select(hero => hero.Key), Is.EqualTo(new[] { "Aria II" }));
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
        public async Task A_function_that_returns_a_string_answers_its_text()
        {
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(200, "Hello Momoiro");

            Assert.That(await Functions.CallAsync<string>("hello", new { Name = "Momoiro" }), Is.EqualTo("Hello Momoiro"));
        }

        [Test]
        public async Task A_function_called_with_another_channels_game_data_warns_once_in_development()
        {
            DeployHero("change_1", "Aria");
            await gameData.LoadAsync();
            backend.PlayerChannel = "staging";
            await players.SignInAnonymouslyAsync();
            backend.Functions = _ => TestServer.Response.Text(200, "{}");
            var functions = new FunctionsService(new Retries(backend.Api(waits), players), players, new SavedValues(store), () => gameData, () => null, warnings.Add);

            await functions.CallAsync("hello");
            await functions.CallAsync("hello");

            Assert.That(warnings, Is.EqualTo(new[] { "Game data is from channel main, but this player is in staging. Apply the update." }));
        }
    }
}
