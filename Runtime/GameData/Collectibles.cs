using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    /// <summary>
    /// Some collectibles with quantities, such as 500 gems and 1 sword. Each is there once, and those read from game
    /// data are the instances of the deploy they were read from. Two are equal when they have the same quantities of
    /// the same collectibles, in any order.
    /// </summary>
    public readonly struct Collectibles : IReadOnlyList<CollectibleQuantity>, IEquatable<Collectibles>
    {
        readonly IReadOnlyList<CollectibleQuantity> entries;

        /// <summary>These collectibles, each with at least 1; the quantities of one given twice add up.</summary>
        public Collectibles(params (ICollectible Collectible, long Quantity)[] collectibles)
        {
            foreach (var (_, quantity) in collectibles)
                if (quantity < 1)
                    throw new ArgumentOutOfRangeException(nameof(collectibles), quantity, "A quantity is at least 1.");
            entries = collectibles
                .GroupBy(given => given.Collectible.Number)
                .Select(same => new CollectibleQuantity(same.First().Collectible, same.Sum(given => given.Quantity)))
                .ToArray();
        }

        Collectibles(IReadOnlyList<CollectibleQuantity> entries) => this.entries = entries;

        /// <summary>The collectibles the value holds, in the deploy the value belongs to; none when it is absent.</summary>
        public static Collectibles Of(GameDataValue value) =>
            new Collectibles(GameDataList.Of(value.List(), held => CollectibleQuantity.Of(held.Component() ?? GameDataRow.Empty)));

        /// <summary>How many different collectibles there are.</summary>
        public int Count => Entries.Count;

        public CollectibleQuantity this[int index] => Entries[index];

        // An unset value has none.
        IReadOnlyList<CollectibleQuantity> Entries => entries ?? Array.Empty<CollectibleQuantity>();

        public Enumerator GetEnumerator() => new Enumerator(Entries);

        IEnumerator<CollectibleQuantity> IEnumerable<CollectibleQuantity>.GetEnumerator() => Entries.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => Entries.GetEnumerator();

        public bool Equals(Collectibles other) => Count == other.Count && !Entries.Except(other.Entries).Any();

        public override bool Equals(object obj) => obj is Collectibles other && Equals(other);

        public override int GetHashCode() => Entries.Aggregate(0, (hash, held) => hash ^ held.GetHashCode());

        public static bool operator ==(Collectibles left, Collectibles right) => left.Equals(right);

        public static bool operator !=(Collectibles left, Collectibles right) => !left.Equals(right);

        /// <summary>What <c>foreach</c> goes through the collectibles with.</summary>
        public struct Enumerator
        {
            readonly IReadOnlyList<CollectibleQuantity> entries;
            int index;

            internal Enumerator(IReadOnlyList<CollectibleQuantity> entries)
            {
                this.entries = entries;
                index = -1;
            }

            public CollectibleQuantity Current => entries[index];

            public bool MoveNext() => ++index < entries.Count;
        }
    }

    /// <summary>A collectible with a quantity. Two are equal when both the collectible's number and the quantity are.</summary>
    public readonly struct CollectibleQuantity : IEquatable<CollectibleQuantity>
    {
        readonly ICollectible given;
        readonly Ref<ICollectible> read;

        internal CollectibleQuantity(ICollectible given, long quantity)
        {
            this.given = given;
            read = default;
            Quantity = quantity;
        }

        CollectibleQuantity(Ref<ICollectible> read, long quantity)
        {
            given = null;
            this.read = read;
            Quantity = quantity;
        }

        internal static CollectibleQuantity Of(GameDataRow held) =>
            new CollectibleQuantity(Ref<ICollectible>.Of(held.Required("collectible")), held.Required("quantity").Integer() ?? 0);

        /// <summary>The collectible, found when read. <see cref="Number"/> is there even when the collectible isn't.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy, or the generated code, has no such collectible.</exception>
        public ICollectible Collectible => given ?? read.Value;

        /// <summary>The collectible's instance number.</summary>
        public long Number => given?.Number ?? read.Number;

        public long Quantity { get; }

        /// <exception cref="ToabaException"><c>not_found</c> as <see cref="Collectible"/> throws it.</exception>
        public void Deconstruct(out ICollectible collectible, out long quantity) => (collectible, quantity) = (Collectible, Quantity);

        public bool Equals(CollectibleQuantity other) => (Number, Quantity) == (other.Number, other.Quantity);

        public override bool Equals(object obj) => obj is CollectibleQuantity other && Equals(other);

        public override int GetHashCode() => (Number, Quantity).GetHashCode();

        public static bool operator ==(CollectibleQuantity left, CollectibleQuantity right) => left.Equals(right);

        public static bool operator !=(CollectibleQuantity left, CollectibleQuantity right) => !left.Equals(right);
    }
}
