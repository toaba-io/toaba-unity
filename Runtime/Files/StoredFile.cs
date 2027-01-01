using System.Text.RegularExpressions;
using UnityEngine.Scripting;

namespace Toaba
{
    [Preserve]
    internal class StoredFile
    {
        static readonly Regex Hash = new Regex("^[0-9a-f]{64}\\z");

        public string Sha256;
        public long SizeBytes;

        // The hash becomes a file name on the device.
        public bool IsValid() => IsSha256(Sha256) && SizeBytes >= 0;

        /// <summary>For error messages.</summary>
        public virtual string Label() => Sha256;

        public static bool IsSha256(string value) => value != null && Hash.IsMatch(value);
    }
}
