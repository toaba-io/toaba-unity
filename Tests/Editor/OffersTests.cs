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
    public class OffersTests
    {
        const string Key = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        const string Time = "2027-01-01T09:58:30.114210Z";
        const string Midnight = "2027-01-02T00:00:00Z";
        static readonly DateTimeOffset Now = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        static readonly DateTimeOffset MidnightTime = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

        GameDataBackend backend;
        Foreground foreground;
        ToabaClient client;
        double realtime;
        int changes;

        // Gems are currency 1. Packs: 50 costs 20 gems, 51 is free once a day, 52 costs gems and is sold 3 times a
        // campaign, 53 is only in campaigns, once in each.
        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend { Revision = 3 };
            backend.Collectibles.Add((1, 100, 3));
            backend.SealedParts = new[] { new[] { (53L, Seal(Key, 10, Pack(53, "halloween", null, "campaign", 1))) } };
            backend.Deploy("change_1",
                (6, 0, new[] { Instance(1), Instance(2) }),
                (10, 0, new[] { Pack(50, "sword", 20), Pack(51, "daily", null, "day", 1), Pack(52, "chest", 200, "campaign", 3), Dollars(54, "dollars") }));
            foreground = new Foreground();
            realtime = 1000;
            var api = new ApiClient("pk_test", backend.Server.Url, PassAsync, () => realtime);
            client = backend.Launch(new MemoryStore(), lifecycle: foreground.Lifecycle, api: api);
            client.Offers = new OffersService(
                client.Players, client.Clock, client.GameData, client.State, new Retries(api, client.Players, foreground.Lifecycle),
                foreground.Lifecycle);
            client.Clock.Set(Now, realtime, realtime);
            changes = 0;
            Offers.Changed += () => changes++;
        }

        [TearDown]
        public void TearDown()
        {
            backend.Dispose();
            foreground.Dispose();
        }

        static Dictionary<string, object> Pack(long id, string key, int? gems, string per = null, int count = 0) => Instance(id, new (string, object)[]
        {
            ("k1e2y3g4", key),
            ("price", gems == null ? (object)new { Type = "free" } : new { Type = "collectibles", Collectibles = Held(1, gems.Value) }),
            ("gives", Held(2, 5)),
            ("limit", per == null ? null : new { Count = count, Per = per }),
        }.Where(value => value.Item2 != null).ToArray());

        static Dictionary<string, object> Dollars(long id, string key) => Instance(
            id, ("k1e2y3g4", key), ("price", new { Type = "money", Amount = 499 }), ("gives", Held(2, 5)));

        static object Held(long collectible, int quantity) => new[] { new { Collectible = collectible, Quantity = quantity } };

        // Waits take no time in the test, and move the game's time on.
        Awaitable PassAsync(TimeSpan wait, CancellationToken cancellation)
        {
            realtime += wait.TotalSeconds;
            var done = new AwaitableCompletionSource();
            done.SetResult();
            return done.Awaitable;
        }

        async Task LoadedAsync()
        {
            await client.Players.SignInAnonymouslyAsync();
            await GameData.LoadAsync();
            await State.LoadAsync();
            await Expect.Until(() => Offers.Status(Offer("daily")).Reason != OfferReason.NotLoaded);
            backend.Server.ClearRequests();
            changes = 0;
        }

        void Live(string endTime = null) => backend.LiveInstances = new[] { (53L, Key, endTime) };

        static GemPack Offer(string key) => GameData.Find<GemPack>(key);

        static long Gems => State.Quantity(GameData.Get<Currency>(1));

        static (OfferReason Reason, int? Left) Status(string key) => (Offers.Status(Offer(key)).Reason, Offers.Status(Offer(key)).Left);

        TestServer.Request[] Sent(string path) => backend.Server.Requests.Where(request => request.Path == path).ToArray();

        TestServer.Request[] Orders() => Sent(OffersPath + "/orders");

        string[] Keys() => Orders().Select(order => order.Headers["Idempotency-Key"]).Distinct().ToArray();

        static TestServer.Response Order(string state = "delivered", object playerState = null, object count = null, string reason = null) =>
            TestServer.Response.Text(201, Json.Serialize(new { Data = new { State = state, Reason = reason }, PlayerState = playerState, PurchaseCount = count }));

        static object Changed(long revision, long gems, long offer = 50) => new
        {
            Revision = revision,
            Collectibles = new[] { new { Id = 1, Quantity = gems } },
            Counters = new[] { new { Counter = 19, Subject = offer, Value = 1, UpdateTime = Time } },
        };

        [Test]
        public async Task The_status_says_what_the_player_can_buy()
        {
            backend.PurchaseCounts.AddRange(new[] { (51L, "day:2027-01-01", 1, Midnight), (52L, "ever", 1, null) });
            await LoadedAsync();

            Assert.That(Status("sword"), Is.EqualTo((OfferReason.None, (int?)null)));
            Assert.That(Status("daily"), Is.EqualTo((OfferReason.SoldOut, (int?)0)));
            Assert.That(Offers.Status(Offer("daily")).ResetTime, Is.EqualTo(MidnightTime));
            Assert.That(Status("chest"), Is.EqualTo((OfferReason.NotEnough, (int?)2)));
        }

        [Test]
        public async Task A_limit_starts_over_at_its_reset_time_without_asking()
        {
            backend.PurchaseCounts.Add((51, "day:2027-01-01", 1, Midnight));
            await LoadedAsync();

            realtime += (MidnightTime - Now).TotalSeconds;
            client.Offers.Poll();
            client.Offers.Poll();

            Assert.That(Status("daily"), Is.EqualTo((OfferReason.None, (int?)1)));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(backend.Server.Requests, Is.Empty);
        }

        [Test]
        public async Task Limited_offers_are_not_loaded_until_the_counts_arrive()
        {
            var counts = backend.PurchaseCounts;
            backend.PurchaseCounts = null;
            await client.Players.SignInAnonymouslyAsync();
            await GameData.LoadAsync();
            await State.LoadAsync();
            await Expect.Until(() => Sent(OffersPath).Length > 0);

            Assert.That(Offers.Status(Offer("sword")).CanBuy, Is.True);
            Assert.That(Status("daily"), Is.EqualTo((OfferReason.NotLoaded, (int?)null)));

            backend.PurchaseCounts = counts;
            await Expect.Until(() => Status("daily") == (OfferReason.None, 1));
        }

        [Test]
        public async Task A_limit_per_campaign_counts_in_the_run_the_offer_is_live_in_until_it_ends()
        {
            Live(Midnight);
            backend.PurchaseCounts.Add((53, "campaign:run_0", 1, null));
            await LoadedAsync();
            Assert.That(Status("halloween"), Is.EqualTo((OfferReason.None, (int?)1)));

            backend.PurchaseCounts.Add((53, "campaign:run_1", 1, null));
            foreground.Resume();
            await Expect.Until(() => Status("halloween") == (OfferReason.SoldOut, 0));

            realtime += (MidnightTime - Now).TotalSeconds;
            Assert.That(Status("halloween").Reason, Is.EqualTo(OfferReason.NotLive));
        }

        [Test]
        public async Task An_offer_that_can_only_be_claimed_is_not_live()
        {
            backend.ClaimableInstances = new[] { (53L, Key, (string)null) };
            await LoadedAsync();

            Assert.That(Status("halloween").Reason, Is.EqualTo(OfferReason.NotLive));
        }

        [Test]
        public async Task A_purchase_is_one_request_and_then_the_state_and_the_limit_have_it()
        {
            await LoadedAsync();
            backend.Orders = _ => Order(playerState: Changed(4, 60, 52), count: new { Offer = 52, Period = "ever", Count = 2 });

            await Offers.BuyAsync(Offer("chest"), 2);

            Assert.That((Gems, State.Bought(Offer("chest")), Status("chest").Left), Is.EqualTo((60L, 1L, (int?)1)));
            Assert.That(backend.Server.Requests.Single().Body, Is.EqualTo(
                "{\"offer\":52,\"quantity\":2,\"price\":{\"type\":\"collectibles\",\"collectibles\":[{\"collectible\":1,\"quantity\":200}]}," +
                "\"gives\":[{\"collectible\":2,\"quantity\":5}]}"));
            Assert.That(changes, Is.GreaterThan(0));
        }

        [Test]
        public async Task A_purchase_sends_the_same_request_until_it_is_finished()
        {
            await LoadedAsync();
            var answers = new Queue<TestServer.Response>(new[]
            {
                TestServer.Response.Drop(),
                TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}"),
                TestServer.Response.Text(500, "Internal Server Error"),
                TestServer.Response.Text(429, "{\"error_msg\":\"rate limit exceeded\"}"),
                Order("pending"),
                Order(),
            });
            backend.Orders = _ => answers.Dequeue();
            backend.Revision = 6;
            backend.Collectibles[0] = (1, 80, 6);

            await Offers.BuyAsync(Offer("sword"));
            backend.Orders = _ => Order(playerState: Changed(7, 60));
            await Offers.BuyAsync(Offer("sword"));

            Assert.That(Orders().Take(6).Select(order => (order.Body, order.Headers["Idempotency-Key"])).Distinct().Count(), Is.EqualTo(1));
            Assert.That((Orders().Length, Keys().Length, Gems), Is.EqualTo((7, 2, 60L)));
        }

        [Test]
        public async Task A_purchase_after_changes_the_game_missed_reads_them_too()
        {
            await LoadedAsync();
            backend.Orders = _ => Order(playerState: Changed(5, 60));
            backend.Revision = 5;
            backend.Collectibles[0] = (1, 60, 5);
            backend.Collectibles.Add((2, 7, 4));

            await Offers.BuyAsync(Offer("sword"));

            Assert.That((Gems, State.Quantity(GameData.Get<Currency>(2))), Is.EqualTo((60L, 7L)));
        }

        [TestCase(429, "sold_out")]
        [TestCase(409, "offer_changed")]
        [TestCase(400, "offer_not_live")]
        public async Task A_purchase_Toaba_declines_throws_at_once_and_the_game_reads_what_it_missed(int status, string code)
        {
            await LoadedAsync();
            backend.Orders = _ => TestServer.Response.Text(status, $"{{\"error\":\"{code}\"}}");

            var error = await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("daily")));
            client.GameData.Poll();

            Assert.That((error.Code, Orders().Length), Is.EqualTo((code, 1)));
            await Expect.Until(() => Sent(code == "sold_out" ? OffersPath : LiveValues.Path).Length == 1);
        }

        [Test]
        public async Task A_player_who_cant_pay_keeps_everything()
        {
            await LoadedAsync();
            backend.Orders = _ => Order("refused", reason: "insufficient_quantity");
            backend.Revision = 4;
            backend.Collectibles[0] = (1, 5, 4);

            var error = await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("sword")));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.InsufficientQuantity));
            await Expect.Until(() => Status("sword").Reason == OfferReason.NotEnough);
        }

        [Test]
        public async Task A_second_tap_joins_the_purchase_and_cancelling_leaves_it_running()
        {
            await LoadedAsync();
            var held = new TaskCompletionSource<bool>();
            backend.Orders = _ =>
            {
                var answer = Order(playerState: Changed(4, 80));
                answer.After = held.Task;
                return answer;
            };
            var cancel = new CancellationTokenSource();

            async Task BuyAsync() => await Offers.BuyAsync(Offer("sword"), cancellation: cancel.Token);

            var taps = new[] { BuyAsync(), BuyAsync() };
            await Expect.Until(() => Orders().Length == 1);
            cancel.Cancel();
            foreach (var tap in taps)
                await Expect.Throws<OperationCanceledException>(() => tap);
            held.SetResult(true);

            await Expect.Until(() => Gems == 80);
            Assert.That(Orders(), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task Buying_again_continues_an_unanswered_purchase_until_the_state_has_it()
        {
            await LoadedAsync();
            backend.Orders = _ => Order("pending");

            async Task UnansweredAsync() => Assert.That(
                (await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("sword")))).Code, Is.EqualTo(ErrorCodes.NetworkError));

            await UnansweredAsync();
            await client.State.CatchUpAsync();
            await UnansweredAsync();
            Assert.That(Keys(), Has.Length.EqualTo(1));

            backend.Revision = 4;
            backend.Counters.Add((19, 50, 1, 4, Time, null));
            await client.State.CatchUpAsync();
            await UnansweredAsync();
            Assert.That(Keys(), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task An_unanswered_purchase_reads_the_limit_again()
        {
            await LoadedAsync();
            backend.Orders = _ => Order("pending");
            backend.PurchaseCounts.Add((51, "day:2027-01-01", 1, Midnight));

            await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("daily")));

            await Expect.Until(() => Status("daily").Reason == OfferReason.SoldOut);
        }

        [Test]
        public async Task An_error_that_says_nothing_about_the_order_keeps_it()
        {
            await LoadedAsync();
            var answers = new Queue<TestServer.Response>(new[]
            {
                Order("pending"), TestServer.Response.Text(409, "{\"error\":\"session_busy\"}"), Order(playerState: Changed(4, 80)),
            });
            backend.Orders = _ => answers.Dequeue();

            await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("sword")));
            await Offers.BuyAsync(Offer("sword"));

            Assert.That((Orders().Length, Keys().Length, Gems), Is.EqualTo((3, 1, 80L)));
        }

        [Test]
        public async Task A_purchase_is_finished_only_once_the_state_has_it()
        {
            await LoadedAsync();
            backend.Orders = _ => Order();
            backend.StateDown = true;
            var buying = new[] { BuyAsync(), BuyAsync() };
            await Expect.Until(() => Orders().Length > 2);
            Assert.That(buying.Any(purchase => purchase.IsCompleted), Is.False);

            backend.Revision = 4;
            backend.Collectibles[0] = (1, 80, 4);
            backend.StateDown = false;
            await Task.WhenAll(buying);

            Assert.That((Keys().Length, Gems), Is.EqualTo((1, 80L)));

            static async Task BuyAsync() => await Offers.BuyAsync(Offer("sword"));
        }

        [Test]
        public async Task A_refused_purchase_gives_its_place_in_the_limit_back()
        {
            await LoadedAsync();
            backend.Orders = _ =>
            {
                backend.PurchaseCounts.Clear();
                return Order("refused", reason: "insufficient_quantity");
            };
            backend.PurchaseCounts.Add((51, "day:2027-01-01", 1, Midnight));
            foreground.Resume();
            await Expect.Until(() => Status("daily").Reason == OfferReason.SoldOut);

            await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("daily")));

            await Expect.Until(() => Status("daily") == (OfferReason.None, 1));
        }

        [Test]
        public async Task The_shop_is_drawn_again_once_the_clock_is_right()
        {
            await LoadedAsync();

            client.Clock.Set(MidnightTime, realtime, realtime);

            Assert.That(changes, Is.GreaterThan(0));
        }

        [Test]
        public async Task An_offer_with_a_price_from_a_later_version_is_listed_and_cant_be_bought()
        {
            await LoadedAsync();

            Assert.That(Status("dollars").Reason, Is.EqualTo(OfferReason.PriceUnsupported));
            var error = await Expect.Throws<ToabaException>(async () => await Offers.BuyAsync(Offer("dollars")));
            Assert.That(error.Code, Is.EqualTo(ErrorCodes.PriceUnsupported));
        }

        [Test]
        public async Task Buying_a_campaigns_offer_asks_what_is_live_next()
        {
            Live();
            await LoadedAsync();
            backend.Orders = _ => Order(playerState: Changed(4, 100));

            await Offers.BuyAsync(Offer("sword"));
            client.GameData.Poll();
            Assert.That(backend.LiveRequests(), Is.Empty);

            await Offers.BuyAsync(Offer("halloween"));
            client.GameData.Poll();
            await Expect.Until(() => backend.LiveRequests().Length == 1);
        }

        [Test]
        public async Task Counts_read_from_before_a_purchase_are_read_again()
        {
            await LoadedAsync();
            var held = new TaskCompletionSource<bool>();
            backend.CountsHeld = held.Task;
            foreground.Resume();
            await Expect.Until(() => Sent(OffersPath).Length == 1);
            backend.PurchaseCounts.Add((51, "day:2027-01-01", 1, Midnight));
            backend.Orders = _ => Order(playerState: Changed(4, 100, 51), count: new { Offer = 51, Period = "day:2027-01-01", Count = 1, ResetTime = Midnight });
            await Offers.BuyAsync(Offer("daily"));
            var drawn = changes;

            held.SetResult(true);

            await Expect.Until(() => changes > drawn);
            Assert.That((Status("daily").Reason, Sent(OffersPath).Length), Is.EqualTo((OfferReason.SoldOut, 2)));
        }

        [Test]
        public async Task Another_players_counts_are_never_shown()
        {
            backend.PurchaseCounts.Add((51, "day:2027-01-01", 1, Midnight));
            await LoadedAsync();
            Assert.That(Status("daily").Reason, Is.EqualTo(OfferReason.SoldOut));
            var held = new TaskCompletionSource<bool>();
            backend.CountsHeld = held.Task;
            foreground.Resume();
            await Expect.Until(() => Sent(OffersPath).Length == 1);

            client.Players.SwitchProfile("second");
            Assert.That(Status("daily").Reason, Is.EqualTo(OfferReason.NotLoaded));

            backend.CountsHeld = null;
            backend.PurchaseCounts.Clear();
            backend.PlayerId = "pl_2";
            await client.Players.SignInAnonymouslyAsync();
            await Expect.Until(() => State.IsLoaded && Status("daily") == (OfferReason.None, 1));
            held.SetResult(true);
        }
    }
}
