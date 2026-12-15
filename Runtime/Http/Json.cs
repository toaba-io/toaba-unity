using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Toaba.Http
{
    internal static class Json
    {
        static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver { NamingStrategy = new SnakeCaseNamingStrategy() },
            NullValueHandling = NullValueHandling.Ignore,
            // Otherwise Newtonsoft reformats timestamps read into strings.
            DateParseHandling = DateParseHandling.None,
        };

        public static string Serialize(object value) => JsonConvert.SerializeObject(value, Settings);

        public static T Deserialize<T>(string json) => JsonConvert.DeserializeObject<T>(json ?? "", Settings);

        /// <summary>A time as Toaba writes it, RFC 3339, or null when the text isn't one.</summary>
        public static DateTimeOffset? Time(string text) =>
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                ? time
                : (DateTimeOffset?)null;

        /// <summary>The token's text, or null when it isn't a string.</summary>
        public static string Text(JToken token) => token?.Type == JTokenType.String ? (string)token : null;

        public static JObject TryParseObject(string json)
        {
            try
            {
                return Deserialize<JToken>(json) as JObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
