using System;
using UnityEngine.Scripting;

namespace Toaba
{
    [Preserve]
    internal sealed class PurchaseAnswer
    {
        public OrderRow Data;
        public ChangedState PlayerState;
        public PurchaseCount PurchaseCount;
    }

    [Preserve]
    internal sealed class OrderRow
    {
        public string State;
        public string Reason;
    }

    [Preserve]
    internal sealed class PurchaseCountsRow
    {
        public PurchaseCount[] PurchaseCounts = Array.Empty<PurchaseCount>();
    }

    [Preserve]
    internal sealed class PurchaseCount
    {
        public long Offer;

        /// <summary>Such as <c>ever</c>, <c>day:2027-01-01</c> or <c>campaign:run_1</c>.</summary>
        public string Period;

        public int Count;
        public DateTimeOffset? ResetTime;

        /// <summary>Whether it counts towards the offer's limit, in the campaign the offer is live in, if any.</summary>
        public bool IsFor(IOffer offer, GivenInstance campaign) =>
            Offer == offer.Number && (offer.Limit.Per == OfferPeriod.Campaign
                ? Period == (campaign == null ? "ever" : "campaign:" + campaign.Period)
                : Period.Split(':')[0] == offer.Limit.Per.ToString().ToLowerInvariant());
    }
}
