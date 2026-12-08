using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Toaba
{
    // One deploy's instances, read from the files on the device. It never changes once read.
    internal sealed class GameDataSnapshot
    {
        const int RowsBetweenPauses = 500;

        readonly Dictionary<long, IReadOnlyList<GameDataRow>> rows;

        public string ManifestSha256 { get; }
        public string Change { get; }
        public DateTimeOffset DeployTime { get; }
        public string DefinitionsSha256 { get; }

        /// <summary>The numbers of the templates that have instances, in order.</summary>
        public IReadOnlyList<long> Templates { get; }

        GameDataSnapshot(GameDataRecord record, Dictionary<long, IReadOnlyList<GameDataRow>> rows, List<long> templates)
        {
            ManifestSha256 = record.ManifestFile.Sha256;
            Change = record.Manifest.Change;
            DeployTime = record.DeployTime;
            DefinitionsSha256 = record.Manifest.Definitions.Sha256;
            this.rows = rows;
            templates.Sort();
            Templates = templates;
        }

        /// <summary>A template's instances by number; empty for a template the deploy has none of.</summary>
        public IReadOnlyList<GameDataRow> Rows(long template) =>
            rows.TryGetValue(template, out var found) ? found : Array.Empty<GameDataRow>();

        /// <summary>Reads a deploy. In the browser it pauses for a frame between parts and every few hundred rows.</summary>
        /// <param name="stored">Where the file with a SHA-256 is.</param>
        /// <param name="log">Where warnings about reads go.</param>
        public static async Task<GameDataSnapshot> ReadAsync(GameDataRecord record, Func<string, string> stored, Action<string> log)
        {
            var manifest = record.Manifest ??= GameDataManifest.Read(File.ReadAllText(stored(record.ManifestFile.Sha256)));
            var warnings = new GameDataLog(log);
            var interning = new Interning();
            var rows = new Dictionary<long, IReadOnlyList<GameDataRow>>();
            foreach (var template in manifest.Templates)
            {
                var instances = new List<GameDataRow>();
                foreach (var part in template.Parts)
                {
                    await Threads.Pause();
                    using var text = new StreamReader(new FileStream(
                        stored(part.Sha256), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan));
                    await ReadPartAsync(text, template.Id, part.Part, warnings, instances, interning);
                }
                if (!InOrder(instances))
                    instances.Sort((a, b) => a.Number.CompareTo(b.Number));
                rows[template.Id] = instances.AsReadOnly();
            }
            return new GameDataSnapshot(record, rows, new List<long>(rows.Keys));
        }

        /// <summary>Adds the instances of a part file to <paramref name="rows"/>.</summary>
        /// <param name="interning">What the parts of one deploy share, so each parameter ID is held once.</param>
        public static async Task ReadPartAsync(
            TextReader text, long template, int part, GameDataWarnings warnings, List<GameDataRow> rows, Interning interning = null)
        {
            try
            {
                await new PartReader(text, template, part, warnings, interning ?? new Interning()).ReadAsync(rows);
            }
            catch (JsonException)
            {
                throw GameDataManifest.Unreadable();
            }
        }

        static bool InOrder(List<GameDataRow> rows)
        {
            for (var i = 1; i < rows.Count; i++)
                if (rows[i - 1].Number > rows[i].Number)
                    return false;
            return true;
        }

        // Parameter IDs and the sorted sets of them, held once for all the rows of a deploy.
        internal sealed class Interning
        {
            public readonly DefaultJsonNameTable Names = new DefaultJsonNameTable();
            readonly Dictionary<Ids, string[]> sets = new Dictionary<Ids, string[]>();

            public string ComponentPath(string parent, string id) => Names.Add(parent + "." + id);

            public string[] Set(string[] ids, int count)
            {
                if (sets.TryGetValue(new Ids(ids, count), out var held))
                    return held;
                var set = new string[count];
                Array.Copy(ids, set, count);
                sets[new Ids(set, count)] = set;
                return set;
            }

            readonly struct Ids : IEquatable<Ids>
            {
                readonly string[] ids;
                readonly int count;

                public Ids(string[] ids, int count)
                {
                    this.ids = ids;
                    this.count = count;
                }

                public bool Equals(Ids other)
                {
                    if (count != other.count)
                        return false;
                    for (var i = 0; i < count; i++)
                        if (!string.Equals(ids[i], other.ids[i], StringComparison.Ordinal))
                            return false;
                    return true;
                }

                public override bool Equals(object other) => other is Ids ids && Equals(ids);

                public override int GetHashCode()
                {
                    var hash = count;
                    for (var i = 0; i < count; i++)
                        hash = hash * 31 + ids[i].GetHashCode();
                    return hash;
                }
            }
        }

        // Reads a part as it streams, keeping only each value.
        sealed class PartReader
        {
            readonly JsonTextReader reader;
            readonly long template;
            readonly int part;
            readonly GameDataWarnings warnings;
            readonly Interning interning;
            readonly List<Scratch> scratch = new List<Scratch>(); // one per nesting depth

            public PartReader(TextReader text, long template, int part, GameDataWarnings warnings, Interning interning)
            {
                reader = new JsonTextReader(text)
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Double,
                    PropertyNameTable = interning.Names,
                };
                this.template = template;
                this.part = part;
                this.warnings = warnings;
                this.interning = interning;
            }

            public async Task ReadAsync(List<GameDataRow> rows)
            {
                long? format = null, partTemplate = null, partNumber = null;
                var instances = false;
                try
                {
                    Expect(Next(), JsonToken.StartObject);
                    while (Next() == JsonToken.PropertyName)
                    {
                        var name = (string)reader.Value;
                        Next();
                        switch (name)
                        {
                            case "format":
                                format = Integer();
                                break;
                            case "template":
                                partTemplate = Integer();
                                break;
                            case "part":
                                partNumber = Integer();
                                break;
                            case "instances":
                                await InstancesAsync(rows);
                                instances = true;
                                break;
                            default:
                                reader.Skip();
                                break;
                        }
                    }
                }
                catch (Exception error) when (format != null && (error is ToabaException || error is JsonException))
                {
                    // Data of another format may not parse at all.
                    GameDataManifest.RequireFormat(format);
                    throw;
                }
                GameDataManifest.RequireFormat(format);
                if (!instances || partTemplate != template || partNumber != part)
                    throw GameDataManifest.Unreadable();
            }

            async Task InstancesAsync(List<GameDataRow> rows)
            {
                Expect(reader.TokenType, JsonToken.StartArray);
                var read = 0;
                while (Next() != JsonToken.EndArray)
                {
                    Expect(reader.TokenType, JsonToken.StartObject);
                    rows.Add(Row(null, null, 0));
                    if (++read % RowsBetweenPauses == 0)
                        await Threads.Pause();
                }
            }

            // An instance's row when instance is null, otherwise a component's.
            GameDataRow Row(GameDataRow instance, string path, int depth)
            {
                if (scratch.Count == depth)
                    scratch.Add(new Scratch());
                var values = scratch[depth];
                values.Count = 0;
                var row = new GameDataRow(template, warnings, instance, path);
                long? number = null;
                while (Next() == JsonToken.PropertyName)
                {
                    var id = (string)reader.Value; // held once by the name table
                    Next();
                    if (instance == null && id == "id")
                        number = Integer();
                    else if (Value(instance ?? row, path, id, depth) is { } value)
                        values.Add(id, value);
                }
                if (instance == null && number == null)
                    throw GameDataManifest.Unreadable();
                values.Sort();
                var held = new object[values.Count];
                Array.Copy(values.Values, held, values.Count);
                row.Fill(number ?? 0, interning.Set(values.Ids, values.Count), held);
                return row;
            }

            // A component's path is its parameter ID, after its parent component's path.
            object Value(GameDataRow instance, string parent, string id, int depth)
            {
                switch (reader.TokenType)
                {
                    case JsonToken.String:
                    case JsonToken.Boolean:
                    case JsonToken.Float:
                        return reader.Value;
                    case JsonToken.Integer:
                        // Beyond 64 bits it reads as a decimal.
                        return reader.Value is BigInteger big ? (double)big : reader.Value;
                    case JsonToken.Null:
                        return null;
                    case JsonToken.StartObject:
                        return Row(instance, parent == null ? id : interning.ComponentPath(parent, id), depth + 1);
                    case JsonToken.StartArray:
                        var items = new List<object>();
                        while (Next() != JsonToken.EndArray)
                            items.Add(Value(instance, parent, id, depth));
                        return items.ToArray();
                    default:
                        throw GameDataManifest.Unreadable();
                }
            }

            long Integer() => reader.TokenType == JsonToken.Integer && reader.Value is long number
                ? number
                : throw GameDataManifest.Unreadable();

            JsonToken Next() => reader.Read() ? reader.TokenType : throw GameDataManifest.Unreadable();

            static void Expect(JsonToken token, JsonToken expected)
            {
                if (token != expected)
                    throw GameDataManifest.Unreadable();
            }
        }

        // A row's values as they are read, before they are sorted by parameter ID.
        sealed class Scratch
        {
            public string[] Ids = new string[16];
            public object[] Values = new object[16];
            public int Count;

            public void Add(string id, object value)
            {
                if (Count == Ids.Length)
                {
                    Array.Resize(ref Ids, Count * 2);
                    Array.Resize(ref Values, Count * 2);
                }
                Ids[Count] = id;
                Values[Count++] = value;
            }

            public void Sort()
            {
                for (var i = 1; i < Count; i++)
                    if (string.CompareOrdinal(Ids[i - 1], Ids[i]) > 0)
                    {
                        Array.Sort(Ids, Values, 0, Count, StringComparer.Ordinal);
                        return;
                    }
            }
        }
    }

    // Logs a problem with a read once per template and parameter of the deploy the rows belong to.
    internal sealed class GameDataLog : GameDataWarnings
    {
        readonly Action<string> log;
        readonly HashSet<(long, string, string)> logged = new HashSet<(long, string, string)>();

        public GameDataLog(Action<string> log) => this.log = log;

        public override void Warn(long template, long instance, string path, string parameterId, string expected, string held)
        {
            lock (logged)
                if (!logged.Add((template, path, parameterId)))
                    return;
            var parameter = path == null ? parameterId : path + "." + parameterId;
            log?.Invoke(held == null
                ? $"Game data of template {template}, instance {instance}: parameter {parameter} is required and has no value."
                : $"Game data of template {template}, instance {instance}: parameter {parameter} holds {held} where {expected} was expected.");
        }
    }
}
