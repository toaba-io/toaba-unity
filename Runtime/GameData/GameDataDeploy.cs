using System;
using System.Collections.Generic;

namespace Toaba
{
    // What the rows of one deploy share while it is read: the table each registered type reads its
    // template into, where references resolve, and the log that warns once per template and parameter.
    internal sealed class GameDataDeploy
    {
        readonly Dictionary<long, GameDataTable> byTemplate = new Dictionary<long, GameDataTable>();
        readonly Dictionary<Type, GameDataTable> byType = new Dictionary<Type, GameDataTable>();
        readonly string refusal;
        readonly Action<string> log;
        readonly HashSet<(long, string, string)> logged = new HashSet<(long, string, string)>();

        /// <param name="schema">What generated code registered, or null.</param>
        /// <param name="log">Where warnings about reads go.</param>
        public GameDataDeploy(GameDataRegistration schema, Action<string> log)
        {
            foreach (var type in schema?.Types ?? Array.Empty<GameDataType>())
                byTemplate[type.Template] = byType[type.Type] = type.NewTable();
            refusal = schema?.Refusal;
            this.log = log;
        }

        /// <summary>The table a template's instances are read into, or null when no registered type reads it.</summary>
        public GameDataTable Table(long template) => byTemplate.TryGetValue(template, out var table) ? table : null;

        /// <summary>The documents of a type, or null when no registered type is it.</summary>
        public GameDataDocumentTable<T> Documents<T>() where T : GameDataDocument =>
            byType.TryGetValue(typeof(T), out var table) ? (GameDataDocumentTable<T>)table : null;

        public InvalidOperationException NotRegistered(Type type) => GameDataSnapshot.NotRegistered(type, byType.Count, refusal);

        /// <summary>The deploy's typed objects, once read.</summary>
        public GameDataSnapshot Snapshot(string manifestSha256, string change, DateTimeOffset deployTime, string definitionsSha256) =>
            new GameDataSnapshot(manifestSha256, change, deployTime, definitionsSha256, byType, refusal);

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
