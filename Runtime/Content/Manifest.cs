using System.Collections.Generic;
using System.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    [Preserve]
    internal sealed class Manifest
    {
        const int KnownFormat = 1;

        public int Format;
        public ManifestEntry[] Entries;

        public string Etag;

        Dictionary<string, ManifestEntry> byPath;

        bool IsValid => Entries != null && Entries.All(entry => entry?.Path != null && entry.IsValid());

        public IEnumerable<string> Hashes() => Entries.Select(entry => entry.Sha256);

        public static Manifest Read(ApiResponse response)
        {
            var manifest = response.Data<Manifest>();
            if (manifest?.Format != KnownFormat)
                throw new ToabaException(
                    ErrorCodes.UnexpectedResponse, "This version of the SDK can't read the content's manifest. Update the SDK.");
            if (!manifest.IsValid)
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the content's manifest.");
            manifest.Etag = response.ETag;
            return manifest;
        }

        /// <summary>Null when this SDK can't read the saved manifest.</summary>
        public static Manifest Checked(Manifest manifest) =>
            manifest?.Format == KnownFormat && manifest.IsValid ? manifest : null;

        public ManifestEntry Find(string path)
        {
            if (byPath == null)
            {
                byPath = new Dictionary<string, ManifestEntry>();
                foreach (var entry in Entries)
                    byPath[entry.Path] = entry;
            }
            return byPath.TryGetValue(path, out var found) ? found : null;
        }
    }

    [Preserve]
    internal sealed class ManifestEntry : StoredFile
    {
        public string Path;

        public override string Label() => Path;
    }
}
