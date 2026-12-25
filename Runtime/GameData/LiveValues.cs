using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // The values live campaigns change for a player, as Toaba answers them.
    [Preserve]
    internal sealed class LiveValues
    {
        public const string Path = "/v1/liveops/players/me";

        public static readonly LiveValues None = new LiveValues();

        public LiveValue[] Overrides = Array.Empty<LiveValue>();
        public string Version;

        /// <summary>When a campaign next starts or ends, or null.</summary>
        public DateTimeOffset? ExpireTime;

        /// <summary>The player they are for; null when signed out.</summary>
        [JsonIgnore]
        public string Player;

        ILookup<long, LiveValue> byInstance;
        string text;

        public ILookup<long, LiveValue> ByInstance => byInstance ??= Overrides.ToLookup(value => value.Instance);

        string Text => text ??= Json.Serialize(Overrides);

        /// <summary>Whether both change the same values, whatever their version.</summary>
        public bool Same(LiveValues other) => Text == other.Text;
    }

    [Preserve]
    internal sealed class LiveValue
    {
        public long Instance;
        public string Parameter;
        public JToken Value;
    }
}
