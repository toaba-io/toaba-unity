namespace Toaba
{
    /// <summary>An instance players buy, implemented by generated game data code.</summary>
    public interface IOffer : IGameDataDocument
    {
        OfferPrice Price { get; }

        /// <summary>What the player gets.</summary>
        Collectibles Gives { get; }

        /// <summary>How many a player can buy; null for no limit.</summary>
        OfferLimit Limit { get; }
    }

    /// <summary>What a player gives up for an offer: nothing, or some collectibles.</summary>
    public sealed class OfferPrice
    {
        readonly Collectibles collectibles;

        OfferPrice(bool isFree, Collectibles collectibles)
        {
            IsFree = isFree;
            this.collectibles = collectibles;
        }

        public bool IsFree { get; }

        internal bool IsSupported => IsFree || collectibles.Count > 0;

        /// <summary>The collectibles the offer costs, empty when it's free.</summary>
        /// <exception cref="ToabaException"><c>price_unsupported</c> when this version can't read the price.</exception>
        public Collectibles Collectibles => IsSupported
            ? collectibles
            : throw new ToabaException(ErrorCodes.PriceUnsupported,
                "The offer's price isn't supported by this version of the Toaba SDK. Update the package.");

        /// <summary>The price the value holds.</summary>
        public static OfferPrice Of(GameDataValue value)
        {
            var price = value.Component() ?? GameDataRow.Empty;
            var type = price.Value("type").Text();
            return new OfferPrice(type == "free", type == "collectibles" ? Collectibles.Of(price.Required("collectibles")) : default);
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

        /// <summary>The limit the value holds, or null when it is absent.</summary>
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

    /// <summary>What an offer's limit is counted per, 0 for a period this version can't read.</summary>
    public enum OfferPeriod
    {
        Ever = 1,
        Day = 2,
        Week = 3,
        Month = 4,
        Campaign = 5,
    }
}
