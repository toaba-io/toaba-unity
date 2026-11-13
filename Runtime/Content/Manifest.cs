using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // The files of a release, as Toaba lists them and as a set keeps them on the device.
    [Preserve]
    internal sealed class Manifest
    {
        const int KnownFormat = 1;
        static readonly Regex Hash = new Regex("^[0-9a-f]{64}\\z");

        public int Format;
        public ManifestEntry[] Entries;

        /// <summary>The ETag Toaba served the manifest with.</summary>
        public string Etag;

        Dictionary<string, ManifestEntry> byPath;

        // A hash names a file on the device, so one that isn't a hash is refused.
        bool IsValid => Entries != null && Entries.All(entry =>
            entry?.Path != null && entry.SizeBytes >= 0 && entry.Sha256 != null && Hash.IsMatch(entry.Sha256));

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

        /// <summary>The manifest saved in <paramref name="file"/>, or null when there's none to read.</summary>
        public static Manifest Load(string file)
        {
            try
            {
                var manifest = File.Exists(file) ? Json.Deserialize<Manifest>(File.ReadAllText(file)) : null;
                return manifest?.Format == KnownFormat && manifest.IsValid ? manifest : null;
            }
            catch (Exception error) when (error is IOException || error is JsonException || error is UnauthorizedAccessException)
            {
                return null;
            }
        }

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

        public void Save(string file) => File.WriteAllText(file, Json.Serialize(this));
    }

    [Preserve]
    internal sealed class ManifestEntry
    {
        public string Path;
        public string Sha256;
        public long SizeBytes;
    }
}
