using System;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    /// <summary>What generated game data code was made from, and how it reads each template.</summary>
    public static class GameDataSchema
    {
        /// <summary>The format of generated code this SDK reads.</summary>
        internal const int Format = 1;

        // Never reset with the SDK's other statics: generated code registers at the same stage.
        static volatile GameDataRegistration registered;

        /// <summary>
        /// Registers what the generated code was made from and how each template is read.
        /// Registering again replaces what was registered, from the next deploy the game reads.
        /// </summary>
        /// <exception cref="ArgumentException">When the code is of another format or reads a template twice.</exception>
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

        /// <summary>The last registration, or null.</summary>
        internal static GameDataRegistration Registered => registered;

        /// <summary>The registered player data type; throws InvalidOperationException for none.</summary>
        internal static GameDataType Record(Type type) =>
            registered is { } schema && schema.Records.TryGetValue(type, out var found)
                ? found
                : throw new InvalidOperationException(
                    registered?.Refusal ?? $"{type.Name} isn't registered player data. Generate the game data code again.");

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
    public abstract class GameDataType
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

        /// <summary>A document template, read with <paramref name="read"/>, found by the text parameter <paramref name="key"/> when it has one.</summary>
        public static GameDataType Document<T>(long template, string name, Func<GameDataRow, T> read, string key = null)
            where T : GameDataDocument
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new Registered(template, name, typeof(T), type => new GameDataDocumentTable<T>(type, read, key), null);
        }

        /// <summary>A singleton template, read with <paramref name="read"/>.</summary>
        public static GameDataType Singleton<T>(long template, string name, Func<GameDataRow, T> read)
            where T : GameDataSingleton
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new Registered(template, name, typeof(T), type => new GameDataSingletonTable<T>(type, read), null);
        }

        /// <summary>A player data template, its records read with <paramref name="read"/>.</summary>
        public static GameDataType Record<T>(long template, string name, Func<GameDataRow, T> read)
            where T : PlayerData
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            return new Registered(template, name, typeof(T), null, read);
        }

        /// <summary>An empty table for one deploy's instances of the template; null for player data, which a deploy has none of.</summary>
        internal GameDataTable NewTable() => newTable?.Invoke(this);

        /// <summary>How warnings and errors name the template, such as "Hero (2)".</summary>
        internal string Label => $"{Name} ({Template})";

        sealed class Registered : GameDataType
        {
            public Registered(long template, string name, Type type, Func<GameDataType, GameDataTable> newTable, Func<GameDataRow, PlayerData> readRecord)
                : base(template, name, type, newTable, readRecord)
            {
            }
        }
    }

    // What generated code registered, or why its registration was refused.
    internal sealed class GameDataRegistration
    {
        public GameDataRegistration(string bookmark, string definitionsSha256, IReadOnlyList<GameDataType> types, string refusal)
        {
            Bookmark = bookmark;
            DefinitionsSha256 = definitionsSha256;
            Types = types;
            Refusal = refusal;
            Records = types.Where(type => type.ReadRecord != null).ToDictionary(type => type.Type);
        }

        public string Bookmark { get; }
        public string DefinitionsSha256 { get; }
        public IReadOnlyList<GameDataType> Types { get; }
        public IReadOnlyDictionary<Type, GameDataType> Records { get; }
        public string Refusal { get; }
    }
}
