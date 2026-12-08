using System.Collections.Generic;
using System.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // The files of a release, as Toaba lists them and as a set keeps them on the device.
    [Preserve]
    internal sealed class Manifest
    {
        const int KnownFormat = 1;

        public int Format;
        public ManifestEntry[] Entries;

        /// <summary>The ETag Toaba served the manifest with.</summary>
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

        /// <summary>A manifest a set saved, or null when it isn't one this SDK reads.</summary>
        public static Manifest Checked(Manifest manifest) =>
            manifest?.Format == KnownFormat && manifest.IsValid ? manifest : null;

        /// <summary>The entry of a path, or null when the release doesn't have it.</summary>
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
