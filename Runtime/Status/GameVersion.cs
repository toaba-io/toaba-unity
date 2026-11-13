using System;
using System.Text.RegularExpressions;

namespace Toaba
{
    internal static class GameVersion
    {
        static readonly Regex LeadingNumbers = new Regex("^[vV]?([0-9]+(\\.[0-9]+)*)");

        // Leading numbers after an optional "v"; a missing one is 0. A version with none is never below.
        public static bool IsBelow(string version, string minimum)
        {
            var current = Numbers(version);
            var required = Numbers(minimum);
            if (current == null || required == null)
                return false;
            for (var i = 0; i < Math.Max(current.Length, required.Length); i++)
            {
                var order = Compare(i < current.Length ? current[i] : "0", i < required.Length ? required[i] : "0");
                if (order != 0)
                    return order < 0;
            }
            return false;
        }

        static string[] Numbers(string version)
        {
            var match = LeadingNumbers.Match(version ?? "");
            return match.Success ? match.Groups[1].Value.Split('.') : null;
        }

        static int Compare(string a, string b)
        {
            a = a.TrimStart('0');
            b = b.TrimStart('0');
            return a.Length != b.Length ? a.Length - b.Length : string.CompareOrdinal(a, b);
        }
    }
}
