namespace Toaba
{
    /// <summary>An offer players buy. Generated game data code implements it.</summary>
    public interface IOffer : IGameDataDocument
    {
        OfferPrice Price { get; }

        /// <summary>What the player gets.</summary>
        Collectibles Gives { get; }

        /// <summary>How many a player can buy; null for no limit.</summary>
        OfferLimit Limit { get; }
    }

    /// <summary>What an offer costs: nothing, some collectibles or real money.</summary>
    public sealed class OfferPrice
    {
        readonly Collectibles collectibles;

        OfferPrice(bool isFree, Collectibles collectibles, long? usdCents)
        {
            IsFree = isFree;
            UsdCents = usdCents;
            this.collectibles = collectibles;
        }

        public bool IsFree { get; }

        /// <summary>
        /// The price in US dollars; null when the offer isn't sold for real money. <see cref="Offers.PriceText"/> has the
        /// text to show.
        /// </summary>
        public decimal? Usd => UsdCents / 100m;

        internal long? UsdCents { get; }

        internal bool IsSupported => IsFree || collectibles.Count > 0 || UsdCents != null;

        /// <summary>The collectibles it costs; empty when it's free or sold for real money.</summary>
        /// <exception cref="ToabaException"><c>price_unsupported</c> when this version of the SDK can't read the price.</exception>
        public Collectibles Collectibles => IsSupported
            ? collectibles
            : throw new ToabaException(ErrorCodes.PriceUnsupported,
                "The offer's price isn't supported by this version of the Toaba SDK. Update the package.");

        /// <summary>Reads a price, for generated game data code.</summary>
        public static OfferPrice Of(GameDataValue value)
        {
            var price = value.Component() ?? GameDataRow.Empty;
            var type = price.Value("type").Text();
            return new OfferPrice(
                type == "free",
                type == "collectibles" ? Collectibles.Of(price.Required("collectibles")) : default,
                type == "money" ? price.Required("usd_cents").Integer() : null);
        }
    }

    /// <summary>How many of an offer a player can buy.</summary>
    public sealed class OfferLimit
    {
        OfferLimit(int count, OfferPeriod per)
        {
            Count = count;
            Per = per;
        }

        public int Count { get; }

        public OfferPeriod Per { get; }

        /// <summary>Reads a limit, for generated game data code; null when there is none.</summary>
        public static OfferLimit Of(GameDataValue value) => value.Component() is { } limit
            ? new OfferLimit(limit.Required("count").Integer() ?? 0, Period(limit.Required("per").Text()))
            : null;

        static OfferPeriod Period(string per) => per switch
        {
            "ever" => OfferPeriod.Ever,
            "day" => OfferPeriod.Day,
            "week" => OfferPeriod.Week,
            "month" => OfferPeriod.Month,
            "campaign" => OfferPeriod.Campaign,
            _ => default,
        };
    }

    /// <summary>What an offer's limit counts over; 0 when this version of the SDK can't read it.</summary>
    public enum OfferPeriod
    {
        Ever = 1,
        Day = 2,
        Week = 3,
        Month = 4,
        Campaign = 5,
    }
}
