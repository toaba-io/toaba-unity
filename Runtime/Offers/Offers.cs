using System;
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

        /// <summary>Whether the player can buy the offer now, and how many more. Makes no request.</summary>
        public static OfferStatus Status(IOffer offer) => Service.Status(offer);

        /// <summary>
        /// Buys the offer at the price the game shows, and returns once a loaded <see cref="State"/> has it. The
        /// player pays once: without an answer the SDK sends the same order again, for up to about two minutes in
        /// the foreground. A call for the same offer and quantity meanwhile joins it. Cancelling only stops the
        /// waiting.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantity"/> is below 1.</exception>
        /// <exception cref="ToabaException">
        /// <c>sold_out</c>, <c>insufficient_quantity</c>, <c>offer_changed</c> or <c>offer_not_live</c>: nothing
        /// was bought. After the last two, call <see cref="GameData.UpdateAsync"/>.
        /// <c>price_unsupported</c>: this version of the SDK can't read the price.
        /// <c>not_signed_in</c>: no player is signed in.
        /// <c>network_error</c>: no answer arrived, and the player may still get the offer. Calling again
        /// continues the purchase.
        /// </exception>
        public static Awaitable BuyAsync(IOffer offer, int quantity = 1, CancellationToken cancellation = default) =>
            Service.BuyAsync(offer, quantity, cancellation);
    }
}
