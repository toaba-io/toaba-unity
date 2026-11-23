using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>The released content of the app set in Project Settings → Toaba.</summary>
    public static class Content
    {
        static ContentService Service => ToabaClient.Shared.Content;

        /// <inheritdoc cref="ContentService.Set"/>
        public static ContentSet Set(string environment, string bucket, string tag) => Service.Set(environment, bucket, tag);

        /// <inheritdoc cref="ContentService.SetBucketToken"/>
        public static void SetBucketToken(string environment, string bucket, string token) =>
            Service.SetBucketToken(environment, bucket, token);

        /// <inheritdoc cref="ContentService.RemoveUnusedSetsAsync"/>
        public static Awaitable RemoveUnusedSetsAsync(CancellationToken cancellation = default) =>
            Service.RemoveUnusedSetsAsync(cancellation);
    }
}
