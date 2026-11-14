using System.ComponentModel;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba
{
    /// <summary>
    /// Loads the bundles under <see cref="ContentPath.LoadPath"/> from Toaba's content on the
    /// device, downloading and checking a bundle first when it isn't there. Other bundles, and
    /// every bundle in the browser, load as Addressables loads them.
    /// </summary>
    [DisplayName("Toaba AssetBundle Provider")]
    public class ToabaBundleProvider : AssetBundleProvider
    {
        public override void Provide(ProvideHandle handle)
        {
            var path = ContentPath.BundlePath(handle.Location, handle.ResourceManager.TransformInternalId(handle.Location));
            if (path == null)
            {
                base.Provide(handle);
                return;
            }
            UnloadingBundles.TryGetValue(handle.Location.InternalId, out var unloading);
            new BundleLoad(handle, path, unloading).Start();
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
