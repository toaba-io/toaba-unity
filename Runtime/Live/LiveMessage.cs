using System;
using Newtonsoft.Json.Linq;
using Toaba.Http;

namespace Toaba
{
    /// <summary>The messages between the game and Toaba. What a later version adds is skipped.</summary>
    internal static class LiveMessage
    {
        public const string Ping = "{\"type\":\"ping\"}";
        public const string Pong = "{\"type\":\"pong\"}";

        public static bool IsPing(string text) => Json.Text(Json.TryParseObject(text)?["type"]) == "ping";

        public static string Hello(string ticket, string gameVersion, string platform, DateTimeOffset? lastSeen) => Json.Serialize(new
        {
            Type = "hello",
            Protocol = 1,
            Ticket = ticket,
            Sdk = Toaba.Sdk.Label,
            GameVersion = gameVersion,
            Platform = platform,
            Features = Array.Empty<string>(),
            LastSeenTime = lastSeen?.UtcDateTime,
        });

        public static LiveEvent Read(string text)
        {
            var message = Json.TryParseObject(text);
            return Json.Text(message?["type"]) switch
            {
                "welcome" => new LiveEvent.Welcome(
                    Seconds(message["ping_seconds"]) ?? 25,
                    Seconds(message["ping_timeout_seconds"]) ?? 8,
                    message["refresh"] is not { Type: JTokenType.Boolean } refresh || (bool)refresh,
                    Spread(message) ?? 0),
                "signal" when Json.Text(message["event"]) is { } name => new LiveEvent.Signal(name, Spread(message) ?? 0),
                "goodbye" => new LiveEvent.Goodbye(
                    Json.Text(message["reason"]), Json.Text(message["action"]) == "stop", Spread(message), Json.Time(Json.Text(message["until_time"]))),
                _ => new LiveEvent.Heard(),
            };
        }

        static double? Spread(JObject message) => Seconds(message["spread_seconds"]);

        static double? Seconds(JToken token) =>
            token is { Type: JTokenType.Integer or JTokenType.Float } && (double)token is >= 0 and var seconds ? seconds : null;
    }
}
