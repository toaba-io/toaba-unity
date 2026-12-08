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

        internal void Warn(string parameterId, string expected, string held) =>
            warnings?.Warn(template, (instance ?? this).Number, path, parameterId, expected, held);
    }

    // Where reads report a problem with the data.
    internal abstract class GameDataWarnings
    {
        /// <param name="path">The component's parameter IDs from the instance, joined by ".", or null.</param>
        /// <param name="expected">What the read expected, such as "a 32-bit integer".</param>
        /// <param name="held">What the value holds, such as "a text", or null when a required value is absent.</param>
        public abstract void Warn(long template, long instance, string path, string parameterId, string expected, string held);
    }
}
