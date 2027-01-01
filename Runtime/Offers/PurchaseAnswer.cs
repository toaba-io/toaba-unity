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

        /// <summary>Where the player pays; null when there is nothing to pay.</summary>
        public Checkout Checkout;
    }

    [Preserve]
    internal sealed class Checkout
    {
        public string Url;
    }

    [Preserve]
    internal sealed class OrderRow
    {
        public string Id;
        public string State;
        public string Reason;
        public GivenRow[] Gives = Array.Empty<GivenRow>();

        public const string Unpaid = "unpaid";
        public const string Pending = "pending";
        public const string Delivered = "delivered";

        /// <summary>The error that says where an order that isn't delivered stands.</summary>
        public static ToabaException Undelivered(OrderRow order) => order?.State switch
        {
            Unpaid => new ToabaException(ErrorCodes.PaymentPending, "The player hasn't paid yet."),
            "expired" => new ToabaException(ErrorCodes.PaymentExpired, "The order can no longer be paid."),
            // Toaba gives no reason when the player was deleted.
            "refused" => new ToabaException(order.Reason ?? ErrorCodes.NotSignedIn, "The purchase was refused, and nothing was taken."),
            _ => new ToabaException(ErrorCodes.OrderPending, "The purchase isn't finished yet."),
        };
    }

    [Preserve]
    internal sealed class GivenRow
    {
        public long Collectible;
        public long Quantity;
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
