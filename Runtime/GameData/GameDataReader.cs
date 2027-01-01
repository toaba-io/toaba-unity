using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Toaba
{
    // Reads a deploy one template at a time, so the rows of only one are in memory. Skips templates without a
    // registered type.
    internal static class GameDataReader
    {
        const int RowsBetweenPauses = 500;

        /// <param name="stored">Gives the path of the file with a hash.</param>
        public static async Task<GameDataSnapshot> ReadAsync(
            GameDataRecord record, Func<string, string> stored, GameDataRegistration schema, Action<string> log, LiveValues live)
        {
            var manifest = record.Manifest ??= GameDataManifest.Read(File.ReadAllText(stored(record.ManifestFile.Sha256)));
            var deploy = new GameDataDeploy(schema, log, live);
            var interning = new Interning();
            var contents = await SealedInstances.OpenAsync(manifest, stored, live.Instances.Concat(live.ClaimableInstances));
            var liveNow = ByTemplate(live.Instances, contents, deploy, interning);
            var claimable = ByTemplate(live.ClaimableInstances, contents, deploy, interning);
            // The manifest leaves out a template whose instances are all from campaigns.
            foreach (var template in manifest.Templates.Select(listed => listed.Id).Union(contents.Values.Select(content => content.Template)))
            {
                if (!(deploy.Table(template) is { } table))
                    continue;
                var rows = liveNow[template].Select(opened => opened.Row).ToList();
                foreach (var part in manifest.PartsOf(template))
                {
                    await Threads.Pause();
                    using var text = new StreamReader(new FileStream(
                        stored(part.Sha256), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan));
                    await ReadPartAsync(text, template, part.Part, deploy, rows, interning);
                }
                await FillAsync(table, rows);
                table.Give(liveNow[template], claimable[template]);
            }
            return deploy.Snapshot(record);
        }

        static ILookup<long, OpenedInstance> ByTemplate(
            IEnumerable<GivenInstance> given, Dictionary<long, SealedContent> contents, GameDataDeploy deploy, Interning interning) =>
            given
                .Join(contents, instance => instance.Instance, content => content.Key,
                    (instance, content) => (Content: content.Value, instance.EndTime))
                .ToLookup(opened => opened.Content.Template, opened => new OpenedInstance
                {
                    Row = ReadInstance(opened.Content, deploy, interning),
                    EndTime = opened.EndTime,
                });

        static async Task FillAsync(GameDataTable table, List<GameDataRow> rows)
        {
            if (!InOrder(rows))
                rows.Sort((a, b) => a.Number.CompareTo(b.Number));
            table.Start(rows.Count);
            for (var i = 0; i < rows.Count; i++)
            {
                table.Add(rows[i]);
                if ((i + 1) % RowsBetweenPauses == 0)
                    await Threads.Pause();
            }
        }

        public static async Task ReadPartAsync(
            TextReader text, long template, int part, GameDataDeploy deploy, List<GameDataRow> rows, Interning interning)
        {
            var reader = new JsonTextReader(text)
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double,
                PropertyNameTable = interning.Names,
            };
            try
            {
                await new PartReader(reader, template, part, deploy, interning).ReadAsync(rows);
            }
            catch (JsonException)
            {
                throw GameDataManifest.Unreadable();
            }
        }

        public static GameDataRow ReadRecord(long template, JObject data, Interning interning)
        {
            using var reader = data.CreateReader();
            return new PartReader(reader, template, 0, null, interning).Record();
        }

        static GameDataRow ReadInstance(SealedContent content, GameDataDeploy deploy, Interning interning)
        {
            using var reader = content.Instance.CreateReader();
            return new PartReader(reader, content.Template, 0, deploy, interning).Instance();
        }

        static bool InOrder(List<GameDataRow> rows)
        {
            for (var i = 1; i < rows.Count; i++)
                if (rows[i - 1].Number > rows[i].Number)
                    return false;
            return true;
        }

        // Holds each parameter ID, and each set of them, once per deploy.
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

        sealed class PartReader
        {
            readonly JsonReader reader;
            readonly long template;
            readonly int part;
            readonly GameDataDeploy deploy;
            readonly Interning interning;
            readonly List<Scratch> scratch = new List<Scratch>(); // by nesting depth
            int depth; // of the next row

            public PartReader(JsonReader reader, long template, int part, GameDataDeploy deploy, Interning interning)
            {
                this.reader = reader;
                this.template = template;
                this.part = part;
                this.deploy = deploy;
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
                    rows.Add(Row(null, null, true));
                    if (++read % RowsBetweenPauses == 0)
                        await Threads.Pause();
                }
            }

            public GameDataRow Instance()
            {
                Expect(Next(), JsonToken.StartObject);
                return Row(null, null, true);
            }

            public GameDataRow Record()
            {
                Expect(Next(), JsonToken.StartObject);
                return Row(null, null, false);
            }

            // numbered: an instance. Otherwise a component, or a player's record when instance is null.
            GameDataRow Row(GameDataRow instance, string path, bool numbered)
            {
                if (scratch.Count == depth)
                    scratch.Add(new Scratch());
                var values = scratch[depth++];
                values.Count = 0;
                var row = new GameDataRow(template, deploy, instance, path);
                long? number = null;
                while (Next() == JsonToken.PropertyName)
                {
                    var id = (string)reader.Value;
                    Next();
                    if (numbered && id == "id")
                        number = Integer();
                    else if (Value(instance ?? row, path, id) is { } value)
                        values.Add(id, value);
                }
                if (numbered && number == null)
                    throw GameDataManifest.Unreadable();
                if (numbered)
                    foreach (var changed in deploy.Live.ByInstance[number.Value])
                        values.Set(changed.Parameter, Changed(changed, row));
                values.Sort();
                var held = new object[values.Count];
                Array.Copy(values.Values, held, values.Count);
                row.Fill(number ?? 0, interning.Set(values.Ids, values.Count), held);
                depth--;
                return row;
            }

            object Changed(LiveValue changed, GameDataRow row)
            {
                if (changed.Value == null)
                    return null;
                using var json = changed.Value.CreateReader();
                var parts = new PartReader(json, template, part, deploy, interning);
                parts.Next();
                return parts.Value(row, null, changed.Parameter);
            }

            object Value(GameDataRow instance, string parent, string id)
            {
                switch (reader.TokenType)
                {
                    case JsonToken.String:
                    case JsonToken.Boolean:
                    case JsonToken.Float:
                        return reader.Value;
                    case JsonToken.Integer:
                        // Over 64 bits.
                        return reader.Value is BigInteger big ? (double)big : reader.Value;
                    case JsonToken.Null:
                        return null;
                    case JsonToken.StartObject:
                        return Row(instance, parent == null ? id : interning.ComponentPath(parent, id), false);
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

            JsonToken Next() => reader.Read() ? reader.TokenType : throw GameDataManifest.Unreadable();

            static void Expect(JsonToken token, JsonToken expected)
            {
                if (token != expected)
                    throw GameDataManifest.Unreadable();
            }
        }

        // A row's values before they are sorted.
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

            /// <summary>Replaces the value under the ID, or removes it with null.</summary>
            public void Set(string id, object value)
            {
                var index = Array.IndexOf(Ids, id, 0, Count);
                if (index >= 0)
                {
                    Count--;
                    (Ids[index], Values[index]) = (Ids[Count], Values[Count]);
                }
                if (value != null)
                    Add(id, value);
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
}
