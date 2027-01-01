using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Toaba
{
    // What the signed-in player bought of limited offers: read from Toaba, then kept up to date by each purchase.
    internal sealed class PurchaseCounts
    {
        const string Path = "/v1/offers/players/me";

        readonly PlayersService players;
        readonly Retries retries;
        readonly SharedTask reading;
        (string Player, PurchaseCount[] Rows) read;
        string asked;
        int changes;

        public event Action Changed;

        public PurchaseCounts(PlayersService players, Retries retries)
        {
            this.players = players;
            this.retries = retries;
            reading = new SharedTask(ReadOnceAsync);
        }

        public bool AreLoaded => read.Rows != null && read.Player == players.PlayerId;

        public IEnumerable<DateTimeOffset?> ResetTimes => Rows.Select(row => row.ResetTime);

        PurchaseCount[] Rows => AreLoaded ? read.Rows : Array.Empty<PurchaseCount>();

        /// <param name="campaign">What makes the offer live, or null for one that is always sold.</param>
        public PurchaseCount Of(IOffer offer, GivenInstance campaign, DateTimeOffset now) =>
            Rows.FirstOrDefault(row => row.IsFor(offer, campaign) && !(row.ResetTime <= now));

        public void Add(string player, PurchaseCount bought)
        {
            changes++;
            if (bought != null && read.Rows != null && read.Player == player)
                read.Rows = read.Rows.Where(row => (row.Offer, row.Period) != (bought.Offer, bought.Period)).Append(bought).ToArray();
        }

        public void Read()
        {
            if (asked != players.PlayerId)
                reading.Forget();
            asked = players.PlayerId;
            SharedTask.RunInBackground(() => reading.RunAsync());
        }

        /// <summary>Reads them once more even when a read is under way, which may be from before a change.</summary>
        public void ReadAgain()
        {
            changes++;
            Read();
        }

        async Task ReadOnceAsync()
        {
            var player = players.PlayerId;
            int before;
            PurchaseCount[] rows;
            do
            {
                before = changes;
                rows = await retries.RunAsync(player, SendAsync, OffersService.Unanswered, double.PositiveInfinity);
            } while (before != changes);
            if (player != players.PlayerId)
                return;
            read = (player, rows);
            Events.Raise(Changed);
        }

        async Awaitable<PurchaseCount[]> SendAsync() =>
            (await players.SendAuthorizedAsync("GET", Path, null, CancellationToken.None)).Data<PurchaseCountsRow>().PurchaseCounts;
    }
}
