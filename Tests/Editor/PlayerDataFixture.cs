// The generated code Toaba.Functions is tested with, as Unity compiles it, written by hand:
// the player data templates 31 (OwnedUnit), 32 (Preferences) and 33 (Everything), with the game
// data templates 2 (Hero), 3 (Unit), 4 (Settings), 7 (Marker), 8 (Currency) and 9 (Shard).
// Register_ has no RuntimeInitializeOnLoadMethod: tests register it themselves.
namespace GameDefinitions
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

    public sealed partial record Gear : global::Toaba.GameDataComponent
    {
        public global::Toaba.Ref<Unit> Unit { get; private set; }
        public Rarity Rarity { get; private set; }
        public Stats Stats { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<int> Levels { get; private set; }
        public int Write_ { get; private set; }
        public global::Toaba.Collectibles Cost { get; private set; }

        public Gear()
        {
            Stats = new Stats();
            Levels = global::System.Array.Empty<int>();
        }

        Gear(global::Toaba.GameDataRow row)
        {
            Unit = global::Toaba.Ref<Unit>.Of(row.Value("g1u2n3i4"));
            Rarity = global::GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("g1r2a3r4").Choice());
            Stats = global::GameDefinitions.Stats.Read(row.Required("g1s2t3a4").Component() ?? global::Toaba.GameDataRow.Empty);
            Write_ = row.Required("g1w2r3t4").Integer() ?? 0;
            Cost = global::Toaba.Collectibles.Of(row.Value("g1c2o3s4"));
            Levels = global::Toaba.GameDataList.Of(row.Required("g1l2v3l4").List(), v => v.Integer() ?? 0);
        }

        internal static Gear Read(global::Toaba.GameDataRow row) => row is null ? null : new Gear(row);
    }

    public sealed partial class Hero : global::Toaba.GameDataDocument
    {
        public string Key { get; private set; }
        public string Title { get; private set; }
        public string Write { get; private set; }
        public int Attack { get; private set; }
        public double? Speed { get; private set; }
        public bool Playable { get; private set; }
        public Rarity Rarity { get; private set; }
        public Rarity Tier { get; private set; }
        public global::Toaba.Ref<Hero> Rival { get; private set; }
        public Stats Stats { get; private set; }
        public Stats Bonus { get; private set; }
        public global::System.DateTime? Born { get; private set; }
        public global::System.TimeSpan Cooldown { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::Toaba.Ref<Hero>> Friends { get; private set; }

        internal static Hero Read(global::Toaba.GameDataRow row) => new Hero
        {
            Key = row.Required("k3x9ab2f").Text() ?? "",
            Title = row.Value("t7y6u5i4").Text(),
            Write = row.Value("w9r8i7t6").Text(),
            Attack = row.Value("q2w3e4r5").Integer() ?? 10,
            Speed = row.Value("s1d2f3g4").Decimal(),
            Playable = row.Value("y4u5i6o7").Boolean() ?? true,
            Rarity = global::GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("p0q7m1zt").Choice()),
            Tier = global::GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("e3r4t5y6").Choice(), global::GameDefinitions.Rarity.Common),
            Rival = global::Toaba.Ref<Hero>.Of(row.Value("w8e2r5ty")),
            Stats = global::GameDefinitions.Stats.Read(row.Required("z9x8c7v6").Component() ?? global::Toaba.GameDataRow.Empty),
            Bonus = global::GameDefinitions.Stats.Read(row.Value("g7h8j9k0").Component()),
            Born = row.Value("h1j2k3l4").Time(),
            Cooldown = row.Value("m5n6b7v8").Duration() ?? global::System.TimeSpan.FromSeconds(30),
            Friends = global::Toaba.GameDataList.Of(row.Value("a1s2d3f4").List(), v => global::Toaba.Ref<Hero>.Of(v)),
        };
    }

    public sealed partial class Unit : global::Toaba.GameDataDocument
    {
        internal static Unit Read(global::Toaba.GameDataRow row) => new Unit();
    }

    public sealed partial class Settings : global::Toaba.GameDataSingleton
    {
        public string GameName { get; private set; }
        public global::Toaba.Collectibles Reward { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<int> Levels { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<Stats> Boosts { get; private set; }

        internal static Settings Read(global::Toaba.GameDataRow row) => new Settings
        {
            GameName = row.Required("n1a2m3e4").Text() ?? "",
            Reward = global::Toaba.Collectibles.Of(row.Required("r1e2w3d4")),
            Levels = global::Toaba.GameDataList.Of(row.Required("l1v2l3s4").List(), v => v.Integer() ?? 0),
            Boosts = global::Toaba.GameDataList.Of(row.Value("b5o6n7u8").List(), v => global::GameDefinitions.Stats.Read(v.Component() ?? global::Toaba.GameDataRow.Empty)),
        };
    }

    public sealed partial class Marker : global::Toaba.GameDataDocument
    {
        internal static Marker Read(global::Toaba.GameDataRow row) => new Marker();
    }

    public sealed partial class Currency : global::Toaba.GameDataDocument, global::Toaba.ICollectible
    {
        public string Icon { get; private set; }
        public global::Toaba.PlayerCounter BoughtToday => new global::Toaba.PlayerCounter(11, Number);

        internal static Currency Read(global::Toaba.GameDataRow row) => new Currency
        {
            Icon = row.Value("i1c2o3n4").Text(),
        };
    }

    public sealed partial class Shard : global::Toaba.GameDataDocument, global::Toaba.ICollectible
    {
        internal static Shard Read(global::Toaba.GameDataRow row) => new Shard();
    }

    public sealed partial class OwnedUnit : global::Toaba.PlayerRecord
    {
        public global::Toaba.Ref<Unit> Unit { get; private set; }
        public int Level { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<Stats> Boosts { get; private set; }
        public Gear Gear { get; private set; }
        public string Key_ { get; private set; }

        public OwnedUnit()
        {
            Level = 1;
            Boosts = new global::System.Collections.Generic.List<Stats>();
        }

        OwnedUnit(global::Toaba.GameDataRow row)
        {
            Unit = global::Toaba.Ref<Unit>.Of(row.Required("u4n1t0id"));
            Level = row.Value("l3v3l0id").Integer() ?? 1;
            Gear = global::GameDefinitions.Gear.Read(row.Value("g3a4r0id").Component());
            Key_ = row.Value("k3y0p4id").Text();
            Boosts = global::Toaba.GameDataList.Of(row.Value("b0o5t0id").List(), v => global::GameDefinitions.Stats.Read(v.Component() ?? global::Toaba.GameDataRow.Empty));
        }

        internal static OwnedUnit Read(global::Toaba.GameDataRow row) => new OwnedUnit(row);
    }

    public sealed partial class Preferences : global::Toaba.PlayerSingleton
    {
        public static global::Toaba.PlayerCounter FreeToday => new global::Toaba.PlayerCounter(14, 0);
        public static global::Toaba.PlayerCounter Level => new global::Toaba.PlayerCounter(17, 0);

        public bool Music { get; private set; }
        public string Language { get; private set; }
        public Gear Gear { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<string> Tags { get; private set; }
        public global::System.DateTime? UpdateTime_ { get; private set; }

        public Preferences()
        {
            Music = true;
            Language = "en";
            Tags = new global::System.Collections.Generic.List<string>();
        }

        Preferences(global::Toaba.GameDataRow row)
        {
            Music = row.Value("m0u5i0id").Boolean() ?? true;
            Language = row.Value("l4n6u0id").Text() ?? "en";
            Gear = global::GameDefinitions.Gear.Read(row.Value("p1g2e3a4").Component());
            UpdateTime_ = row.Value("u9p8d7t6").Time();
            Tags = global::Toaba.GameDataList.Of(row.Required("p1t2a3g4").List(), v => v.Text() ?? "");
        }

        internal static Preferences Read(global::Toaba.GameDataRow row) => new Preferences(row);
    }

    public sealed partial class Everything : global::Toaba.PlayerRecord
    {
        public string Name { get; private set; }
        public int Count { get; private set; }
        public double Weight { get; private set; }
        public bool Active { get; private set; }
        public global::System.DateTime At { get; private set; }
        public global::System.TimeSpan Wait { get; private set; }
        public Rarity Rarity { get; private set; }
        public string Note { get; private set; }
        public int? Extra { get; private set; }
        public double? Speed { get; private set; }
        public global::System.DateTime? Born { get; private set; }
        public double Factor { get; private set; }
        public global::System.DateTime Since { get; private set; }
        public global::System.TimeSpan Cooldown { get; private set; }
        public Rarity Tier { get; private set; }
        public global::Toaba.Ref<Unit> Unit { get; private set; }
        public global::Toaba.Collectibles Reward { get; private set; }
        public Stats Bonus { get; private set; }
        public Stats Stats { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<string> Names { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<int> Counts { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<double> Weights { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<bool> Flags { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::System.DateTime> Times { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::System.TimeSpan> Durations { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<Rarity> Rarities { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::Toaba.Ref<Unit>> Units { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<global::Toaba.Collectibles> Rewards { get; private set; }
        public global::System.Collections.Generic.IReadOnlyList<Gear> Gears { get; private set; }

        public Everything()
        {
            Name = "";
            Factor = 1.5;
            Since = new global::System.DateTime(2026, 1, 1, 0, 0, 0, global::System.DateTimeKind.Utc);
            Cooldown = global::System.TimeSpan.FromSeconds(30);
            Tier = global::GameDefinitions.Rarity.Common;
            Stats = new Stats();
            Names = new global::System.Collections.Generic.List<string>();
            Counts = new global::System.Collections.Generic.List<int>();
            Weights = new global::System.Collections.Generic.List<double>();
            Flags = new global::System.Collections.Generic.List<bool>();
            Times = new global::System.Collections.Generic.List<global::System.DateTime>();
            Durations = new global::System.Collections.Generic.List<global::System.TimeSpan>();
            Rarities = new global::System.Collections.Generic.List<Rarity>();
            Units = new global::System.Collections.Generic.List<global::Toaba.Ref<Unit>>();
            Rewards = new global::System.Collections.Generic.List<global::Toaba.Collectibles>();
            Gears = new global::System.Collections.Generic.List<Gear>();
        }

        Everything(global::Toaba.GameDataRow row)
        {
            Name = row.Required("n1a2m3e4").Text() ?? "";
            Count = row.Required("c1o2u3n4").Integer() ?? 0;
            Weight = row.Required("w1e2i3g4").Decimal() ?? 0.0;
            Active = row.Required("a1c2t3i4").Boolean() ?? false;
            At = row.Required("a1t2t3i4").Time() ?? default;
            Wait = row.Required("w1a2i3t4").Duration() ?? default;
            Rarity = global::GameDefinitions.GameDataSchema_.Rarity_Of(row.Required("r1a2r3i4").Choice());
            Note = row.Value("n1o2t3e4").Text();
            Extra = row.Value("e1x2t3r4").Integer();
            Speed = row.Value("s1p2e3e4").Decimal();
            Born = row.Value("b1o2r3n4").Time();
            Factor = row.Value("f1a2c3t4").Decimal() ?? 1.5;
            Since = row.Value("s1i2n3c4").Time() ?? new global::System.DateTime(2026, 1, 1, 0, 0, 0, global::System.DateTimeKind.Utc);
            Cooldown = row.Value("c1o2o3l4").Duration() ?? global::System.TimeSpan.FromSeconds(30);
            Tier = global::GameDefinitions.GameDataSchema_.Rarity_Of(row.Value("t1i2e3r4").Choice(), global::GameDefinitions.Rarity.Common);
            Unit = global::Toaba.Ref<Unit>.Of(row.Value("u1n2i3t4"));
            Reward = global::Toaba.Collectibles.Of(row.Required("r1e2w3a4"));
            Bonus = global::GameDefinitions.Stats.Read(row.Value("b1o2n3u4").Component());
            Stats = global::GameDefinitions.Stats.Read(row.Required("s1t2a3t4").Component() ?? global::Toaba.GameDataRow.Empty);
            Names = global::Toaba.GameDataList.Of(row.Value("l1t2x3t4").List(), v => v.Text() ?? "");
            Counts = global::Toaba.GameDataList.Of(row.Required("l1i2n3t4").List(), v => v.Integer() ?? 0);
            Weights = global::Toaba.GameDataList.Of(row.Value("l1d2e3c4").List(), v => v.Decimal() ?? 0.0);
            Flags = global::Toaba.GameDataList.Of(row.Value("l1b2o3o4").List(), v => v.Boolean() ?? false);
            Times = global::Toaba.GameDataList.Of(row.Value("l1t2i3m4").List(), v => v.Time() ?? default);
            Durations = global::Toaba.GameDataList.Of(row.Value("l1d2u3r4").List(), v => v.Duration() ?? default);
            Rarities = global::Toaba.GameDataList.Of(row.Value("l1c2h3o4").List(), v => global::GameDefinitions.GameDataSchema_.Rarity_Of(v.Choice()));
            Units = global::Toaba.GameDataList.Of(row.Value("l1r2e3f4").List(), v => global::Toaba.Ref<Unit>.Of(v));
            Rewards = global::Toaba.GameDataList.Of(row.Value("l1o2w3n4").List(), v => global::Toaba.Collectibles.Of(v));
            Gears = global::Toaba.GameDataList.Of(row.Value("l1g2e3a4").List(), v => global::GameDefinitions.Gear.Read(v.Component() ?? global::Toaba.GameDataRow.Empty));
        }

        internal static Everything Read(global::Toaba.GameDataRow row) => new Everything(row);
    }

    internal static class GameDataSchema_
    {
        internal static void Register_() => global::Toaba.GameDataSchema.Register(
            "production", "2f5b411845cd17e548299be25df8f9ffff0858b16f6b002fce93d96b4990aec3", 1,
            global::Toaba.GameDataType.Document<Hero>(2, "Hero", global::GameDefinitions.Hero.Read, key: "k3x9ab2f"),
            global::Toaba.GameDataType.Document<Unit>(3, "Unit", global::GameDefinitions.Unit.Read),
            global::Toaba.GameDataType.Singleton<Settings>(4, "Settings", global::GameDefinitions.Settings.Read),
            global::Toaba.GameDataType.Document<Marker>(7, "Marker", global::GameDefinitions.Marker.Read),
            global::Toaba.GameDataType.Document<Currency>(8, "Currency", global::GameDefinitions.Currency.Read),
            global::Toaba.GameDataType.Document<Shard>(9, "Shard", global::GameDefinitions.Shard.Read),
            global::Toaba.GameDataType.Record<OwnedUnit>(31, "OwnedUnit", global::GameDefinitions.OwnedUnit.Read),
            global::Toaba.GameDataType.Record<Preferences>(32, "Preferences", global::GameDefinitions.Preferences.Read),
            global::Toaba.GameDataType.Record<Everything>(33, "Everything", global::GameDefinitions.Everything.Read));

        internal static Rarity Rarity_Of(string id, Rarity absent = default) => id switch
        {
            null => absent,
            "c0mm0n01" => global::GameDefinitions.Rarity.Common,
            "r4r3r4r3" => global::GameDefinitions.Rarity.Rare,
            _ => default,
        };
    }
}
