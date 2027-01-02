using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>A mail in the player's <see cref="Mailbox"/>.</summary>
    public sealed class Mail
    {
        readonly JObject payload;

        public string Id { get; }

        /// <summary>What kind of mail it is, in the sender's own words, such as <c>gift</c>.</summary>
        public string Type { get; }

        public DateTimeOffset SendTime { get; }

        /// <summary>When it leaves the mailbox.</summary>
        public DateTimeOffset ExpireTime { get; }

        /// <summary>Whether the player read it, on any device. See <see cref="Mailbox.MarkReadAsync"/>.</summary>
        public bool IsRead { get; }

        [JsonConstructor, Preserve]
        internal Mail(string id, string type, JObject payload, DateTimeOffset sendTime, DateTimeOffset expireTime, DateTimeOffset? readTime)
        {
            Id = id;
            Type = type;
            this.payload = payload;
            SendTime = sendTime;
            ExpireTime = expireTime;
            IsRead = readTime != null;
        }

        /// <summary>What the sender put in the mail, as <typeparamref name="T"/>.</summary>
        /// <exception cref="ToabaException"><c>unexpected_response</c>: it doesn't fit <typeparamref name="T"/>.</exception>
        public T Payload<T>()
        {
            try
            {
                return Json.Deserialize<T>(payload.ToString(Formatting.None));
            }
            catch (JsonException error)
            {
                throw new ToabaException(
                    ErrorCodes.UnexpectedResponse, $"The payload of mail {Id} ({Type}) doesn't fit {typeof(T).Name}: {error.Message}");
            }
        }

        internal Mail AsRead() => new Mail(Id, Type, payload, SendTime, ExpireTime, readTime: DateTimeOffset.UtcNow);
    }
}
