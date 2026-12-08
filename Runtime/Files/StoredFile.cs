using System.Text.RegularExpressions;
using UnityEngine.Scripting;

namespace Toaba
{
    // A file named by the SHA-256 of its bytes, as a list of files to download gives it.
    [Preserve]
    internal class StoredFile
    {
        static readonly Regex Hash = new Regex("^[0-9a-f]{64}\\z");

        public string Sha256;
        public long SizeBytes;

        // A hash names a file on the device, so one that isn't a hash is refused.
        public bool IsValid() => IsSha256(Sha256) && SizeBytes >= 0;

        /// <summary>What an error about the file calls it.</summary>
        public virtual string Label() => Sha256;

        public static bool IsSha256(string value) => value != null && Hash.IsMatch(value);
    }
}
