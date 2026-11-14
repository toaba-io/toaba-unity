using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.Util;

namespace Toaba.Editor
{
    static class AddressablesSetup
    {
        const string Files = "{Toaba.ContentPath.LoadPath}";
        internal const string LoadPath = Files + "/[BuildTarget]";

        [MenuItem("Tools/Toaba/Set Up Addressables")]
        static void Run()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                EditorUtility.DisplayDialog(
                    "Toaba", "This project has no Addressables settings. Create them in Window → Asset Management → Addressables → Groups.", "OK");
                return;
            }
            var (done, warnings) = Apply(settings);
            AssetDatabase.SaveAssets();
            Debug.Log("Toaba set up Addressables.\n" + string.Join("\n", done));
            foreach (var warning in warnings)
                Debug.LogWarning("Toaba: " + warning);
        }

        /// <summary>
        /// Points the active profile's remote load path at Toaba, and loads the groups whose load
        /// path is Toaba's through <see cref="ToabaBundleProvider"/>. Returns what it changed and
        /// what to look at.
        /// </summary>
        internal static (List<string> Done, List<string> Warnings) Apply(AddressableAssetSettings settings)
        {
            var done = new List<string>();
            var warnings = new List<string>();
            var profiles = settings.profileSettings;
            profiles.SetValue(settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath, LoadPath);
            done.Add($"Profile {profiles.GetProfileName(settings.activeProfileId)}: {AddressableAssetSettings.kRemoteLoadPath} is {LoadPath}");

            var remote = 0;
            foreach (var group in settings.groups)
            {
                var schema = group == null ? null : group.GetSchema<BundledAssetGroupSchema>();
                if (schema == null || !schema.LoadPath.GetValue(settings, false).StartsWith(Files, System.StringComparison.Ordinal))
                    continue;
                remote++;
                schema.AssetBundleProviderType = new SerializedType { Value = typeof(ToabaBundleProvider) };
                done.Add($"Group {group.Name}: loads through Toaba");
                if (schema.Compression == BundledAssetGroupSchema.BundleCompressionMode.LZMA)
                    warnings.Add(
                        $"Group {group.Name} compresses with LZMA. A bundle loaded from a file is then decompressed "
                        + "into memory in full. LZ4 is recommended.");
            }
            if (remote == 0)
                warnings.Add($"No group loads from Toaba. Set a group's load path to {AddressableAssetSettings.kRemoteLoadPath}, then run this again.");
            if (!settings.BuildRemoteCatalog)
                warnings.Add("Build Remote Catalog is off, so the game can't pick up content updates. Turn it on in the Addressables settings.");
            if (string.IsNullOrEmpty(settings.OverridePlayerVersion))
                warnings.Add(
                    "Player Version Override is empty, so each content build names the remote catalog after its build "
                    + "time and installed games never find the new catalog. In the Addressables settings, set it to a "
                    + "value that changes only when the game's code does, such as [UnityEditor.PlayerSettings.bundleVersion].");
            return (done, warnings);
        }
    }
}
