using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>The functions of the app set in Project Settings → Toaba, called as the signed-in player.</summary>
    public static class Functions
    {
        static FunctionsService Service => ToabaClient.Shared.Functions;

        /// <inheritdoc cref="FunctionsService.CallAsync{T}(string, object, CancellationToken)"/>
        public static Awaitable<T> CallAsync<T>(string name, object args = null, CancellationToken cancellation = default) =>
            Service.CallAsync<T>(name, args, cancellation);

        /// <inheritdoc cref="FunctionsService.CallAsync{T}(string, object, CancellationToken)"/>
        public static Awaitable CallAsync(string name, object args = null, CancellationToken cancellation = default) =>
            Service.CallAsync(name, args, cancellation);

        /// <inheritdoc cref="FunctionsService.CallAsync{T}(string, IReadOnlyDictionary{string, object}, object, CancellationToken)"/>
        public static Awaitable<T> CallAsync<T>(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            Service.CallAsync<T>(route, routeValues, args, cancellation);

        /// <inheritdoc cref="FunctionsService.CallAsync{T}(string, IReadOnlyDictionary{string, object}, object, CancellationToken)"/>
        public static Awaitable CallAsync(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            Service.CallAsync(route, routeValues, args, cancellation);

        /// <inheritdoc cref="FunctionsService.ResumeAsync"/>
        public static Awaitable<IReadOnlyList<ResumedCall>> ResumeAsync(CancellationToken cancellation = default) =>
            Service.ResumeAsync(cancellation);
    }
}
