using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Toaba.Editor;

namespace Toaba.Tests
{
    public class FunctionsCodeTests
    {
        // What a build describes for:
        //   enum Rarity { Common = 1, Rare = 5 }
        //   record Offer(string Item, Rarity Rarity, Offer.Tag? Label) { record Tag([property: JsonPropertyName("txt")] string Text); }
        //   [Function("players/{playerId}/offers/{slot}")] static Offer[] Offers(string playerId, int slot)
        //   [Function("buy")] Task<Offer> BuyAsync(string? @event, string itemName, int quantity = 1)
        //   [Function("forget")] static void Forget()
        static readonly JObject Description = JObject.Parse(@"{
          'format': 1,
          'functions': [
            { 'route': 'buy', 'namespace': 'Shop', 'class': 'Purchases', 'method': 'BuyAsync', 'parameters': [
                { 'name': 'event', 'field': 'event', 'route': false, 'optional': true, 'type': { 'kind': 'string', 'nullable': true } },
                { 'name': 'itemName', 'field': 'item_name', 'route': false, 'optional': false, 'type': { 'kind': 'string' } },
                { 'name': 'quantity', 'field': 'quantity', 'route': false, 'optional': true, 'type': { 'kind': 'int' } } ],
              'returns': { 'kind': 'type', 'name': 'Shop.Offer' } },
            { 'route': 'forget', 'namespace': 'Shop', 'class': 'Purchases', 'method': 'Forget', 'parameters': [], 'returns': null },
            { 'route': 'players/{playerId}/offers/{slot}', 'namespace': 'Shop', 'class': 'Purchases', 'method': 'Offers', 'parameters': [
                { 'name': 'playerId', 'field': 'player_id', 'route': true, 'optional': false, 'type': { 'kind': 'string' } },
                { 'name': 'slot', 'field': 'slot', 'route': true, 'optional': false, 'type': { 'kind': 'int' } } ],
              'returns': { 'kind': 'list', 'item': { 'kind': 'type', 'name': 'Shop.Offer' } } } ],
          'types': {
            'Shop.Offer': { 'namespace': 'Shop', 'name': 'Offer', 'kind': 'object', 'fields': [
                { 'name': 'Item', 'field': 'item', 'type': { 'kind': 'string' } },
                { 'name': 'Rarity', 'field': 'rarity', 'type': { 'kind': 'type', 'name': 'Shop.Rarity' } },
                { 'name': 'Label', 'field': 'label', 'type': { 'kind': 'type', 'name': 'Shop.Offer.Tag', 'nullable': true } } ] },
            'Shop.Offer.Tag': { 'namespace': 'Shop', 'name': 'Offer.Tag', 'kind': 'object', 'fields': [
                { 'name': 'Text', 'field': 'txt', 'type': { 'kind': 'string' } } ] },
            'Shop.Rarity': { 'namespace': 'Shop', 'name': 'Rarity', 'kind': 'enum', 'values': [
                { 'name': 'Common', 'value': 1 }, { 'name': 'Rare', 'value': 5 } ] } },
          'raw': [ 'page' ]
        }");

        static string[] Lines() =>
            FunctionsCode.Write(Description, "Shop.csproj").Split('\n').Select(line => line.Trim()).ToArray();

        [Test]
        public void A_call_method_fills_the_route_sends_the_rest_by_their_JSON_names_and_takes_optional_parameters_last()
        {
            var lines = Lines();

            Assert.That(lines, Does.Contain("namespace GameFunctions.Shop"));
            Assert.That(lines, Does.Contain("public static global::UnityEngine.Awaitable<global::GameFunctions.Shop.Offer> BuyAsync("));
            Assert.That(lines, Does.Contain(
                "string itemName, string @event = null, int? quantity = null, global::System.Threading.CancellationToken cancellation = default) =>"));
            Assert.That(lines, Does.Contain(
                "\"buy\", null, new global::System.Collections.Generic.Dictionary<string, object> { [\"event\"] = @event, [\"item_name\"] = itemName, [\"quantity\"] = quantity }, cancellation);"));
            Assert.That(lines, Does.Contain("global::Toaba.Functions.CallAsync("));
            Assert.That(lines, Does.Contain("\"forget\", null, null, cancellation);"));
            Assert.That(lines, Does.Contain(
                "\"players/{playerId}/offers/{slot}\", new global::System.Collections.Generic.Dictionary<string, object> "
                + "{ [\"playerId\"] = playerId, [\"slot\"] = slot }, null, cancellation);"));
        }

        [Test]
        public void Each_function_has_a_matcher_for_resumed_calls()
        {
            var lines = Lines();

            Assert.That(lines, Does.Contain("public static bool IsBuy(global::Toaba.ResumedCall call) => call.Is(\"buy\");"));
            Assert.That(lines, Does.Contain("public static bool IsForget(global::Toaba.ResumedCall call) => call.Is(\"forget\");"));
            Assert.That(lines, Does.Contain(
                "public static bool IsOffers(global::Toaba.ResumedCall call) => call.Is(\"players/{playerId}/offers/{slot}\");"));
        }

        [Test]
        public void Types_are_copied_with_their_JSON_names_where_the_functions_project_has_them()
        {
            var code = string.Join("\n", Lines());

            Assert.That(code, Does.Contain(string.Join("\n",
                "public sealed class Offer",
                "{",
                "[global::Newtonsoft.Json.JsonProperty(\"item\")]",
                "public string Item;",
                "[global::Newtonsoft.Json.JsonProperty(\"rarity\")]",
                "public global::GameFunctions.Shop.Rarity Rarity;",
                "[global::Newtonsoft.Json.JsonProperty(\"label\")]",
                "public global::GameFunctions.Shop.Offer.Tag Label;",
                "",
                "[global::UnityEngine.Scripting.Preserve]",
                "public sealed class Tag",
                "{",
                "[global::Newtonsoft.Json.JsonProperty(\"txt\")]",
                "public string Text;",
                "}",
                "}")));
            Assert.That(code, Does.Contain("public enum Rarity\n{\nCommon = 1,\nRare = 5,\n}"));
        }

        [Test]
        public void A_description_of_a_newer_format_asks_for_a_newer_SDK()
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => FunctionsCode.Write(new JObject { ["format"] = 2 }, "Shop.csproj"));

            Assert.That(error.Message, Is.EqualTo(
                "Shop.csproj describes its functions in format 2, and this version of the SDK reads format 1. "
                + "Update the Toaba SDK, then generate again."));
        }
    }
}
