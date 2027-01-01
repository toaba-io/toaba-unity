using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>The app's released content, such as Addressables bundles.</summary>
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
