using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    // The tables of one deploy. Warns once per template and parameter.
    internal sealed class GameDataDeploy
    {
        readonly Dictionary<long, GameDataTable> byTemplate = new Dictionary<long, GameDataTable>();
        readonly Dictionary<Type, GameDataTable> byType = new Dictionary<Type, GameDataTable>();
        readonly Dictionary<Type, IGameDataDocuments[]> documents; // by document type, and by each interface it implements
        readonly string refusal;
        readonly Action<string> log;
        readonly ConcurrentDictionary<(long, string, string), bool> logged = new ConcurrentDictionary<(long, string, string), bool>();

        public LiveValues Live { get; }

        public GameDataDeploy(GameDataRegistration schema, Action<string> log, LiveValues live)
        {
            Live = live;
            foreach (var type in schema?.Types ?? Array.Empty<GameDataType>())
                if (type.NewTable() is { } table)
                    byTemplate[type.Template] = byType[type.Type] = table;
            documents = byType
                .Where(entry => entry.Value is IGameDataDocuments)
                .SelectMany(entry => entry.Key.GetInterfaces().Prepend(entry.Key).Select(key => (Key: key, Table: (IGameDataDocuments)entry.Value)))
                .GroupBy(entry => entry.Key, entry => entry.Table)
                .ToDictionary(tables => tables.Key, tables => tables.ToArray());
            refusal = schema?.Refusal;
            this.log = log;
        }

        /// <summary>Null when no registered type reads the template.</summary>
        public GameDataTable Table(long template) => byTemplate.TryGetValue(template, out var table) ? table : null;

        public GameDataTable Registered(Type type) => byType.TryGetValue(type, out var table) ? table : throw NotRegistered(type);

        /// <summary>The tables of a document type or of an interface; null for none.</summary>
        public IGameDataDocuments[] Documents(Type type) => documents.TryGetValue(type, out var tables) ? tables : null;

        public InvalidOperationException NotRegistered(Type type) =>
            new InvalidOperationException(
                refusal
                ?? (byType.Count == 0
                    ? "No generated game data code is registered. Generate the game data code."
                    : $"{type.Name} isn't a registered game data type. Generated game data code registers its types as the game starts; " +
                      "a type registered later is read from the next deploy the game moves to."));

        public GameDataSnapshot Snapshot(GameDataRecord record) => new GameDataSnapshot(record, this);

        /// <param name="held">What the value holds, or null when a required value is absent.</param>
        public void Warn(long template, long instance, string path, string parameterId, string expected, string held)
        {
            if (!logged.TryAdd((template, path, parameterId), true))
                return;
            var name = Table(template)?.Type.Label ?? template.ToString();
            log?.Invoke($"Game data of template {name}, instance {instance}: {GameDataRow.Problem(path, parameterId, expected, held)}.");
        }
    }
}
