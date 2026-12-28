using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    // What the rows of one deploy share while it is read: the table each registered type reads its
    // template into, where references resolve, and the log that warns once per template and parameter.
    internal sealed class GameDataDeploy
    {
        readonly Dictionary<long, GameDataTable> byTemplate = new Dictionary<long, GameDataTable>();
        readonly Dictionary<Type, GameDataTable> byType = new Dictionary<Type, GameDataTable>();
        readonly Dictionary<Type, IGameDataDocuments[]> documents; // by document type, and by each interface it implements
        readonly string refusal;
        readonly Action<string> log;
        readonly ConcurrentDictionary<(long, string, string), bool> logged = new ConcurrentDictionary<(long, string, string), bool>();

        /// <summary>What live campaigns change, with which the deploy was read.</summary>
        public LiveValues Live { get; }

        /// <param name="schema">What generated code registered, or null.</param>
        /// <param name="log">Where warnings about reads go.</param>
        /// <param name="live">What live campaigns change.</param>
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

        /// <summary>The table a template's instances are read into, or null when no registered type reads it.</summary>
        public GameDataTable Table(long template) => byTemplate.TryGetValue(template, out var table) ? table : null;

        /// <summary>The table of a registered type.</summary>
        /// <exception cref="InvalidOperationException">When no registered type is <paramref name="type"/>.</exception>
        public GameDataTable Registered(Type type) => byType.TryGetValue(type, out var table) ? table : throw NotRegistered(type);

        /// <summary>The table of a document type, or the tables of the types that implement an interface; null for none.</summary>
        public IGameDataDocuments[] Documents(Type type) => documents.TryGetValue(type, out var tables) ? tables : null;

        /// <summary>Why the deploy has no table of a type.</summary>
        public InvalidOperationException NotRegistered(Type type) =>
            new InvalidOperationException(
                refusal
                ?? (byType.Count == 0
                    ? "No generated game data code is registered. Generate the game data code."
                    : $"{type.Name} isn't a registered game data type. Generated game data code registers its types as the game starts; " +
                      "a type registered later is read from the next deploy the game moves to."));

        /// <summary>The deploy's typed objects, once read.</summary>
        public GameDataSnapshot Snapshot(GameDataRecord record) => new GameDataSnapshot(record, this);

        /// <param name="path">The component's parameter IDs from the instance, joined by ".", or null.</param>
        /// <param name="expected">What the read expected, such as "a 32-bit integer".</param>
        /// <param name="held">What the value holds, such as "a text", or null when a required value is absent.</param>
        public void Warn(long template, long instance, string path, string parameterId, string expected, string held)
        {
            if (!logged.TryAdd((template, path, parameterId), true))
                return;
            var name = Table(template)?.Type.Label ?? template.ToString();
            log?.Invoke($"Game data of template {name}, instance {instance}: {GameDataRow.Problem(path, parameterId, expected, held)}.");
        }
    }
}
