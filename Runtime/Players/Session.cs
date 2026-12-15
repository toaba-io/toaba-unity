using System;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    [Preserve]
    internal sealed class Session
    {
        public string PlayerId;
        public string AccessToken;
        public string RefreshToken;
        public int AccessTokenTtlSeconds;

        /// <summary>When the access token expires, in Unix seconds.</summary>
        public long ExpiresAt;

        /// <summary>The refresh in flight from this session, shared by its callers. Not saved.</summary>
        internal Task<Session> Refreshing;

        string channel;

        /// <summary>The channel the access token names. Not saved.</summary>
        internal string Channel => channel ??= ChannelOf(AccessToken);

        internal static string ChannelOf(string accessToken)
        {
            var parts = accessToken?.Split('.');
            if (parts?.Length != 3)
                return PlayersService.MainChannel;
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            try
            {
                var claims = Json.TryParseObject(Encoding.UTF8.GetString(
                    Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='))));
                var channel = Json.Text((claims?["attributes"] as JObject)?["channel"]);
                return string.IsNullOrEmpty(channel) ? PlayersService.MainChannel : channel;
            }
            catch (FormatException)
            {
                return PlayersService.MainChannel;
            }
        }
    }
}
