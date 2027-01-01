using System;

namespace Toaba
{
    /// <summary>The values of an instance or component by parameter ID, for generated game data code.</summary>
    public sealed class GameDataRow
    {
        /// <summary>Stands in for a missing required component. Its reads don't warn again.</summary>
        public static GameDataRow Empty { get; } = new GameDataRow(0, null, null, null);

        readonly long template;
        readonly GameDataRow instance; // of a component
        readonly string path; // of a component: its parameter IDs joined by "."
        string[] ids = Array.Empty<string>(); // sorted ordinally
        object[] values = Array.Empty<object>();

        /// <summary>The instance's number; 0 for a component's row.</summary>
        public long Number { get; private set; }

        /// <summary>Null for a player's record.</summary>
        internal GameDataDeploy Deploy { get; }

        // Set on a player's record, for its warnings.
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

        // A value is a string, long, double, bool, GameDataRow or object[] of values.
        internal void Fill(long number, string[] ids, object[] values)
        {
            Number = number;
            this.ids = ids;
            this.values = values;
        }

        /// <summary>The value of a parameter; absent when there is none.</summary>
        public GameDataValue Value(string parameterId)
        {
            var index = parameterId == null ? -1 : Array.BinarySearch(ids, parameterId, StringComparer.Ordinal);
            return new GameDataValue(index < 0 ? null : values[index], this, parameterId);
        }

        /// <summary>The value of a required parameter. Warns when it is absent.</summary>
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
