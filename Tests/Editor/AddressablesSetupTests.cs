#if TOABA_ADDRESSABLES
using NUnit.Framework;
using Toaba.Editor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba.Tests
{
    public class AddressablesSetupTests
    {
        [Test]
        public void Setup_points_the_remote_path_at_Toaba_loads_its_groups_through_the_provider_and_warns()
        {
            var settings = AddressableAssetSettings.Create("Assets/ToabaTests", "Settings", true, false);
            try
            {
                var remote = settings.CreateGroup("Remote", false, false, false, null, typeof(BundledAssetGroupSchema));
                var schema = remote.GetSchema<BundledAssetGroupSchema>();
                schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);
                schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZMA;

                var (_, warnings) = AddressablesSetup.Apply(settings);

                Assert.That(
                    settings.profileSettings.GetValueByName(settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath),
                    Is.EqualTo(AddressablesSetup.LoadPath));
                Assert.That(schema.AssetBundleProviderType.Value, Is.EqualTo(typeof(ToabaBundleProvider)));
                Assert.That(
                    settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().AssetBundleProviderType.Value,
                    Is.EqualTo(typeof(AssetBundleProvider)));
                Assert.That(warnings, Has.Some.Contains("LZMA"));
                Assert.That(warnings, Has.None.Contains("Player Version Override"));

                settings.OverridePlayerVersion = "";

                Assert.That(AddressablesSetup.Apply(settings).Warnings, Has.Some.Contains("Player Version Override"));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }
    }
}
#endif
