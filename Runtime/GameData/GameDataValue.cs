using System;
using System.Collections.Generic;
using System.Globalization;

namespace Toaba
{
    /// <summary>
    /// One published value. Each read answers null when the value is absent, and null with a
    /// warning when it holds another type.
    /// </summary>
    public readonly struct GameDataValue
    {
        const long MaxSeconds = long.MaxValue / TimeSpan.TicksPerSecond;
        static readonly string[] TimeFormats = { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" };

        readonly object value;
        readonly GameDataRow row;
        readonly string parameterId;

        internal GameDataValue(object value, GameDataRow row, string parameterId)
        {
            this.value = value;
            this.row = row;
            this.parameterId = parameterId;
        }

        public bool Absent => value == null;

        /// <summary>The deploy the value belongs to, or null.</summary>
        internal GameDataDeploy Deploy => row?.Deploy;

        public string Text() => value is string text ? text : Mismatch<string>("a text");

        public int? Integer() => value is long number && number >= int.MinValue && number <= int.MaxValue
            ? (int)number
            : Mismatch<int?>("a 32-bit integer");

        /// <summary>An integer reads as a decimal.</summary>
        public double? Decimal() => value switch
        {
            double number => number,
            long number => number,
            _ => Mismatch<double?>("a decimal"),
        };

        public bool? Boolean() => value is bool boolean ? boolean : Mismatch<bool?>("a boolean");

        /// <summary>A date and time in RFC 3339, as UTC.</summary>
        public DateTime? Time() =>
            value is string text && DateTimeOffset.TryParseExact(
                text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                ? time.UtcDateTime
                : Mismatch<DateTime?>("a date and time");

        /// <summary>Whole seconds.</summary>
        public TimeSpan? Duration() => value is long seconds && seconds >= -MaxSeconds && seconds <= MaxSeconds
            ? TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond)
            : Mismatch<TimeSpan?>("a duration");

        /// <summary>A value set's value, as its ID.</summary>
        public string Choice() => value is string id ? id : Mismatch<string>("a value set's value");

        /// <summary>The number of the instance referred to.</summary>
        public long? Reference() => value is long number ? number : Mismatch<long?>("a reference");

        public GameDataRow Component() => value is GameDataRow component ? component : Mismatch<GameDataRow>("a component");

        /// <summary>The list's values, empty when absent; never null.</summary>
        public IReadOnlyList<GameDataValue> List()
        {
            if (!(value is object[] items))
                return Mismatch<GameDataValue[]>("a list") ?? Array.Empty<GameDataValue>();
            var list = new GameDataValue[items.Length];
            for (var i = 0; i < items.Length; i++)
                list[i] = new GameDataValue(items[i], row, parameterId);
            return list;
        }

        T Mismatch<T>(string expected)
        {
            if (value != null)
                row?.Warn(parameterId, expected, Describe(value));
            return default;
        }

        static string Describe(object value) => value switch
        {
            string _ => "a text",
            long _ => "an integer",
            double _ => "a decimal",
            bool _ => "a boolean",
            GameDataRow _ => "a component",
            _ => "a list",
        };
    }
}
