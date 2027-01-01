using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    internal sealed class OffersService
    {
        internal const string Path = "/v1/offers/players/me/orders";

        readonly PlayersService players;
        readonly ClockService clock;
        readonly GameDataService gameData;
        readonly StateService state;
        readonly Retries retries;
        readonly PurchaseCounts counts;
        readonly Dictionary<(string Player, string Order), Purchase> unfinished = new Dictionary<(string, string), Purchase>();
        readonly UnpaidOrders unpaid;
        readonly Action<string> open;
        DateTimeOffset? nextChange;

        public event Action Changed;

        public event Action<Collectibles> Completed
        {
            add => unpaid.Completed += value;
            remove => unpaid.Completed -= value;
        }

        internal OffersService(
            PlayersService players,
            ClockService clock,
            GameDataService gameData,
            StateService state,
            Retries retries,
            SavedValues savedValues,
            Action<string> open,
            AppLifecycle lifecycle)
        {
            this.players = players;
            this.clock = clock;
            this.gameData = gameData;
            this.state = state;
            this.retries = retries;
            this.open = open;
            unpaid = new UnpaidOrders(players, gameData, state, retries, savedValues, Delivered, lifecycle);
            counts = new PurchaseCounts(players, retries);
            counts.Changed += Raise;
            clock.Synced += Raise;
            players.SessionChanged += () =>
            {
                if (counts.AreLoaded)
                    return;
                ReadCounts();
                Raise();
            };
            if (lifecycle == null)
                return;
            lifecycle.Updated += Poll;
            lifecycle.Resumed += ReadCounts;
        }

        public OfferStatus Status(IOffer offer)
        {
            var now = clock.UtcNow;
            if (gameData.Current?.IsLive(offer, now) != true)
                return new OfferStatus(OfferReason.NotLive);
            if (!offer.Price.IsSupported)
                return new OfferStatus(OfferReason.PriceUnsupported);
            var costs = offer.Price.Collectibles;
            if (offer.Limit != null && !counts.AreLoaded || costs.Count > 0 && !state.IsLoaded)
                return new OfferStatus(OfferReason.NotLoaded);

            var payable = costs.All(cost => state.Snapshot.Quantity(cost.Number) >= cost.Quantity) ? OfferReason.None : OfferReason.NotEnough;
            if (offer.Limit is not { } limit)
                return new OfferStatus(payable);
            var bought = counts.Of(offer, gameData.Current.Given(offer.Number), now);
            var left = Math.Max(0, limit.Count - (bought?.Count ?? 0));
            return new OfferStatus(left == 0 ? OfferReason.SoldOut : payable, left, bought?.ResetTime);
        }

        public async Awaitable BuyAsync(IOffer offer, int quantity, CancellationToken cancellation)
        {
            if (quantity < 1)
                throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "A quantity is at least 1.");
            if (quantity > 1 && offer.Price.Usd != null)
                throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "An offer for real money is bought one at a time.");
            cancellation.ThrowIfCancellationRequested();
            var order = Json.Serialize(OrderOf(offer, quantity));
            var id = (await players.SignedInPlayerAsync(), order);
            var bought = state.IsLoaded ? state.Snapshot.Bought(offer) : (long?)null;
            if (!unfinished.TryGetValue(id, out var purchase) || !purchase.Sending.Running && bought > purchase.BoughtBefore)
                unfinished[id] = purchase = Start(id, offer, bought);
            // No call waits for it any more, so the player may have closed the page.
            else if (purchase.Sending.Running && purchase.Waiting == 0 && purchase.Unpaid != null)
                open(purchase.Unpaid.Checkout.Url);
            purchase.Waiting++;
            try
            {
                await purchase.Sending.RunAsync(cancellation);
            }
            finally
            {
                purchase.Waiting--;
            }
        }

        Purchase Start((string Player, string Order) id, IOffer offer, long? bought)
        {
            var purchase = new Purchase { Key = Guid.NewGuid().ToString(), BoughtBefore = bought };
            purchase.Sending = new SharedTask(() => FinishAsync(id, purchase, offer));
            return purchase;
        }

        internal void GameDataUsed()
        {
            if (!counts.AreLoaded)
                ReadCounts();
            unpaid.FollowWhenReady();
            Raise();
        }

        internal void Raise()
        {
            nextChange = NextChange(clock.UtcNow);
            Events.Raise(Changed);
        }

        internal void Poll()
        {
            if (clock.UtcNow >= nextChange)
                Raise();
        }

        DateTimeOffset? NextChange(DateTimeOffset now) =>
            counts.ResetTimes
                .Concat(gameData.Current?.Deploy.Live.Instances.Select(given => given.EndTime) ?? Enumerable.Empty<DateTimeOffset?>())
                .Where(time => time > now)
                .Min();

        void ReadCounts()
        {
            if (players.IsSignedIn && gameData.Current?.Offers().Any(offer => offer.Limit != null) == true)
                counts.Read();
        }

        async Task FinishAsync((string Player, string Order) id, Purchase purchase, IOffer offer)
        {
            try
            {
                var answer = await retries.RunAsync(id.Player, () => SendAsync(id.Player, id.Order, purchase.Key), Unanswered, Retries.CallSeconds);
                if (answer.Checkout == null)
                {
                    unpaid.Remove(id.Player, answer.Data.Id);
                    Bought(id.Player, answer.PurchaseCount);
                }
                else
                {
                    purchase.Unpaid = answer;
                    unpaid.Add(id.Player, answer.Data.Id);
                    open(answer.Checkout.Url);
                    await unpaid.FollowAsync(id.Player, answer.Data.Id);
                }
                Forget(id, purchase);
            }
            catch (ToabaException error) when (Unanswered(error))
            {
                // Saved again, so Completed tells it if it was delivered meanwhile.
                if (purchase.Unpaid != null && IsUnfinished(id, purchase))
                    unpaid.Add(id.Player, purchase.Unpaid.Data.Id);
                if (offer.Limit != null)
                    counts.ReadAgain();
                throw new ToabaException(ErrorCodes.NetworkError, $"The purchase got no answer ({error.Code}: {error.Message}).");
            }
            catch (ToabaException error) when (Declined(error))
            {
                Forget(id, purchase);
                CatchUpAfter(error.Code, offer);
                throw;
            }
        }

        async Awaitable<PurchaseAnswer> SendAsync(string player, string order, string key)
        {
            var answer = (await players.SendAuthorizedAsync(
                "POST", Path, new JRaw(order), CancellationToken.None,
                new RequestOptions { Headers = new Dictionary<string, string> { ["Idempotency-Key"] = key } })).Body<PurchaseAnswer>();
            switch (answer.Data?.State)
            {
                case OrderRow.Delivered:
                    await state.ChangedAsync(player, answer.PlayerState);
                    return answer;
                case OrderRow.Unpaid:
                    return answer;
                default:
                    throw OrderRow.Undelivered(answer.Data);
            }
        }

        void Bought(string player, PurchaseCount count)
        {
            counts.Add(player, count);
            gameData.AskNow();
            Raise();
        }

        /// <summary>After the state has an order paid with real money. Returns whether a call waits for it.</summary>
        bool Delivered(string player, string orderId)
        {
            Bought(player, null);
            ReadCounts();
            var (id, purchase) = unfinished.FirstOrDefault(one => one.Value.Unpaid?.Data.Id == orderId);
            if (purchase?.Waiting > 0)
                return true;
            if (purchase != null)
                unfinished.Remove(id);
            return false;
        }

        bool IsUnfinished((string Player, string Order) id, Purchase purchase) =>
            unfinished.TryGetValue(id, out var current) && current == purchase;

        // The same offer may be bought again before the first purchase gets here.
        void Forget((string Player, string Order) id, Purchase purchase)
        {
            if (IsUnfinished(id, purchase))
                unfinished.Remove(id);
        }

        void CatchUpAfter(string code, IOffer offer)
        {
            if (code is ErrorCodes.OfferChanged or ErrorCodes.OfferNotLive)
                gameData.CheckNow();
            if (code == ErrorCodes.InsufficientQuantity)
                _ = state.CatchUpAsync();
            if (offer.Limit != null && code is ErrorCodes.SoldOut or ErrorCodes.InsufficientQuantity)
                counts.ReadAgain();
        }

        internal static bool Unanswered(ToabaException error) =>
            error.Code is ErrorCodes.NetworkError or ErrorCodes.RateLimited or ErrorCodes.OrderPending or ErrorCodes.UnexpectedResponse
            || error.Status >= 500;

        static bool Declined(ToabaException error) =>
            error.Code is ErrorCodes.PaymentPending or ErrorCodes.PaymentExpired or ErrorCodes.PaymentUnavailable
                or ErrorCodes.SoldOut or ErrorCodes.InsufficientQuantity or ErrorCodes.OfferChanged or ErrorCodes.OfferNotLive;

        static object OrderOf(IOffer offer, int quantity) => new
        {
            Offer = offer.Number,
            Quantity = quantity,
            Price = PriceOf(offer.Price),
            Gives = Rows(offer.Gives),
        };

        static object PriceOf(OfferPrice price) =>
            price.IsFree ? new { Type = "free" }
            : price.UsdCents is { } cents ? new { Type = "money", UsdCents = cents }
            : (object)new { Type = "collectibles", Collectibles = Rows(price.Collectibles) };

        static object Rows(Collectibles collectibles) => collectibles.Select(held => new { Collectible = held.Number, held.Quantity });

        sealed class Purchase
        {
            public string Key;
            public long? BoughtBefore;
            public SharedTask Sending;

            /// <summary>Its order and where to pay for it, when it costs real money.</summary>
            public PurchaseAnswer Unpaid;

            /// <summary>How many calls of the game wait for it.</summary>
            public int Waiting;
        }
    }
}
