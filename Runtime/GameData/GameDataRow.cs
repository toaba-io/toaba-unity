using System;
using System.Collections.Generic;

namespace Toaba
{
    /// <summary>One instance's values, or a component's, keyed by parameter ID.</summary>
    public sealed class GameDataRow
    {
        /// <summary>
        /// A row with no values: what a required component that the data lacks reads as. Its reads
        /// never warn: the missing component already did.
        /// </summary>
        public static GameDataRow Empty { get; } = new GameDataRow(0, null, null, null);

        readonly long template;
        readonly GameDataWarnings warnings;
        readonly GameDataRow instance; // the instance a component belongs to
        readonly string path; // the component's parameter IDs from the instance, joined by "."
        string[] ids = Array.Empty<string>(); // in ordinal order
        object[] values = Array.Empty<object>();

        /// <summary>The instance's number; 0 for a component's row.</summary>
        public long Number { get; private set; }

        internal GameDataRow(long template, GameDataWarnings warnings, GameDataRow instance, string path)
        {
            this.template = template;
            this.warnings = warnings;
            this.instance = instance;
            this.path = path;
        }

        // Values are a string, a long, a double, a bool, a component's row or an object[] of values.
        internal void Fill(long number, List<(string Id, object Value)> parameters)
        {
            parameters.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            var filledIds = new string[parameters.Count];
            var filledValues = new object[parameters.Count];
            for (var i = 0; i < parameters.Count; i++)
                (filledIds[i], filledValues[i]) = parameters[i];
            Number = number;
            ids = filledIds;
            values = filledValues;
        }

        /// <summary>The value under the parameter ID, absent when the row has none.</summary>
        public GameDataValue Value(string parameterId)
        {
            var index = parameterId == null ? -1 : Array.BinarySearch(ids, parameterId, StringComparer.Ordinal);
            return new GameDataValue(index < 0 ? null : values[index], this, parameterId);
        }

        /// <summary>The same, logging a warning when the value is absent: the parameter is required.</summary>
        public GameDataValue Required(string parameterId)
        {
            var value = Value(parameterId);
            if (value.Absent)
                Warn(parameterId, "is required and has no value");
            return value;
        }

        internal void Warn(string parameterId, string problem) =>
            warnings?.Warn(template, (instance ?? this).Number, path == null ? parameterId : path + "." + parameterId, problem);
    }

    // Logs a problem with a read once per template and parameter of the deploy the rows belong to.
    internal sealed class GameDataWarnings
    {
        readonly Action<string> log;
        readonly HashSet<(long, string)> logged = new HashSet<(long, string)>();

        public GameDataWarnings(Action<string> log) => this.log = log;

        public void Warn(long template, long instance, string parameter, string problem)
        {
            lock (logged)
                if (!logged.Add((template, parameter)))
                    return;
            log?.Invoke($"Game data of template {template}, instance {instance}: parameter {parameter} {problem}.");
        }
    }
}
