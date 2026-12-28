using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // Opens the instances that are only in campaigns. A deploy's files hold each encrypted with its own key.
    internal static class SealedInstances
    {
        /// <summary>The instances given, by number, without those the deploy doesn't have.</summary>
        /// <param name="stored">Where the file with a SHA-256 is.</param>
        public static async Task<Dictionary<long, SealedContent>> OpenAsync(
            GameDataManifest manifest, Func<string, string> stored, IEnumerable<GivenInstance> given)
        {
            var keys = given.ToDictionary(instance => instance.Instance, instance => instance.Key);
            var opened = new Dictionary<long, SealedContent>();
            foreach (var file in manifest.Sealed)
            {
                if (opened.Count == keys.Count)
                    break;
                await Threads.Pause();
                foreach (var instance in Instances(File.ReadAllBytes(stored(file.Sha256)), file.Sha256))
                    if (keys.TryGetValue(instance.Id, out var key))
                        opened[instance.Id] = Open(instance, key);
            }
            return opened;
        }

        static SealedInstance[] Instances(byte[] file, string sha256)
        {
            if (Crypto.Hex(Crypto.Sha256(file)) != sha256)
                throw GameDataManifest.Unreadable();
            var part = Read<SealedPart>(file);
            GameDataManifest.RequireFormat(part.Format);
            return part.Instances;
        }

        static SealedContent Open(SealedInstance instance, string key) =>
            Read<SealedContent>(Crypto.OpenAesGcm(instance.Sealed, Convert.FromBase64String(key)));

        static T Read<T>(byte[] json) => Json.Deserialize<T>(Encoding.UTF8.GetString(json));

        [Preserve]
        sealed class SealedPart
        {
            public int Format;
            public SealedInstance[] Instances;
        }

        [Preserve]
        sealed class SealedInstance
        {
            public long Id;
            public byte[] Sealed;
        }
    }

    [Preserve]
    internal sealed class SealedContent
    {
        public long Template;
        public JObject Instance;
    }
}
