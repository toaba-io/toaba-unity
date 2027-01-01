using System;
using Newtonsoft.Json;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>The signed-in player's account.</summary>
    public sealed class Player
    {
        public string Id { get; }

        /// <summary>Shared by the player's apps, or null when not set.</summary>
        public string Username { get; }

        public string Email { get; }
        public bool EmailVerified { get; }

        /// <summary>Whether the player is a guest, without an email or linked account.</summary>
        public bool IsAnonymous { get; }

        public DateTimeOffset CreateTime { get; }

        [JsonConstructor, Preserve]
        internal Player(string id, string username, string email, bool emailVerified, bool anonymous, DateTimeOffset createTime)
        {
            Id = id;
            Username = username;
            Email = email;
            EmailVerified = emailVerified;
            IsAnonymous = anonymous;
            CreateTime = createTime;
        }
    }

    // Sends a null too, which clears the name.
    [Preserve]
    internal sealed class UsernameChange
    {
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public string Username;
    }
}
