using System.ComponentModel;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba
{
    /// <summary>
    /// Loads Toaba's bundles from the device, downloading them first when needed. Other bundles, and every bundle in the
    /// browser, load as usual.
    /// </summary>
    [DisplayName("Toaba AssetBundle Provider")]
    public class ToabaBundleProvider : AssetBundleProvider
    {
        public override void Provide(ProvideHandle handle)
        {
            if (!(ContentPath.Bundle(handle.Location, handle.ResourceManager.TransformInternalId(handle.Location)) is { } bundle))
            {
                base.Provide(handle);
                return;
            }
            UnloadingBundles.TryGetValue(handle.Location.InternalId, out var unloading);
            new BundleLoad(handle, bundle.Set, bundle.Path, unloading).Start();
        }

        public override void Release(IResourceLocation location, object asset)
        {
            if (!(asset is BundleLoad load))
            {
                base.Release(location, asset);
                return;
            }
            var id = location.InternalId;
            ContentPath.Unpin(id);
            var unloading = load.Unload();
            if (unloading == null)
                return;
            UnloadingBundles[id] = unloading;
            unloading.completed += _ =>
            {
                if (UnloadingBundles.TryGetValue(id, out var pending) && pending == unloading)
                    UnloadingBundles.Remove(id);
            };
        }
    }
}
