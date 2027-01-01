using System;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    /// <summary>Where generated game data code registers itself.</summary>
    public static class GameDataSchema
    {
        internal const int Format = 1;

        // Not reset when Play Mode starts: generated code registers at the same stage, in no set order.
        static volatile GameDataRegistration registered;

        /// <summary>
        /// Called by generated game data code. The last registration counts, from the next deploy the game reads.
        /// </summary>
        /// <exception cref="ArgumentException">The code has another format or reads a template twice.</exception>
        public static void Register(string bookmark, string definitionsSha256, int format, params GameDataType[] types)
        {
            types ??= Array.Empty<GameDataType>();
            var refusal = format != Format
                ? $"The generated game data code is format {format}, and this version of the SDK reads format {Format}. Generate the code again."
                : Repeated(types);
            registered = refusal == null
                ? new GameDataRegistration(bookmark, definitionsSha256, types, null)
                : new GameDataRegistration(null, null, Array.Empty<GameDataType>(), refusal);
            if (refusal != null)
                throw new ArgumentException(refusal, format != Format ? nameof(format) : nameof(types));
        }

        internal static GameDataRegistration Registered => registered;

        internal static GameDataType Find(Type type) =>
            registered is { } schema && schema.ByType.TryGetValue(type, out var found)
                ? found
                : throw new InvalidOperationException(
                    registered?.Refusal ?? $"{type.Name} isn't registered. Generate the game data code again.");

        internal static PlayerCounter Bought(IOffer offer) => new PlayerCounter(Find(offer.GetType()).BoughtCounter.Value, offer.Number);

        static string Repeated(GameDataType[] types)
        {
            var templates = new HashSet<long>();
            foreach (var type in types)
                if (!templates.Add(type.Template))
                    return $"The generated game data code reads template {type.Template} twice. Generate the code again.";
            return null;
        }
    }

    /// <summary>How generated game data code reads a template's instances.</summary>
    public sealed class GameDataType
    {
        readonly Func<GameDataType, GameDataTable> newTable;

        GameDataType(long template, string name, Type type, Func<GameDataType, GameDataTable> newTable, Func<GameDataRow, PlayerData> readRecord)
        {
            Template = template;
            Name = name;
            Type = type;
            this.newTable = newTable;
            ReadRecord = readRecord;
        }

        internal long Template { get; }
        internal string Name { get; }
        internal Type Type { get; }
        internal Func<GameDataRow, PlayerData> ReadRecord { get; }

        /// <summary>The counter of how many a player ever bought; null for templates other than offers.</summary>
        internal long? BoughtCounter { get; private set; }

        /// <summary>A document or collectible template. <paramref name="key"/> is its key parameter, if it has one.</summary>
        public static GameDataType Document<T>(long template, string name, Func<GameDataRow, T> read, string key = null)
            where T : GameDataDocument
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new GameDataType(template, name, typeof(T), type => new GameDataDocumentTable<T>(type, read, key), null);
        }

        /// <summary>An offer template. <paramref name="bought"/> is the counter of how many a player ever bought.</summary>
        public static GameDataType Offer<T>(long template, string name, Func<GameDataRow, T> read, long bought, string key = null)
            where T : GameDataDocument, IOffer
        {
            var type = Document(template, name, read, key);
            type.BoughtCounter = bought;
            return type;
        }

        /// <summary>A singleton template.</summary>
        public static GameDataType Singleton<T>(long template, string name, Func<GameDataRow, T> read)
            where T : GameDataSingleton
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new GameDataType(template, name, typeof(T), type => new GameDataSingletonTable<T>(type, read), null);
        }

        /// <summary>A player data template.</summary>
        public static GameDataType Record<T>(long template, string name, Func<GameDataRow, T> read)
            where T : PlayerData
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new GameDataType(template, name, typeof(T), null, read);
        }

        /// <summary>Null for player data, which deploys have none of.</summary>
        internal GameDataTable NewTable() => newTable?.Invoke(this);

        internal string Label => $"{Name} ({Template})";
    }

    internal sealed class GameDataRegistration
    {
        public GameDataRegistration(string bookmark, string definitionsSha256, IReadOnlyList<GameDataType> types, string refusal)
        {
            Bookmark = bookmark;
            DefinitionsSha256 = definitionsSha256;
            Types = types;
            Refusal = refusal;
            ByType = types.ToDictionary(type => type.Type);
        }

        public string Bookmark { get; }
        public string DefinitionsSha256 { get; }
        public IReadOnlyList<GameDataType> Types { get; }
        public IReadOnlyDictionary<Type, GameDataType> ByType { get; }
        public string Refusal { get; }
    }
}
