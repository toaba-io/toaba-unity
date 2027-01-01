using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The players' orders for real money, from when the page to pay opens until the game hears that they are delivered.
    /// They are saved, so a purchase paid while the game was closed is found at the next launch.
    /// </summary>
    internal sealed class UnpaidOrders
    {
        // How long a payment may take to arrive once the player is back.
        const double PaymentSeconds = 10;

        readonly PlayersService players;
        readonly GameDataService gameData;
        readonly StateService state;
        readonly Retries retries;
        readonly SavedValues savedValues;
        readonly Func<string, string, bool> delivered;
        readonly Dictionary<string, SharedTask> following = new Dictionary<string, SharedTask>();
        Action<Collectibles> completed;
        bool wasReady;

        public event Action<Collectibles> Completed
        {
            add
            {
                completed += value;
                FollowAll();
            }
            remove => completed -= value;
        }

        /// <param name="delivered">
        /// Takes the player and the order, and returns whether a call of the game waits for it and tells the game itself.
        /// </param>
        public UnpaidOrders(
            PlayersService players,
            GameDataService gameData,
            StateService state,
            Retries retries,
            SavedValues savedValues,
            Func<string, string, bool> delivered,
            AppLifecycle lifecycle)
        {
            this.players = players;
            this.gameData = gameData;
            this.state = state;
            this.retries = retries;
            this.savedValues = savedValues;
            this.delivered = delivered;
            state.Changed += FollowWhenReady;
            if (lifecycle != null)
                lifecycle.Resumed += FollowAll;
        }

        public void Add(string player, string id) => Save(player, Saved(player).Union(new[] { id }));

        public void Remove(string player, string id)
        {
            if (Saved(player).Contains(id))
                Save(player, Saved(player).Where(other => other != id));
        }

        /// <summary>Returns once the order is paid and the state has its contents. Calls for one order share the wait.</summary>
        /// <exception cref="ToabaException"><c>payment_pending</c>: the player came back without paying.</exception>
        public Task FollowAsync(string player, string id)
        {
            if (!following.TryGetValue(id, out var follow))
                following[id] = follow = new SharedTask(() => FollowOnceAsync(player, id));
            return follow.RunAsync();
        }

        /// <summary>Follows the saved orders once the player, the game data and the state are there.</summary>
        public void FollowWhenReady()
        {
            if (IsReady && !wasReady)
                FollowAll();
            wasReady = IsReady;
        }

        bool IsReady => players.IsSignedIn && gameData.Current != null && state.IsLoaded;

        void FollowAll()
        {
            if (completed == null || !IsReady)
                return;
            var player = players.PlayerId;
            foreach (var id in Saved(player))
                SharedTask.RunInBackground(() => FollowAsync(player, id));
        }

        async Task FollowOnceAsync(string player, string id)
        {
            try
            {
                var paid = await PaidAsync(player, id);
                var order = await retries.RunAsync(
                    player, () => DeliveredAsync(player, paid), OffersService.Unanswered, Retries.CallSeconds);
                var toldByCall = delivered(player, id);
                Tell(player, order, toldByCall);
            }
            catch (ToabaException error) when (error.Code is ErrorCodes.PaymentExpired or ErrorCodes.NotFound)
            {
                Remove(player, id);
                throw;
            }
            finally
            {
                following.Remove(id);
            }
        }

        // An order is saved until the game hears of it, and it hears once.
        void Tell(string player, OrderRow order, bool toldByCall)
        {
            if (!toldByCall && completed == null || !Saved(player).Contains(order.Id))
                return;
            Remove(player, order.Id);
            if (!toldByCall)
                Events.Raise(completed, gameData.Current.Collectibles(order.Gives));
        }

        /// <summary>Waits while the player is away, and up to <see cref="PaymentSeconds"/> after each return.</summary>
        async Task<OrderRow> PaidAsync(string player, string id)
        {
            while (true)
            {
                var returns = retries.Returns;
                try
                {
                    return await retries.RunAsync(player, () => ReadPaidAsync(id), Unpaid, PaymentSeconds);
                }
                catch (ToabaException error) when (Unpaid(error) && retries.Returns != returns)
                {
                }
            }
        }

        async Awaitable<OrderRow> ReadPaidAsync(string id)
        {
            var order = await ReadAsync(id);
            return order.State == OrderRow.Unpaid ? throw OrderRow.Undelivered(order) : order;
        }

        async Awaitable<OrderRow> DeliveredAsync(string player, OrderRow paid)
        {
            var order = paid.State == OrderRow.Pending ? await ReadAsync(paid.Id) : paid;
            if (order.State != OrderRow.Delivered)
                throw OrderRow.Undelivered(order);
            await state.ChangedAsync(player, null);
            return order;
        }

        async Awaitable<OrderRow> ReadAsync(string id) =>
            (await players.SendAuthorizedAsync("GET", $"{OffersService.Path}/{id}", null, CancellationToken.None)).Data<OrderRow>();

        static bool Unpaid(ToabaException error) => error.Code == ErrorCodes.PaymentPending || OffersService.Unanswered(error);

        IReadOnlyList<string> Saved(string player) => savedValues.Load<List<string>>(SavedKey(player)) ?? new List<string>();

        void Save(string player, IEnumerable<string> ids) => savedValues.Save(SavedKey(player), ids.ToList());

        static string SavedKey(string player) => player + ".orders";
    }
}
