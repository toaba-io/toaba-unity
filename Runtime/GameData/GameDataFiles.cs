using System;
using System.Globalization;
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
        public string Id;
        public GameDataChange Change;
        public string MinClientVersion;
        public GameDataFile Manifest;

        public static GameDataBookmark Read(ApiResponse response)
        {
            var bookmark = response.Data<GameDataBookmark>();
            if (bookmark?.Change?.Id == null || GameDataRecord.Time(bookmark.Change.DeployTime) == null
                || !(bookmark.Manifest?.IsValid ?? false))
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the game data's bookmark.");
            return bookmark;
        }
    }

    [Preserve]
    internal sealed class GameDataChange
    {
        public string Id;
        public string DeployTime;
    }

    [Preserve]
    internal sealed class GameDataFile
    {
        public string Sha256;
        public long SizeBytes;

        public bool IsValid => Manifest.IsSha256(Sha256) && SizeBytes >= 0;
    }

    // A deploy's manifest file: the parts of each template's instances.
    [Preserve]
    internal sealed class GameDataManifest
    {
        public const int KnownFormat = 1;

        public int Format;
        public string Change;
        public GameDataTemplate[] Templates;
        public GameDataFile Definitions;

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
            if (manifest?.Format != KnownFormat)
                throw UpdateSdk();
            var valid = manifest.Change != null && (manifest.Definitions?.IsValid ?? false) && manifest.Templates != null
                && manifest.Templates.All(template => template?.Parts != null && template.Parts.All(part => part?.IsValid ?? false));
            return valid ? manifest : throw Unreadable();
        }

        public static ToabaException UpdateSdk() => new ToabaException(
            ErrorCodes.UnexpectedResponse, "This version of the SDK can't read the game data. Update the SDK.");

        public static ToabaException Unreadable() => new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read the game data.");
    }

    [Preserve]
    internal sealed class GameDataTemplate
    {
        public long Id;
        public GameDataPartFile[] Parts;
    }

    [Preserve]
    internal sealed class GameDataPartFile
    {
        public int Part;
        public int Count;
        public string Sha256;
        public long SizeBytes;

        public bool IsValid => Manifest.IsSha256(Sha256) && SizeBytes >= 0;
    }

    // A deploy on the device: the files it uses, its manifest first, and what the bookmark said of it.
    [Preserve]
    internal sealed class GameDataRecord : Manifest
    {
        public string Change;
        public string DeployTime;
        public string ManifestSha256;
        public string DefinitionsSha256;

        protected override bool IsValid => base.IsValid && Change != null && Time(DeployTime) != null
            && IsSha256(ManifestSha256) && IsSha256(DefinitionsSha256);

        public static DateTimeOffset? Time(string text) =>
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                ? time
                : (DateTimeOffset?)null;
    }
}
