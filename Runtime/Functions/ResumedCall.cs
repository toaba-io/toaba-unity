using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Toaba.Http;

namespace Toaba
{
    /// <summary>A call <see cref="FunctionsService.ResumeAsync"/> finished.</summary>
    public sealed class ResumedCall
    {
        readonly PendingCall call;
        readonly ApiResponse answer;

        /// <summary>The name the function was called with, its route's values filled in, such as <c>shop/42</c>.</summary>
        public string Name => call.Name;

        /// <summary>The function's error, such as <c>insufficient_quantity</c>, or null when it answered.</summary>
        public ToabaException Error { get; }

        internal string Key => call.Key;

        internal ResumedCall(PendingCall call, ApiResponse answer, ToabaException error)
        {
            this.call = call;
            this.answer = answer;
            Error = error;
        }

        /// <summary>The function's answer as <typeparamref name="T"/>, read as <c>CallAsync</c> reads it.</summary>
        /// <exception cref="ToabaException">The call's <see cref="Error"/>, when it failed.</exception>
        public T Result<T>() => Error == null ? answer.TextOrBody<T>() : throw Error;

        /// <summary>
        /// Whether the call was to the function at <paramref name="route"/>: the route of the generated
        /// method that made it, such as <c>shop/{id}</c>, or the name given to <c>CallAsync</c>. The
        /// generated code has one for each function, such as <c>Purchases.IsBuy(call)</c>.
        /// </summary>
        public bool Is(string route) => call.Route == route;

        /// <summary>
        /// An argument the call was made with: a value of its route, such as <c>id</c> in
        /// <c>shop/{id}</c>, or a parameter, such as which banner a pull was for. The name's case and
        /// underscores don't matter: <c>itemName</c> and <c>item_name</c> are the same. The default
        /// when the call had none.
        /// </summary>
        public T Argument<T>(string name) =>
            (Value(call.Values, name) ?? Value(call.Body, name)) is { } value
                ? Json.Deserialize<T>(value.ToString(Formatting.None))
                : default;

        static JToken Value(string json, string name) =>
            json == null ? null : Json.TryParseObject(json)?.Properties().FirstOrDefault(field => Plain(field.Name) == Plain(name))?.Value;

        static string Plain(string name) => name.Replace("_", "").ToLowerInvariant();
    }
}
