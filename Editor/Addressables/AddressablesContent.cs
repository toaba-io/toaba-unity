using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.Util;

namespace Toaba.Editor
{
    /// <summary>
    /// The Content card's Addressables: the active profile's environment, bucket and tag, the setup
    /// content releases need, and the content build.
    /// </summary>
    sealed class AddressablesContent : IAddressablesContent
    {
        internal const string EnvironmentVariable = "Toaba.Environment";
        internal const string BucketVariable = "Toaba.Bucket";
        internal const string TagVariable = "Toaba.Tag";
        internal const string LoadPath =
            "{Toaba.ContentPath.Url}/environments/[" + EnvironmentVariable + "]/buckets/[" + BucketVariable + "]/tags/[" + TagVariable + "]/files/[BuildTarget]";
        internal const string GroupName = "Toaba Content";
        const string RemoteBuild = AddressableAssetSettings.kRemoteBuildPath;
        const string RemoteLoad = AddressableAssetSettings.kRemoteLoadPath;

        [InitializeOnLoadMethod]
        static void Register() => ContentSection.Addressables = new AddressablesContent();

        static AddressableAssetSettings Settings => AddressableAssetSettingsDefaultObject.Settings;

        public IReadOnlyList<string> Profiles => Settings?.profileSettings.GetAllProfileNames() ?? new List<string>();

        public string Profile
        {
            get => Settings is { } settings ? settings.profileSettings.GetProfileName(settings.activeProfileId) : "";
            set => Settings.activeProfileId = Settings.profileSettings.GetProfileId(value);
        }

        public ContentTarget Target
        {
            get => Read(Settings);
            set
            {
                var settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
                Write(settings, value);
                AssetDatabase.SaveAssetIfDirty(settings);
            }
        }

        public IReadOnlyList<(bool Done, string Text)> Check() => Check(Settings);

        public string SetUp()
        {
            var created = Apply(AddressableAssetSettingsDefaultObject.GetSettings(true));
            AssetDatabase.SaveAssets();
            return created
                ? $"Addressables is set up for Toaba. The new group {GroupName} loads from Toaba: move the assets to deliver into it."
                : "Addressables is set up for Toaba.";
        }

        public string Build()
        {
            var folder = Clear(Settings);
            AddressableAssetSettings.BuildPlayerContent(out var result);
            if (!string.IsNullOrEmpty(result.Error))
                throw new InvalidOperationException($"The Addressables build failed: {result.Error}");
            return folder;
        }

        /// <summary>Empties the remote build folder, so the build holds only what it builds. Answers the folder.</summary>
        internal static string Clear(AddressableAssetSettings settings)
        {
            var folder = Path.GetFullPath(settings.RemoteCatalogBuildPath.GetValue(settings)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!CanClear(folder, Path.GetDirectoryName(Application.dataPath)))
                throw new InvalidOperationException(
                    $"{RemoteBuild} is {folder}. A content release empties it first, so it is a folder of its own ending in the build target, such as ServerData/[BuildTarget].");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            return folder;
        }

        internal static bool CanClear(string folder, string project)
        {
            var sep = Path.DirectorySeparatorChar;
            return Path.GetFileName(folder) == ContentPath.BuildTarget
                   && !(project + sep).StartsWith(folder + sep, StringComparison.Ordinal)
                   && !new[] { "Assets", "Packages", "ProjectSettings" }
                       .Any(name => (folder + sep).StartsWith(Path.Combine(project, name) + sep, StringComparison.Ordinal));
        }

        internal static ContentTarget Read(AddressableAssetSettings settings) =>
            settings == null
                ? new ContentTarget("", "", ContentPublish.Latest)
                : new ContentTarget(
                    Value(settings, EnvironmentVariable) ?? "", Value(settings, BucketVariable) ?? "",
                    Value(settings, TagVariable) is { Length: > 0 } tag ? tag : ContentPublish.Latest);

        static string Value(AddressableAssetSettings settings, string variable) =>
            settings.profileSettings.GetValueByName(settings.activeProfileId, variable);

        internal static void Write(AddressableAssetSettings settings, ContentTarget target)
        {
            Define(settings);
            settings.profileSettings.SetValue(settings.activeProfileId, EnvironmentVariable, target.Environment);
            settings.profileSettings.SetValue(settings.activeProfileId, BucketVariable, target.Bucket);
            settings.profileSettings.SetValue(settings.activeProfileId, TagVariable, target.Tag);
        }

        static void Define(AddressableAssetSettings settings)
        {
            settings.profileSettings.CreateValue(EnvironmentVariable, "");
            settings.profileSettings.CreateValue(BucketVariable, "");
            settings.profileSettings.CreateValue(TagVariable, ContentPublish.Latest);
        }

        internal static IReadOnlyList<(bool Done, string Text)> Check(AddressableAssetSettings settings)
        {
            if (settings == null)
                return new[] { (false, "Create the Addressables settings.") };
            var profile = settings.profileSettings.GetProfileName(settings.activeProfileId);
            var groups = RemoteGroups(settings);
            var groupItems = groups.Count == 0
                ? new[] { (false, $"Add a group that loads from {RemoteLoad}. Set up adds the group {GroupName}: move the assets to deliver into it.") }
                : new[]
                {
                    (true, $"Groups loading from Toaba: {string.Join(", ", groups.Select(group => group.Group.Name))}"),
                    Item(groups.Where(group => !Uses(settings, group.Schema.BuildPath, RemoteBuild)),
                        $"They build into {RemoteBuild}", names => $"{names}: set the build path to {RemoteBuild}, so their bundles are released."),
                    Item(groups.Where(group => group.Schema.AssetBundleProviderType.Value != typeof(ToabaBundleProvider)),
                        "They load through ToabaBundleProvider",
                        names => $"{names}: set the bundle provider to ToabaBundleProvider, so bundles load from Toaba's downloads."),
                };
            return new[]
                {
                    Value(settings, RemoteLoad) == LoadPath && Value(settings, TagVariable) != null
                        ? (true, $"Profile {profile}: {RemoteLoad} is Toaba's")
                        : (false, $"Profile {profile}: set {RemoteLoad} to {LoadPath}."),
                }
                .Concat(groupItems)
                .Append(settings.BuildRemoteCatalog && Uses(settings, settings.RemoteCatalogBuildPath, RemoteBuild)
                                                    && Uses(settings, settings.RemoteCatalogLoadPath, RemoteLoad)
                    ? (true, $"Build Remote Catalog is on, with {RemoteBuild} and {RemoteLoad}")
                    : (false, $"Turn on Build Remote Catalog, with {RemoteBuild} and {RemoteLoad}, so installed games pick up content updates."))
                .ToList();
        }

        static (bool, string) Item(
            IEnumerable<(AddressableAssetGroup Group, BundledAssetGroupSchema Schema)> missing, string done, Func<string, string> fix)
        {
            var names = string.Join(", ", missing.Select(group => group.Group.Name));
            return names.Length == 0 ? (true, done) : (false, fix(names));
        }

        /// <summary>Sets up everything <see cref="Check"/> looks at. Answers whether it added the group <see cref="GroupName"/>.</summary>
        internal static bool Apply(AddressableAssetSettings settings)
        {
            Define(settings);
            settings.profileSettings.SetValue(settings.activeProfileId, RemoteLoad, LoadPath);
            var found = RemoteGroups(settings);
            var groups = found.Count > 0 ? found : new[] { NewGroup(settings) };
            foreach (var (_, schema) in groups)
            {
                schema.BuildPath.SetVariableByName(settings, RemoteBuild);
                schema.AssetBundleProviderType = new SerializedType { Value = typeof(ToabaBundleProvider) };
                EditorUtility.SetDirty(schema);
            }
            settings.BuildRemoteCatalog = true;
            settings.RemoteCatalogBuildPath = Variable(settings, RemoteBuild);
            settings.RemoteCatalogLoadPath = Variable(settings, RemoteLoad);
            EditorUtility.SetDirty(settings);
            return found.Count == 0;
        }

        static ProfileValueReference Variable(AddressableAssetSettings settings, string name)
        {
            var path = new ProfileValueReference();
            path.SetVariableByName(settings, name);
            return path;
        }

        static (AddressableAssetGroup Group, BundledAssetGroupSchema Schema) NewGroup(AddressableAssetSettings settings)
        {
            var group = settings.CreateGroup(GroupName, false, false, true, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.LoadPath.SetVariableByName(settings, RemoteLoad);
            return (group, schema);
        }

        static IReadOnlyList<(AddressableAssetGroup Group, BundledAssetGroupSchema Schema)> RemoteGroups(AddressableAssetSettings settings) =>
            settings.groups
                .Where(group => group != null)
                .Select(group => (Group: group, Schema: group.GetSchema<BundledAssetGroupSchema>()))
                .Where(group => group.Schema != null && Uses(settings, group.Schema.LoadPath, RemoteLoad))
                .ToList();

        static bool Uses(AddressableAssetSettings settings, ProfileValueReference path, string variable) =>
            path.Id == settings.profileSettings.GetProfileDataByName(variable)?.Id;
    }
}
