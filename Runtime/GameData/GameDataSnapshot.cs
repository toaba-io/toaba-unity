using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Toaba
{
    // One deploy's instances, read from the files on the device. It never changes once read.
    internal sealed class GameDataSnapshot
    {
        readonly Dictionary<long, IReadOnlyList<GameDataRow>> rows;

        public string Change { get; }
        public DateTimeOffset DeployTime { get; }
        public string DefinitionsSha256 { get; }

        /// <summary>The numbers of the templates that have instances, in order.</summary>
        public IReadOnlyList<long> Templates { get; }

        GameDataSnapshot(GameDataRecord record, Dictionary<long, IReadOnlyList<GameDataRow>> rows)
        {
            Change = record.Change;
            DeployTime = GameDataRecord.Time(record.DeployTime) ?? default;
            DefinitionsSha256 = record.DefinitionsSha256;
            this.rows = rows;
            Templates = rows.Keys.OrderBy(template => template).ToArray();
        }

        /// <summary>A template's instances by number; empty for a template the deploy has none of.</summary>
        public IReadOnlyList<GameDataRow> Rows(long template) =>
            rows.TryGetValue(template, out var found) ? found : Array.Empty<GameDataRow>();

        /// <param name="stored">Where the file with a SHA-256 is.</param>
        /// <param name="log">Where warnings about reads go.</param>
        public static GameDataSnapshot Read(GameDataRecord record, Func<string, string> stored, Action<string> log)
        {
            var manifest = GameDataManifest.Read(File.ReadAllText(stored(record.ManifestSha256)));
            var warnings = new GameDataWarnings(log);
            var names = new Dictionary<string, string>();
            var rows = new Dictionary<long, IReadOnlyList<GameDataRow>>();
            foreach (var template in manifest.Templates)
            {
                var instances = new List<GameDataRow>();
                foreach (var part in template.Parts)
                    using (var text = File.OpenText(stored(part.Sha256)))
                        instances.AddRange(ReadPart(text, template.Id, part.Part, warnings, names));
                rows[template.Id] = instances.OrderBy(row => row.Number).ToArray();
            }
            return new GameDataSnapshot(record, rows);
        }

        /// <summary>The instances of a part file.</summary>
        /// <param name="names">Parameter IDs already read, so each is held once.</param>
        public static List<GameDataRow> ReadPart(
            TextReader text, long template, int part, GameDataWarnings warnings, Dictionary<string, string> names)
        {
            try
            {
                return new PartReader(text, template, warnings, names).Read(part);
            }
            catch (JsonException)
            {
                throw GameDataManifest.Unreadable();
            }
        }

        // Reads a part as it streams, keeping only each value.
        sealed class PartReader
        {
            readonly JsonTextReader reader;
            readonly long template;
            readonly GameDataWarnings warnings;
            readonly Dictionary<string, string> names;

            public PartReader(TextReader text, long template, GameDataWarnings warnings, Dictionary<string, string> names)
            {
                reader = new JsonTextReader(text)
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Double,
                };
                this.template = template;
                this.warnings = warnings;
                this.names = names;
            }

            public List<GameDataRow> Read(int part)
            {
                long? format = null, partTemplate = null, partNumber = null;
                List<GameDataRow> rows = null;
                Expect(Next(), JsonToken.StartObject);
                while (Next() == JsonToken.PropertyName)
                {
                    var name = (string)reader.Value;
                    Next();
                    switch (name)
                    {
                        case "format":
                            format = Integer();
                            if (format != GameDataManifest.KnownFormat)
                                throw GameDataManifest.UpdateSdk();
                            break;
                        case "template":
                            partTemplate = Integer();
                            break;
                        case "part":
                            partNumber = Integer();
                            break;
                        case "instances":
                            rows = Instances();
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
                if (format != GameDataManifest.KnownFormat)
                    throw GameDataManifest.UpdateSdk();
                if (rows == null || partTemplate != template || partNumber != part)
                    throw GameDataManifest.Unreadable();
                return rows;
            }

            List<GameDataRow> Instances()
            {
                Expect(reader.TokenType, JsonToken.StartArray);
                var rows = new List<GameDataRow>();
                while (Next() != JsonToken.EndArray)
                {
                    Expect(reader.TokenType, JsonToken.StartObject);
                    rows.Add(Row(null, null));
                }
                return rows;
            }

            // An instance's row when instance is null, otherwise a component's.
            GameDataRow Row(GameDataRow instance, string path)
            {
                var row = new GameDataRow(template, warnings, instance, path);
                var parameters = new List<(string, object)>();
                long? number = null;
                while (Next() == JsonToken.PropertyName)
                {
                    var id = Name((string)reader.Value);
                    Next();
                    if (instance == null && id == "id")
                        number = Integer();
                    else if (Value(instance ?? row, path, id) is { } value)
                        parameters.Add((id, value));
                }
                if (instance == null && number == null)
                    throw GameDataManifest.Unreadable();
                row.Fill(number ?? 0, parameters);
                return row;
            }

            // A component's path is its parameter ID, after its parent component's path.
            object Value(GameDataRow instance, string parent, string id)
            {
                switch (reader.TokenType)
                {
                    case JsonToken.String:
                    case JsonToken.Boolean:
                        return reader.Value;
                    case JsonToken.Integer:
                        // Beyond 64 bits it reads as a decimal.
                        return reader.Value is long number ? (object)number : Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture);
                    case JsonToken.Float:
                        return Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture);
                    case JsonToken.Null:
                        return null;
                    case JsonToken.StartObject:
                        return Row(instance, parent == null ? id : Name(parent + "." + id));
                    case JsonToken.StartArray:
                        var items = new List<object>();
                        while (Next() != JsonToken.EndArray)
                            items.Add(Value(instance, parent, id));
                        return items.ToArray();
                    default:
                        throw GameDataManifest.Unreadable();
                }
            }

            long Integer() => reader.TokenType == JsonToken.Integer && reader.Value is long number
                ? number
                : throw GameDataManifest.Unreadable();

            string Name(string name)
            {
                if (names.TryGetValue(name, out var held))
                    return held;
                names[name] = name;
                return name;
            }

            JsonToken Next() => reader.Read() ? reader.TokenType : throw GameDataManifest.Unreadable();

            static void Expect(JsonToken token, JsonToken expected)
            {
                if (token != expected)
                    throw GameDataManifest.Unreadable();
            }
        }
    }
}
