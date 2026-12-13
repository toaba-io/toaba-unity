using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    internal sealed class StateSnapshot
    {
        readonly IReadOnlyDictionary<long, long> quantities;
        readonly IReadOnlyDictionary<PlayerCounter, Counter> counters;
        readonly ConcurrentDictionary<Type, (object Items, object Owned)> owned = new ConcurrentDictionary<Type, (object, object)>();

        public StateSnapshot(string player)
            : this(player, 0, new Dictionary<long, long>(), new Dictionary<PlayerCounter, Counter>())
        {
        }

        StateSnapshot(
            string player, long revision, IReadOnlyDictionary<long, long> quantities, IReadOnlyDictionary<PlayerCounter, Counter> counters)
        {
            Player = player;
            Revision = revision;
            this.quantities = quantities;
            this.counters = counters;
        }

        public string Player { get; }

        public long Revision { get; }

        public long Quantity(IOwnable item) => quantities.GetValueOrDefault(item.Number);

        public Counter Counter(PlayerCounter counter) => counters.GetValueOrDefault(counter);

        public IReadOnlyList<T> Owned<T>(IReadOnlyList<T> items) where T : IOwnable
        {
            if (owned.TryGetValue(typeof(T), out var kept) && kept.Items == items)
                return (IReadOnlyList<T>)kept.Owned;
            var found = items.Where(item => Quantity(item) > 0).ToList();
            owned[typeof(T)] = (items, found);
            return found;
        }

        public StateSnapshot With(long revision, IReadOnlyCollection<ItemRow> items, IReadOnlyCollection<CounterRow> rows) => new StateSnapshot(
            Player,
            revision,
            Merged(quantities, items, item => (item.Id, item.Quantity)),
            Merged(counters, rows, row => (new PlayerCounter(row.Counter, row.Subject), new Counter(row.Value, row.UpdateTime))));

        static IReadOnlyDictionary<TKey, TValue> Merged<TRow, TKey, TValue>(
            IReadOnlyDictionary<TKey, TValue> held, IReadOnlyCollection<TRow> rows, Func<TRow, (TKey Key, TValue Value)> entry) =>
            rows.Count == 0
                ? held
                : rows.Select(entry).Aggregate(held.ToDictionary(pair => pair.Key, pair => pair.Value), (merged, row) =>
                {
                    merged[row.Key] = row.Value;
                    return merged;
                });
    }
}
