using System;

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
        readonly GameDataRow instance; // the instance a component belongs to
        readonly string path; // the component's parameter IDs from the instance, joined by "."
        string[] ids = Array.Empty<string>(); // in ordinal order
        object[] values = Array.Empty<object>();

        /// <summary>The instance's number; 0 for a component's row.</summary>
        public long Number { get; private set; }

        /// <summary>The deploy the row belongs to, where its references resolve and its reads warn; null for none.</summary>
        internal GameDataDeploy Deploy { get; }

        // A player's record's: where its reads of a value of another type warn, its template's name and its key.
        internal Action<string> Log;
        internal string TemplateName;
        internal string Key;

        internal GameDataRow(long template, GameDataDeploy deploy, GameDataRow instance, string path)
        {
            this.template = template;
            Deploy = deploy;
            this.instance = instance;
            this.path = path;
        }

        // Values are a string, a long, a double, a bool, a component's row or an object[] of values.
        internal void Fill(long number, string[] ids, object[] values)
        {
            Number = number;
            this.ids = ids;
            this.values = values;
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
                Warn(parameterId, "a value", null);
            return value;
        }

        internal void Warn(string parameterId, string expected, string held)
        {
            var owner = instance ?? this;
            if (Deploy != null)
                Deploy.Warn(template, owner.Number, path, parameterId, expected, held);
            else if (owner.Log != null && held != null)
            {
                var record = owner.Key == "" ? "" : $", record \"{owner.Key}\"";
                owner.Log($"Player data of template {owner.TemplateName} ({template}){record}: {Problem(path, parameterId, expected, held)}.");
            }
        }

        internal static string Problem(string path, string parameterId, string expected, string held)
        {
            var parameter = path == null ? parameterId : path + "." + parameterId;
            return held == null
                ? $"parameter {parameter} is required and has no value"
                : $"parameter {parameter} holds {held} where {expected} was expected";
        }
    }
}
