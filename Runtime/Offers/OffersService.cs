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
        const string Path = "/v1/offers/players/me/orders";

        readonly PlayersService players;
        readonly ClockService clock;
        readonly GameDataService gameData;
        readonly StateService state;
        readonly Retries retries;
        readonly PurchaseCounts counts;
        readonly Dictionary<(string Player, string Order), (SharedTask Sending, long? BoughtBefore)> unfinished =
            new Dictionary<(string, string), (SharedTask, long?)>();
        DateTimeOffset? nextChange;

        public event Action Changed;

        internal OffersService(
            PlayersService players, ClockService clock, GameDataService gameData, StateService state, Retries retries, AppLifecycle lifecycle)
        {
            this.players = players;
            this.clock = clock;
            this.gameData = gameData;
            this.state = state;
            this.retries = retries;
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
            cancellation.ThrowIfCancellationRequested();
            var order = Json.Serialize(OrderOf(offer, quantity));
            var id = (await players.SignedInPlayerAsync(), order);
            var bought = state.IsLoaded ? state.Snapshot.Bought(offer) : (long?)null;
            if (!unfinished.TryGetValue(id, out var purchase) || !purchase.Sending.Running && bought > purchase.BoughtBefore)
            {
                var key = Guid.NewGuid().ToString();
                unfinished[id] = purchase = (new SharedTask(() => FinishAsync(id, key, offer)), bought);
            }
            await purchase.Sending.RunAsync(cancellation);
        }

        internal void GameDataUsed()
        {
            if (!counts.AreLoaded)
                ReadCounts();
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

        async Task FinishAsync((string Player, string Order) id, string key, IOffer offer)
        {
            try
            {
                var answer = await retries.RunAsync(id.Player, () => SendAsync(id.Player, id.Order, key), Unanswered, Retries.CallSeconds);
                unfinished.Remove(id);
                counts.Add(id.Player, answer.PurchaseCount);
                if (gameData.Current?.Given(offer.Number) != null)
                    gameData.AskNow();
                Raise();
            }
            catch (ToabaException error) when (Unanswered(error))
            {
                if (offer.Limit != null)
                    counts.ReadAgain();
                throw new ToabaException(ErrorCodes.NetworkError, $"The purchase got no answer ({error.Code}: {error.Message}).");
            }
            catch (ToabaException error) when (Declined(error))
            {
                unfinished.Remove(id);
                CatchUpAfter(error.Code, offer);
                throw;
            }
        }

        async Awaitable<PurchaseAnswer> SendAsync(string player, string order, string key)
        {
            var answer = (await players.SendAuthorizedAsync(
                "POST", Path, new JRaw(order), CancellationToken.None,
                new RequestOptions { Headers = new Dictionary<string, string> { ["Idempotency-Key"] = key } })).Body<PurchaseAnswer>();
            switch (answer?.Data?.State)
            {
                case "delivered":
                    await state.ChangedAsync(player, answer.PlayerState);
                    return answer;
                case "refused":
                    // Toaba gives no reason when the player was deleted.
                    throw new ToabaException(answer.Data.Reason ?? ErrorCodes.NotSignedIn, "The purchase was refused, and nothing was taken.");
                default:
                    throw new ToabaException(ErrorCodes.OrderPending, "The purchase isn't finished yet.");
            }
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
            error.Code is ErrorCodes.SoldOut or ErrorCodes.InsufficientQuantity or ErrorCodes.OfferChanged or ErrorCodes.OfferNotLive;

        static object OrderOf(IOffer offer, int quantity) => new
        {
            Offer = offer.Number,
            Quantity = quantity,
            Price = offer.Price.IsFree ? (object)new { Type = "free" } : new { Type = "collectibles", Collectibles = Rows(offer.Price.Collectibles) },
            Gives = Rows(offer.Gives),
        };

        static object Rows(Collectibles collectibles) => collectibles.Select(held => new { Collectible = held.Number, held.Quantity });
    }
}
