using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // What live campaigns change for a player, as Toaba answers it.
    [Preserve]
    internal sealed class LiveValues
    {
        public const string Path = "/v1/liveops/players/me";

        public static readonly LiveValues None = new LiveValues();

        public LiveValue[] Overrides = Array.Empty<LiveValue>();

        /// <summary>The instances campaigns made live.</summary>
        public GivenInstance[] Instances = Array.Empty<GivenInstance>();

        /// <summary>Those that ended and that the player can still claim from. None is live too.</summary>
        public GivenInstance[] ClaimableInstances = Array.Empty<GivenInstance>();

        public string Version;

        /// <summary>When a campaign next starts or ends, or null.</summary>
        public DateTimeOffset? ExpireTime;

        /// <summary>The gifts and counter resets that weren't in the player's state yet.</summary>
        public string[] PendingEvents = Array.Empty<string>();

        /// <summary>The player they are for; null when signed out.</summary>
        [JsonIgnore]
        public string Player;

        ILookup<long, LiveValue> byInstance;
        string text;

        public ILookup<long, LiveValue> ByInstance => byInstance ??= Overrides.ToLookup(value => value.Instance);

        string Text => text ??= Json.Serialize(new object[] { Overrides, Instances, ClaimableInstances });

        public static LiveValues Read(ApiResponse response, string player)
        {
            var live = response.Data<LiveValues>();
            live.Player = player;
            return live;
        }

        /// <summary>Whether both change the same things, whatever their version.</summary>
        public bool Same(LiveValues other) => Text == other.Text;

        public bool Expired(DateTimeOffset now) => now >= ExpireTime;
    }

    // An instance that is only in campaigns, the key that opens it, and until when the player has it.
    [Preserve]
    internal sealed class GivenInstance
    {
        public long Instance;
        public string Key;
        public DateTimeOffset? EndTime;

        /// <summary>The campaign run or step it is live in.</summary>
        public string Period;
    }

    [Preserve]
    internal sealed class LiveValue
    {
        public long Instance;
        public string Parameter;
        public JToken Value;
    }
}
