using System;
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
        readonly HashSet<(long, string, string)> logged = new HashSet<(long, string, string)>();

        /// <param name="schema">What generated code registered, or null.</param>
        /// <param name="log">Where warnings about reads go.</param>
        public GameDataDeploy(GameDataRegistration schema, Action<string> log)
        {
            foreach (var type in schema?.Types ?? Array.Empty<GameDataType>())
                byTemplate[type.Template] = byType[type.Type] = type.NewTable();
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
        public GameDataSnapshot Snapshot(string manifestSha256, string change, DateTimeOffset deployTime, string definitionsSha256) =>
            new GameDataSnapshot(manifestSha256, change, deployTime, definitionsSha256, this);

        /// <param name="path">The component's parameter IDs from the instance, joined by ".", or null.</param>
        /// <param name="expected">What the read expected, such as "a 32-bit integer".</param>
        /// <param name="held">What the value holds, such as "a text", or null when a required value is absent.</param>
        public void Warn(long template, long instance, string path, string parameterId, string expected, string held)
        {
            lock (logged)
                if (!logged.Add((template, path, parameterId)))
                    return;
            var name = Table(template)?.Type.Label ?? template.ToString();
            var parameter = path == null ? parameterId : path + "." + parameterId;
            log?.Invoke(held == null
                ? $"Game data of template {name}, instance {instance}: parameter {parameter} is required and has no value."
                : $"Game data of template {name}, instance {instance}: parameter {parameter} holds {held} where {expected} was expected.");
        }
    }
}
