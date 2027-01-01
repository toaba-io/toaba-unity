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

        /// <summary>The name the function was called with, such as <c>shop/42</c>.</summary>
        public string Name => call.Name;

        /// <summary>Why the call failed, or null.</summary>
        public ToabaException Error { get; }

        internal string Key => call.Key;

        internal ResumedCall(PendingCall call, ApiResponse answer, ToabaException error)
        {
            this.call = call;
            this.answer = answer;
            Error = error;
        }

        /// <summary>The function's answer as <typeparamref name="T"/>.</summary>
        /// <exception cref="ToabaException">The call's <see cref="Error"/>, when it failed.</exception>
        public T Result<T>() => Error == null ? answer.TextOrBody<T>() : throw Error;

        /// <summary>
        /// Whether the call was to this route, such as <c>shop/{id}</c>, or to this name when called by name. Generated
        /// code has a method for each function, such as <c>Purchases.IsBuy(call)</c>.
        /// </summary>
        public bool Is(string route) => call.Route == route;

        /// <summary>
        /// A route value or parameter of the call, found without regard to case and underscores; the default when it
        /// has none.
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
