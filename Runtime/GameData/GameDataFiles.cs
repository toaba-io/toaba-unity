using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    [Preserve]
    internal sealed class GameDataChannel
    {
        public GameDataBookmark Bookmark;

        public static GameDataChannel Read(ApiResponse response)
        {
            var channel = response.Data<GameDataChannel>();
            if (channel?.Bookmark?.Id == null || !(channel.Bookmark.Manifest?.IsValid() ?? false))
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the game data's channel.");
            return channel;
        }
    }

    [Preserve]
    internal sealed class GameDataBookmark
    {
        public string Id;
        public string MinClientVersion;
        public StoredFile Manifest;
    }

    [Preserve]
    internal sealed class GameDataManifest
    {
        const int KnownFormat = 1;

        public int Format;
        public string Change;
        public GameDataTemplate[] Templates;
        public StoredFile[] Sealed = Array.Empty<StoredFile>();
        public StoredFile Definitions;

        public IEnumerable<StoredFile> Parts() => Templates.SelectMany(template => template.Parts).Concat(Sealed);

        public IEnumerable<GameDataPartFile> PartsOf(long template) =>
            Templates.Where(listed => listed.Id == template).SelectMany(listed => listed.Parts);

        public static GameDataManifest Read(string json)
        {
            GameDataManifest manifest;
            try
            {
                manifest = Json.Deserialize<GameDataManifest>(json);
            }
            catch (JsonException)
            {
                throw Unreadable();
            }
            RequireFormat(manifest?.Format);
            var valid = manifest.Change != null && (manifest.Definitions?.IsValid() ?? false) && manifest.Templates != null
                && manifest.Templates.All(template => template?.Parts != null) && manifest.Parts().All(part => part?.IsValid() ?? false);
            return valid ? manifest : throw Unreadable();
        }

        public static void RequireFormat(long? format)
        {
            if (format != KnownFormat)
                throw new ToabaException(
                    ErrorCodes.UnexpectedResponse, "This version of the SDK can't read the game data. Update the SDK.");
        }

        public static ToabaException Unreadable() => new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the game data.");
    }

    [Preserve]
    internal sealed class GameDataTemplate
    {
        public long Id;
        public GameDataPartFile[] Parts;
    }

    [Preserve]
    internal sealed class GameDataPartFile : StoredFile
    {
        public int Part;
    }

    // A deploy on the device.
    [Preserve]
    internal sealed class GameDataRecord
    {
        public string Channel;
        public string Bookmark;
        public StoredFile ManifestFile;

        /// <summary>Null until read.</summary>
        [JsonIgnore]
        public GameDataManifest Manifest;

        /// <summary>Only the manifest file's until the manifest is read.</summary>
        public IEnumerable<string> Hashes() =>
            Manifest == null ? new[] { ManifestFile.Sha256 } : Manifest.Parts().Prepend(ManifestFile).Select(file => file.Sha256);

        public GameDataRecord Relabeled(string channel, string bookmark) =>
            new GameDataRecord { Channel = channel, Bookmark = bookmark, ManifestFile = ManifestFile, Manifest = Manifest };
    }
}
