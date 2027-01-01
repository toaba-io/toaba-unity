using System;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    // One deploy's typed objects, read through the types registered when it was read. It never
    // changes once read, and holds no rows.
    internal sealed class GameDataSnapshot
    {
        /// <summary>The deploy's record, with its manifest read.</summary>
        public GameDataRecord Record { get; }

        public string Channel => Record.Channel;
        public string Bookmark => Record.Bookmark;
        public string ManifestSha256 => Record.ManifestFile.Sha256;
        public string Change => Record.Manifest.Change;
        public string DefinitionsSha256 => Record.Manifest.Definitions.Sha256;

        public GameDataDeploy Deploy { get; }

        /// <param name="deploy">The deploy read, which holds the registered types' tables.</param>
        public GameDataSnapshot(GameDataRecord record, GameDataDeploy deploy)
        {
            Record = record;
            Deploy = deploy;
        }

        public IEnumerable<IOffer> Offers() =>
            (Deploy.Documents(typeof(IOffer)) ?? Array.Empty<IGameDataDocuments>()).SelectMany(table => table.All).Cast<IOffer>();

        /// <summary>The offer's campaign, or null for one that is always sold.</summary>
        public GivenInstance Given(long offer) => Deploy.Live.Instances.FirstOrDefault(given => given.Instance == offer);

        public bool IsLive(IOffer offer, DateTimeOffset now) =>
            Deploy.Documents(offer.GetType())?.Any(table => table.Search(offer.Number) != null) == true
            && Deploy.Live.ClaimableInstances.All(ended => ended.Instance != offer.Number)
            && !(Given(offer.Number)?.EndTime <= now);

        public GameDataDocumentTable<T> Documents<T>() where T : GameDataDocument => (GameDataDocumentTable<T>)Deploy.Registered(typeof(T));

        public GameDataSingletonTable<T> Singleton<T>() where T : GameDataSingleton => (GameDataSingletonTable<T>)Deploy.Registered(typeof(T));
    }

    // A template's instances, read into its registered type.
    internal abstract class GameDataTable
    {
        protected GameDataTable(GameDataType type) => Type = type;

        public GameDataType Type { get; }

        /// <summary>Makes room for the template's instances, before they are added.</summary>
        public virtual void Start(int count)
        {
        }

        /// <summary>Reads an instance. Instances come in number order.</summary>
        public abstract void Add(GameDataRow row);

        /// <summary>
        /// Lists the instances only campaigns give the player, in number order, once the live ones are
        /// added with the rest. It reads those to claim, which weren't.
        /// </summary>
        public virtual void Give(IEnumerable<OpenedInstance> live, IEnumerable<OpenedInstance> claimable)
        {
        }
    }

    // An instance that is only in campaigns, and until when the player has it.
    internal sealed class OpenedInstance
    {
        public GameDataRow Row;
        public DateTimeOffset? EndTime;
    }

    // A document table, as a reference to an interface reads it.
    internal interface IGameDataDocuments
    {
        IReadOnlyList<IGameDataDocument> All { get; }

        IGameDataDocument Get(long number);

        /// <summary>The document with a number, or null.</summary>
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

        /// <summary>The documents in number order.</summary>
        public IReadOnlyList<T> All { get; private set; }

        /// <summary>The documents campaigns made live, in number order.</summary>
        public IReadOnlyList<Live<T>> Live { get; private set; } = Array.Empty<Live<T>>();

        /// <summary>The documents the player can still claim from, in number order. <see cref="All"/> has none of them.</summary>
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

        /// <summary>The document with a number, or null.</summary>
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

        /// <summary>The document whose key parameter holds a key, or null.</summary>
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
