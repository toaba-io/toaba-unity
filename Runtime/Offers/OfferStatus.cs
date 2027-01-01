using System;

namespace Toaba
{
    /// <summary>Whether the player can buy an offer.</summary>
    public readonly struct OfferStatus
    {
        internal OfferStatus(OfferReason reason, int? left = null, DateTimeOffset? resetTime = null)
        {
            Reason = reason;
            Left = left;
            ResetTime = resetTime;
        }

        public bool CanBuy => Reason == OfferReason.None;

        /// <summary>Why the player can't buy it; <see cref="OfferReason.None"/> when they can.</summary>
        public OfferReason Reason { get; }

        /// <summary>How many more the player can buy; null without a limit or while unknown.</summary>
        public int? Left { get; }

        /// <summary>When the limit starts over; null when it never does or the player bought none.</summary>
        public DateTimeOffset? ResetTime { get; }
    }

    public enum OfferReason
    {
        None,

        /// <summary>
        /// <see cref="State"/> or the player's purchase counts aren't loaded yet. <see cref="Offers.Changed"/> tells
        /// when they are.
        /// </summary>
        NotLoaded,

        /// <summary>Its campaign is over, or the game data in use doesn't have it.</summary>
        NotLive,

        /// <summary>This version of the SDK can't read its price.</summary>
        PriceUnsupported,

        SoldOut,

        /// <summary>The player has too few of the collectibles it costs.</summary>
        NotEnough,
    }
}
