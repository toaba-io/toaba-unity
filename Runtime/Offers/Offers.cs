using System;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// Buys offers for the signed-in player. Load <see cref="GameData"/> and <see cref="State"/> first.
    /// </summary>
    public static class Offers
    {
        static OffersService Service => ToabaClient.Shared.Offers;

        /// <summary>Raised when the <see cref="Status"/> of an offer may have changed.</summary>
        public static event Action Changed
        {
            add => Service.Changed += value;
            remove => Service.Changed -= value;
        }

        /// <summary>
        /// Raised with what the player got when they paid after <see cref="BuyAsync"/> stopped waiting, such as after
        /// <c>payment_pending</c> or while the game was closed. Subscribe at launch: each purchase is told once, when
        /// <see cref="State"/> has its contents.
        /// </summary>
        public static event Action<Collectibles> Completed
        {
            add => Service.Completed += value;
            remove => Service.Completed -= value;
        }

        /// <summary>The offer's price in real money as text to show, such as <c>$4.99</c>; null for any other price.</summary>
        public static string PriceText(IOffer offer) =>
            offer.Price.Usd?.ToString("$#,0.00", CultureInfo.InvariantCulture);

        /// <summary>Whether the player can buy the offer now, and how many more. Makes no request.</summary>
        public static OfferStatus Status(IOffer offer) => Service.Status(offer);

        /// <summary>
        /// Buys the offer at the price the game shows, and returns once a loaded <see cref="State"/> has it. The
        /// player pays once: without an answer the SDK sends the same order again, for up to about two minutes in
        /// the foreground. A call for the same offer and quantity meanwhile joins it. Cancelling only stops the
        /// waiting. For real money it opens the page to pay in the browser, and waits while the player is there.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantity"/> is below 1, or above 1 for real money.</exception>
        /// <exception cref="ToabaException">
        /// <c>sold_out</c>, <c>insufficient_quantity</c>, <c>offer_changed</c> or <c>offer_not_live</c>: nothing
        /// was bought. After the last two, call <see cref="GameData.UpdateAsync"/>.
        /// <c>payment_pending</c>: the player came back without paying. If they still pay, <see cref="Completed"/> tells.
        /// <c>payment_expired</c>: the order can no longer be paid. <c>payment_unavailable</c>: real money isn't taken on
        /// the player's channel.
        /// <c>price_unsupported</c>: this version of the SDK can't read the price.
        /// <c>not_signed_in</c>: no player is signed in.
        /// <c>network_error</c>: no answer arrived, and the player may still get the offer. Calling again
        /// continues the purchase.
        /// </exception>
        public static Awaitable BuyAsync(IOffer offer, int quantity = 1, CancellationToken cancellation = default) =>
            Service.BuyAsync(offer, quantity, cancellation);
    }
}
