using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>The functions of the app set in Project Settings → Toaba, called as the signed-in player.</summary>
    public static class Functions
    {
        static FunctionsService Service => ToabaClient.Shared.Functions;

        /// <inheritdoc cref="FunctionsService.CallAsync{T}"/>
        public static Awaitable<T> CallAsync<T>(string name, object args = null, CancellationToken cancellation = default) =>
            Service.CallAsync<T>(name, args, cancellation);

        /// <inheritdoc cref="FunctionsService.CallAsync{T}"/>
        public static Awaitable CallAsync(string name, object args = null, CancellationToken cancellation = default) =>
            Service.CallAsync(name, args, cancellation);
    }
}
