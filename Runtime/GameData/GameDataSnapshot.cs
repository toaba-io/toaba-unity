using System;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    // One deploy's typed objects. Immutable once read.
    internal sealed class GameDataSnapshot
    {
        public GameDataRecord Record { get; }

        public string Channel => Record.Channel;
        public string Bookmark => Record.Bookmark;
        public string ManifestSha256 => Record.ManifestFile.Sha256;
        public string Change => Record.Manifest.Change;
        public string DefinitionsSha256 => Record.Manifest.Definitions.Sha256;

        public GameDataDeploy Deploy { get; }

        public GameDataSnapshot(GameDataRecord record, GameDataDeploy deploy)
        {
            Record = record;
            Deploy = deploy;
        }

        public IEnumerable<IOffer> Offers() => All<IOffer>();

        IEnumerable<T> All<T>() =>
            (Deploy.Documents(typeof(T)) ?? Array.Empty<IGameDataDocuments>()).SelectMany(table => table.All).Cast<T>();

        /// <summary>The rows as collectibles, without those the game data no longer has.</summary>
        public Collectibles Collectibles(IEnumerable<GivenRow> rows) => new Collectibles(
            rows
                .Join(All<ICollectible>(), row => row.Collectible, collectible => collectible.Number, (row, collectible) => (collectible, row.Quantity))
                .ToArray());

        /// <summary>The offer's campaign, or null for one that is always sold.</summary>
        public GivenInstance Given(long offer) => Deploy.Live.Instances.FirstOrDefault(given => given.Instance == offer);

        public bool IsLive(IOffer offer, DateTimeOffset now) =>
            Deploy.Documents(offer.GetType())?.Any(table => table.Search(offer.Number) != null) == true
            && Deploy.Live.ClaimableInstances.All(ended => ended.Instance != offer.Number)
            && !(Given(offer.Number)?.EndTime <= now);

        public GameDataDocumentTable<T> Documents<T>() where T : GameDataDocument => (GameDataDocumentTable<T>)Deploy.Registered(typeof(T));

        public GameDataSingletonTable<T> Singleton<T>() where T : GameDataSingleton => (GameDataSingletonTable<T>)Deploy.Registered(typeof(T));
    }

    internal abstract class GameDataTable
    {
        protected GameDataTable(GameDataType type) => Type = type;

        public GameDataType Type { get; }

        public virtual void Start(int count)
        {
        }

        /// <summary>Takes instances in number order.</summary>
        public abstract void Add(GameDataRow row);

        /// <summary>
        /// Sets the instances campaigns give, in number order. The live ones were added before; the claimable ones
        /// are read here.
        /// </summary>
        public virtual void Give(IEnumerable<OpenedInstance> live, IEnumerable<OpenedInstance> claimable)
        {
        }
    }

    // An instance only campaigns give, decrypted.
    internal sealed class OpenedInstance
    {
        public GameDataRow Row;
        public DateTimeOffset? EndTime;
    }

    // Lets a Ref to an interface read tables of several types.
    internal interface IGameDataDocuments
    {
        IReadOnlyList<IGameDataDocument> All { get; }

        IGameDataDocument Get(long number);

        IGameDataDocument Search(long number);
    }

    internal sealed class GameDataDocumentTable<T> : GameDataTable, IGameDataDocuments where T : GameDataDocument
    {
        readonly Func<GameDataRow, T> read;
        readonly string keyParameter;
        readonly Dictionary<string, T> keys;
        T[] documents = Array.Empty<T>();
        int count;

        public GameDataDocumentTable(GameDataType type, Func<GameDataRow, T> read, string key) : base(type)
        {
            this.read = read;
            keyParameter = key;
            if (key != null)
                keys = new Dictionary<string, T>(StringComparer.Ordinal);
            All = Array.AsReadOnly(documents);
        }

        public IReadOnlyList<T> All { get; private set; }

        public IReadOnlyList<Live<T>> Live { get; private set; } = Array.Empty<Live<T>>();

        /// <summary>Ended, but still to claim from. <see cref="All"/> leaves them out.</summary>
        public IReadOnlyList<Live<T>> Claimable { get; private set; } = Array.Empty<Live<T>>();

        public override void Start(int count)
        {
            documents = new T[count];
            All = Array.AsReadOnly(documents);
        }

        public override void Add(GameDataRow row) => documents[count++] = Read(row);

        public override void Give(IEnumerable<OpenedInstance> live, IEnumerable<OpenedInstance> claimable)
        {
            Live = Array.AsReadOnly(live.Select(opened => new Live<T>(Search(opened.Row.Number), opened.EndTime)).ToArray());
            Claimable = Array.AsReadOnly(claimable.Select(opened => new Live<T>(Read(opened.Row), opened.EndTime)).ToArray());
        }

        T Read(GameDataRow row)
        {
            var document = read(row);
            document.Number = row.Number;
            if (keys != null && row.Value(keyParameter).Text() is { } found)
                keys.TryAdd(found, document);
            return document;
        }

        IReadOnlyList<IGameDataDocument> IGameDataDocuments.All => All;

        IGameDataDocument IGameDataDocuments.Get(long number) => Get(number);

        IGameDataDocument IGameDataDocuments.Search(long number) => Search(number);

        public T Get(long number) => Search(number)
            ?? throw new ToabaException(ErrorCodes.NotFound, $"The game data has no instance {number} of template {Type.Label}.");

        public T Search(long number)
        {
            int low = 0, high = count - 1;
            while (low <= high)
            {
                var middle = low + (high - low) / 2;
                var found = documents[middle].Number;
                if (found == number)
                    return documents[middle];
                if (found < number)
                    low = middle + 1;
                else
                    high = middle - 1;
            }
            for (var i = 0; i < Claimable.Count; i++)
                if (Claimable[i].Item.Number == number)
                    return Claimable[i].Item;
            return null;
        }

        public T Find(string key) => Lookup(key)
            ?? throw new ToabaException(ErrorCodes.NotFound, $"The game data has no instance of template {Type.Label} with key {key}.");

        public T Lookup(string key)
        {
            if (keys == null)
                throw new InvalidOperationException($"Template {Type.Label} has no key parameter: get its instances by number.");
            return key != null && keys.TryGetValue(key, out var document) ? document : null;
        }
    }

    internal sealed class GameDataSingletonTable<T> : GameDataTable where T : GameDataSingleton
    {
        readonly Func<GameDataRow, T> read;
        T value;

        public GameDataSingletonTable(GameDataType type, Func<GameDataRow, T> read) : base(type) => this.read = read;

        public override void Add(GameDataRow row) => value ??= read(row);

        public T Get() => value ?? throw new ToabaException(ErrorCodes.NotFound, $"The game data has no instance of template {Type.Label}.");
    }
}
