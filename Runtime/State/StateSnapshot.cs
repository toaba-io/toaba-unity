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
        readonly IReadOnlyDictionary<(long Template, string Key), StoredRecord> records;
        readonly ConcurrentDictionary<Type, (object Collectibles, object Owned)> owned;
        readonly ConcurrentDictionary<Type, (long Template, object Table)> read;

        public StateSnapshot(string player)
            : this(player, 0, new Dictionary<long, long>(), new Dictionary<PlayerCounter, Counter>(),
                new Dictionary<(long, string), StoredRecord>(), null, null, null)
        {
        }

        StateSnapshot(
            string player,
            long revision,
            IReadOnlyDictionary<long, long> quantities,
            IReadOnlyDictionary<PlayerCounter, Counter> counters,
            IReadOnlyDictionary<(long Template, string Key), StoredRecord> records,
            DateTimeOffset? now,
            ConcurrentDictionary<Type, (object Collectibles, object Owned)> owned,
            ConcurrentDictionary<Type, (long Template, object Table)> read)
        {
            Player = player;
            Revision = revision;
            this.quantities = quantities;
            this.counters = counters;
            this.records = records;
            Now = now;
            NextLapse = counters.Values.Select(counter => counter.ExpireTime).Where(time => time != null && !(time <= now)).Min();
            this.owned = owned ?? new ConcurrentDictionary<Type, (object, object)>();
            this.read = read ?? new ConcurrentDictionary<Type, (long, object)>();
        }

        public string Player { get; }

        public long Revision { get; }

        public DateTimeOffset? Now { get; }

        /// <summary>When the next counter expires, after <see cref="Now"/>.</summary>
        public DateTimeOffset? NextLapse { get; }

        public long Quantity(ICollectible collectible) => quantities.GetValueOrDefault(collectible.Number);

        public long Bought(IOffer offer) => Counter(GameDataSchema.Bought(offer)).Value;

        public Counter Counter(PlayerCounter counter)
        {
            var held = counters.GetValueOrDefault(counter);
            return held.ExpireTime <= Now ? new Counter(0, held.UpdateTime, null) : held;
        }

        public IReadOnlyList<T> Owned<T>(IReadOnlyList<T> collectibles) where T : ICollectible
        {
            if (owned.TryGetValue(typeof(T), out var kept) && kept.Collectibles == collectibles)
                return (IReadOnlyList<T>)kept.Owned;
            var found = collectibles.Where(collectible => Quantity(collectible) > 0).ToList();
            owned[typeof(T)] = (collectibles, found);
            return found;
        }

        /// <summary>The records of a player data type, kept until a record of its template changes.</summary>
        public PlayerDataTable<T> Records<T>() where T : PlayerData
        {
            if (read.TryGetValue(typeof(T), out var held))
                return (PlayerDataTable<T>)held.Table;
            var type = GameDataSchema.Find(typeof(T));
            var table = new PlayerDataTable<T>(type, records);
            read[typeof(T)] = (type.Template, table);
            return table;
        }

        public StateSnapshot With(
            long revision, IReadOnlyCollection<CollectibleRow> collectibles, IReadOnlyCollection<CounterRow> rows, IReadOnlyCollection<RecordRow> changed,
            Action<string> log) =>
            new StateSnapshot(
                Player,
                revision,
                Merged(quantities, collectibles, row => (row.Id, row.Quantity)),
                Merged(counters, rows, row => (new PlayerCounter(row.Counter, row.Subject), new Counter(row.Value, row.UpdateTime, row.ExpireTime))),
                Merged(records, changed, log),
                Now,
                collectibles.Count == 0 ? owned : null,
                Kept(read, changed));

        public StateSnapshot At(DateTimeOffset? now) =>
            new StateSnapshot(Player, Revision, quantities, counters, records, now > Now || Now == null ? now : Now, owned, read);

        static IReadOnlyDictionary<TKey, TValue> Merged<TRow, TKey, TValue>(
            IReadOnlyDictionary<TKey, TValue> held, IReadOnlyCollection<TRow> rows, Func<TRow, (TKey Key, TValue Value)> entry) =>
            rows.Count == 0
                ? held
                : rows.Select(entry).Aggregate(held.ToDictionary(pair => pair.Key, pair => pair.Value), (merged, row) =>
                {
                    merged[row.Key] = row.Value;
                    return merged;
                });

        static ConcurrentDictionary<Type, (long Template, object Table)> Kept(
            ConcurrentDictionary<Type, (long Template, object Table)> tables, IReadOnlyCollection<RecordRow> changed)
        {
            if (changed.Count == 0)
                return tables;
            var templates = new HashSet<long>(changed.Select(row => row.Template));
            return new ConcurrentDictionary<Type, (long, object)>(tables.Where(table => !templates.Contains(table.Value.Template)));
        }

        static IReadOnlyDictionary<(long Template, string Key), StoredRecord> Merged(
            IReadOnlyDictionary<(long Template, string Key), StoredRecord> held, IReadOnlyCollection<RecordRow> rows, Action<string> log)
        {
            if (rows.Count == 0)
                return held;
            var merged = held.ToDictionary(pair => pair.Key, pair => pair.Value);
            var interning = new GameDataReader.Interning();
            foreach (var row in rows)
                if (row.Data == null)
                    merged.Remove((row.Template, row.Key));
                else
                    merged[(row.Template, row.Key)] = new StoredRecord(
                        GameDataReader.ReadRecord(row.Template, row.Data, interning), row.CreateTime, row.UpdateTime, log);
            return merged;
        }
    }

    // A record as stored, and the instance its registered type read it into.
    internal sealed class StoredRecord
    {
        readonly GameDataRow row;
        readonly DateTimeOffset? createTime;
        readonly DateTimeOffset? updateTime;
        readonly Action<string> log;
        PlayerData read;

        public StoredRecord(GameDataRow row, DateTimeOffset? createTime, DateTimeOffset? updateTime, Action<string> log)
        {
            this.row = row;
            this.createTime = createTime;
            this.updateTime = updateTime;
            this.log = log;
        }

        public T Read<T>(GameDataType type, string key) where T : PlayerData
        {
            if (read is T held)
                return held;
            row.Log = log;
            row.TemplateName = type.Name;
            row.Key = key;
            var record = (T)type.ReadRecord(row);
            if (record is PlayerRecord keyed)
                keyed.Key = key;
            record.CreateTime = createTime;
            record.UpdateTime = updateTime;
            read = record;
            return record;
        }
    }

    // A player data template's records, read into its registered type.
    internal sealed class PlayerDataTable<T> where T : PlayerData
    {
        readonly GameDataType type;
        readonly Dictionary<string, T> keys = new Dictionary<string, T>(StringComparer.Ordinal);
        T absent;

        public PlayerDataTable(GameDataType type, IReadOnlyDictionary<(long Template, string Key), StoredRecord> records)
        {
            this.type = type;
            foreach (var record in records)
                if (record.Key.Template == type.Template)
                    keys[record.Key.Key] = record.Value.Read<T>(type, record.Key.Key);
            All = Array.AsReadOnly(keys.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray());
        }

        /// <summary>The records by key.</summary>
        public IReadOnlyList<T> All { get; }

        public T Find(string key) => Lookup(key)
            ?? throw new ToabaException(ErrorCodes.NotFound, $"The player has no {type.Name} record with key {key}.");

        /// <summary>The record with a key, or null.</summary>
        public T Lookup(string key) => key != null && keys.TryGetValue(key, out var record) ? record : null;

        /// <summary>The singleton's record, or one with each value at its default.</summary>
        public T Get() => Lookup("") ?? (absent ??= (T)type.ReadRecord(GameDataRow.Empty));
    }
}
