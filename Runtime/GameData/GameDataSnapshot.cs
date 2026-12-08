using System;
using System.Collections.Generic;

namespace Toaba
{
    // One deploy's typed objects, read through the types registered when it was read. It never
    // changes once read, and holds no rows.
    internal sealed class GameDataSnapshot
    {
        readonly IReadOnlyDictionary<Type, GameDataTable> tables;
        readonly string refusal;

        public string ManifestSha256 { get; }
        public string Change { get; }
        public DateTimeOffset DeployTime { get; }
        public string DefinitionsSha256 { get; }

        /// <param name="tables">The tables of the registered types, by type.</param>
        /// <param name="refusal">Why generated code's registration was refused, or null.</param>
        public GameDataSnapshot(
            string manifestSha256,
            string change,
            DateTimeOffset deployTime,
            string definitionsSha256,
            IReadOnlyDictionary<Type, GameDataTable> tables,
            string refusal)
        {
            ManifestSha256 = manifestSha256;
            Change = change;
            DeployTime = deployTime;
            DefinitionsSha256 = definitionsSha256;
            this.tables = tables;
            this.refusal = refusal;
        }

        public GameDataDocumentTable<T> Documents<T>() where T : GameDataDocument => (GameDataDocumentTable<T>)Table(typeof(T));

        public GameDataSingletonTable<T> Singleton<T>() where T : GameDataSingleton => (GameDataSingletonTable<T>)Table(typeof(T));

        GameDataTable Table(Type type) =>
            tables.TryGetValue(type, out var table) ? table : throw NotRegistered(type, tables.Count, refusal);

        /// <summary>Why a deploy has no table of a type.</summary>
        /// <param name="registered">How many types the deploy was read through.</param>
        public static InvalidOperationException NotRegistered(Type type, int registered, string refusal) =>
            new InvalidOperationException(
                refusal
                ?? (registered == 0
                    ? "No generated game data code is registered. Generate the game data code."
                    : $"{type.Name} isn't a registered game data type. Generated game data code registers its types as the game starts; " +
                      "a type registered later is read from the next deploy the game moves to."));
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
    }

    internal sealed class GameDataDocumentTable<T> : GameDataTable where T : GameDataDocument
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

        public override void Start(int count)
        {
            documents = new T[count];
            All = Array.AsReadOnly(documents);
        }

        public override void Add(GameDataRow row)
        {
            var document = read(row);
            document.Number = row.Number;
            documents[count++] = document;
            if (keys != null && row.Value(keyParameter).Text() is { } found)
                keys.TryAdd(found, document);
        }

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
