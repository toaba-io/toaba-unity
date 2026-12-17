using System;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.Exceptions;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba
{
    // One bundle of a content set: found on the device or downloaded to it, then loaded from its file.
    internal sealed class BundleLoad : IAssetBundleResource, IProgress<ContentProgress>
    {
        readonly ProvideHandle handle;
        readonly ContentSet set;
        readonly string path;
        readonly AssetBundleUnloadOperation unloading;
        readonly bool downloadOnly;
        AssetBundleCreateRequest loading;
        AssetBundle bundle;
        ContentProgress progress;
        bool done;

        public BundleLoad(ProvideHandle handle, ContentSet set, string path, AssetBundleUnloadOperation unloading)
        {
            this.handle = handle;
            this.set = set;
            this.path = path;
            this.unloading = unloading;
            // Addressables.DownloadDependenciesAsync wraps the location in this internal type.
            downloadOnly = handle.Location.GetType().Name == "DownloadOnlyLocation";
        }

        public AssetBundle GetAssetBundle() => bundle;

        public void Report(ContentProgress value) => progress = value;

        public async void Start()
        {
            handle.SetProgressCallback(() => progress.BytesTotal > 0 ? (float)progress.BytesDone / progress.BytesTotal : 0);
            handle.SetDownloadProgressCallbacks(() => new DownloadStatus
            {
                TotalBytes = progress.BytesTotal,
                DownloadedBytes = progress.BytesDone,
                IsDone = done,
            });
            handle.SetWaitForCompletionCallback(FinishNow);
            if (!downloadOnly)
                ContentPath.Pin(handle.Location.InternalId);
            try
            {
                if (unloading != null && !unloading.isDone)
                    await unloading;
                if (done)
                    return;
                if (!set.TryHoldLocalPath(path, out var file))
                    file = await set.GetLocalPathAsync(path, this);
                if (done)
                    return;
                Load(file);
                if (loading != null)
                    await loading;
                Finish();
            }
            catch (Exception error)
            {
                Finish(error);
            }
        }

        public AssetBundleUnloadOperation Unload()
        {
            var unload = bundle == null ? null : bundle.UnloadAsync(true);
            bundle = null;
            return unload;
        }

        // For WaitForCompletion, which holds the main thread: a download needs frames, so only a
        // bundle that's on the device can load.
        bool FinishNow()
        {
            try
            {
                if (!done && loading == null)
                {
                    unloading?.WaitForCompletion();
                    if (!set.TryHoldLocalPath(path, out var file))
                        throw new InvalidOperationException(
                            $"{path} isn't on the device, and a load that waits for completion can't download it. "
                            + "Download it first, or load without WaitForCompletion.");
                    Load(file);
                }
                Finish();
            }
            catch (Exception error)
            {
                Finish(error);
            }
            return true;
        }

        void Load(string file)
        {
            if (!downloadOnly)
                loading = AssetBundle.LoadFromFileAsync(file, (handle.Location.Data as AssetBundleRequestOptions)?.Crc ?? 0);
        }

        void Finish(Exception error = null)
        {
            if (done)
                return;
            done = true;
            // Reading the bundle of a load in progress finishes it at once.
            bundle = error == null ? loading?.assetBundle : null;
            if (error == null && !downloadOnly && bundle == null)
                error = new ProviderException($"Couldn't load the bundle {path}.", handle.Location);
            if (error != null && !downloadOnly)
                ContentPath.Unpin(handle.Location.InternalId);
            handle.Complete(
                bundle == null ? null : this,
                error == null,
                error is ToabaException ? new ProviderException(error.Message, handle.Location, error) : error);
        }
    }
}
