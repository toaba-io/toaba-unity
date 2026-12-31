// Written by hand as generated game data code is, for template 2 (Hero, keyed by k3x9ab2f),
// the component Stats, the value set Rarity, the singleton template 4 (Settings), the collectible
// templates 6 (Currency) and 7 (Shard), and the offer template 10 (GemPack).
// Register_ has no RuntimeInitializeOnLoadMethod: tests register it themselves.
namespace Toaba.Tests.GameDefinitions
{
    public enum Rarity
    {
        Common = 1,
        Rare = 2,
    }

    public sealed partial record Stats : global::Toaba.GameDataComponent
    {
        public int Hp { get; private set; }

        public Stats()
        {
        }

        Stats(global::Toaba.GameDataRow row)
        {
            Hp = row.Required("b5n4m3q2").Integer() ?? 0;
        }

        internal static Stats Read(global::Toaba.GameDataRow row) => row is null ? null : new Stats(row);
    }

    public sealed partial class Hero : global::Toaba.GameDataDocument
    {
        public string Key { get; private set; }
        public string Title { get; private set; }
        public int Attack { get; private set; }
        public Rarity Rarity { get; private set; }
        public Rarity Tier { get; private set; }
        public global::Toaba.Ref<Hero> Rival { get; private set; }
        public Stats Stats { get; private set; }
        public Stats Bonus { get; private set; }
        public global::System.TimeSpan Cooldown { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::Toaba.Ref<Hero>> Friends { get; private set; }
        public global::Toaba.PlayerCounter Wins => new global::Toaba.PlayerCounter(31, Number);

        internal static Hero Read(global::Toaba.GameDataRow row) => new Hero
        {
            Key = row.Required("k3x9ab2f").Text() ?? "",
            Title = row.Value("t7y6u5i4").Text(),
            Attack = row.Value("q2w3e4r5").Integer() ?? 10,
            Rarity = global::Toaba.Tests.GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("p0q7m1zt").Choice()),
            Tier = global::Toaba.Tests.GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("e3r4t5y6").Choice(), global::Toaba.Tests.GameDefinitions.Rarity.Common),
            Rival = global::Toaba.Ref<Hero>.Of(row.Value("w8e2r5ty")),
            Stats = global::Toaba.Tests.GameDefinitions.Stats.Read(row.Required("z9x8c7v6").Component() ?? global::Toaba.GameDataRow.Empty),
            Bonus = global::Toaba.Tests.GameDefinitions.Stats.Read(row.Value("g7h8j9k0").Component()),
            Cooldown = row.Value("m5n6b7v8").Duration() ?? global::System.TimeSpan.FromSeconds(30),
            Friends = global::Toaba.GameDataList.Of(row.Value("a1s2d3f4").List(), v => global::Toaba.Ref<Hero>.Of(v)),
        };
    }

    public sealed partial class Settings : global::Toaba.GameDataSingleton
    {
        public int MaxLevel { get; private set; }
        public global::Toaba.Ref<Hero> Starter { get; private set; }
        public global::Toaba.Collectibles Reward { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::Toaba.Collectibles> Loot { get; private set; }
        public global::Toaba.PlayerCounter DailyPulls => new global::Toaba.PlayerCounter(32, 0);

        internal static Settings Read(global::Toaba.GameDataRow row) => new Settings
        {
            MaxLevel = row.Value("n1n2n3n4").Integer() ?? 50,
            Starter = global::Toaba.Ref<Hero>.Of(row.Value("s5s6s7s8")),
            Reward = global::Toaba.Collectibles.Of(row.Value("r1r2r3r4")),
            Loot = global::Toaba.GameDataList.Of(row.Value("l1l2l3l4").List(), v => global::Toaba.Collectibles.Of(v)),
        };
    }

    public sealed partial class Currency : global::Toaba.GameDataDocument, global::Toaba.ICollectible
    {
        public global::Toaba.PlayerCounter BoughtToday => new global::Toaba.PlayerCounter(33, Number);

        internal static Currency Read(global::Toaba.GameDataRow row) => new Currency();
    }

    public sealed partial class Shard : global::Toaba.GameDataDocument, global::Toaba.ICollectible
    {
        internal static Shard Read(global::Toaba.GameDataRow row) => new Shard();
    }

    public sealed partial class GemPack : global::Toaba.GameDataDocument, global::Toaba.IOffer
    {
        public string Key { get; private set; }
        public global::Toaba.OfferPrice Price { get; private set; }
        public global::Toaba.Collectibles Gives { get; private set; }
        public global::Toaba.OfferLimit Limit { get; private set; }

        internal static GemPack Read(global::Toaba.GameDataRow row) => new GemPack
        {
            Key = row.Required("k1e2y3g4").Text() ?? "",
            Price = global::Toaba.OfferPrice.Of(row.Required("price")),
            Gives = global::Toaba.Collectibles.Of(row.Required("gives")),
            Limit = global::Toaba.OfferLimit.Of(row.Value("limit")),
        };
    }

    internal static class GameDataSchema_
    {
        internal static void Register_(string bookmark = "staging", string definitionsSha256 = "") => global::Toaba.GameDataSchema.Register(
            bookmark, definitionsSha256, 1,
            global::Toaba.GameDataType.Document<Hero>(2, "Hero", global::Toaba.Tests.GameDefinitions.Hero.Read, key: "k3x9ab2f"),
            global::Toaba.GameDataType.Singleton<Settings>(4, "Settings", global::Toaba.Tests.GameDefinitions.Settings.Read),
            global::Toaba.GameDataType.Document<Currency>(6, "Currency", global::Toaba.Tests.GameDefinitions.Currency.Read),
            global::Toaba.GameDataType.Document<Shard>(7, "Shard", global::Toaba.Tests.GameDefinitions.Shard.Read),
            global::Toaba.GameDataType.Offer<GemPack>(10, "GemPack", global::Toaba.Tests.GameDefinitions.GemPack.Read, bought: 19, limitCount: 20, key: "k1e2y3g4"));

        internal static Rarity Rarity_Of(string id, Rarity absent = default) => id switch
        {
            null => absent,
            "c0mm0n01" => global::Toaba.Tests.GameDefinitions.Rarity.Common,
            "r4r3r4r3" => global::Toaba.Tests.GameDefinitions.Rarity.Rare,
            _ => default,
        };
    }
}
