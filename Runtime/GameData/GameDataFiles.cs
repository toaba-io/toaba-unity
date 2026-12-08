using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // What a bookmark serves, as Toaba answers it.
    [Preserve]
    internal sealed class GameDataBookmark
    {
        public GameDataChange Change;
        public string MinClientVersion;
        public StoredFile Manifest;

        [JsonIgnore]
        public DateTimeOffset DeployTime;

        public static GameDataBookmark Read(ApiResponse response)
        {
            var bookmark = response.Data<GameDataBookmark>();
            if (!(Json.Time(bookmark?.Change?.DeployTime) is { } deployTime) || !(bookmark.Manifest?.IsValid() ?? false))
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the game data's bookmark.");
            bookmark.DeployTime = deployTime;
            return bookmark;
        }
    }

    [Preserve]
    internal sealed class GameDataChange
    {
        public string DeployTime;
    }

    // A deploy's manifest file: the parts of each template's instances.
    [Preserve]
    internal sealed class GameDataManifest
    {
        const int KnownFormat = 1;

        public int Format;
        public string Change;
        public GameDataTemplate[] Templates;
        public StoredFile Definitions;

        public IEnumerable<StoredFile> Parts() => Templates.SelectMany(template => template.Parts);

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
                && manifest.Templates.All(template => template?.Parts != null && template.Parts.All(part => part?.IsValid() ?? false));
            return valid ? manifest : throw Unreadable();
        }

        /// <summary>Refuses the files of a format this SDK can't read.</summary>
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

    // A deploy on the device: its manifest and when it was deployed.
    [Preserve]
    internal sealed class GameDataRecord
    {
        public StoredFile ManifestFile;
        public DateTimeOffset DeployTime;

        /// <summary>The manifest, once read.</summary>
        [JsonIgnore]
        public GameDataManifest Manifest;

        /// <summary>The hashes of the deploy's files, once its manifest is read.</summary>
        public IEnumerable<string> Hashes() => Manifest.Parts().Prepend(ManifestFile).Select(file => file.Sha256);
    }
}
