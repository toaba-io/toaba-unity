using System;
using Toaba.Http;

namespace Toaba.Tests
{
    // The function calls a store keeps for a player, as FunctionsService saves them.
    internal static class PendingCalls
    {
        public static PendingCall[] SavedCalls(this MemoryStore store, string player = "pl_1") =>
            store.Values.TryGetValue(FunctionsService.CallsKey(player), out var json) ? Json.Deserialize<PendingCall[]>(json) : Array.Empty<PendingCall>();

        public static void SaveCalls(this MemoryStore store, string player, params PendingCall[] calls) =>
            store.Values[FunctionsService.CallsKey(player)] = Json.Serialize(calls);

        public static PendingCall Call(string key, string name, long age = 60, string route = null, string values = null) => new PendingCall
        {
            Key = key, Name = name, Route = route ?? name, Values = values, Body = "{\"count\":2}",
            Started = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - age,
        };
    }
}
