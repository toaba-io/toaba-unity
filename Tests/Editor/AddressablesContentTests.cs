#if TOABA_ADDRESSABLES
using System.IO;
using System.Linq;
using NUnit.Framework;
using Toaba.Editor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba.Tests
{
    public class AddressablesContentTests
    {
        AddressableAssetSettings settings;

        [SetUp]
        public void SetUp() => settings = AddressableAssetSettings.Create("Assets/ToabaTests", "Settings", true, false);

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(settings);

        string[] Missing() => AddressablesContent.Check(settings).Where(item => !item.Done).Select(item => item.Text).ToArray();

        [Test]
        public void Set_up_fixes_the_remote_groups_and_the_settings_content_updates_need()
        {
            var remote = settings.CreateGroup("Remote", false, false, false, null, typeof(BundledAssetGroupSchema));
            var schema = remote.GetSchema<BundledAssetGroupSchema>();
            schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);

            Assert.That(Missing(), Has.Some.StartsWith("Profile Default: set Remote.LoadPath to"));
            Assert.That(Missing(), Has.Some.EqualTo("Remote: set the build path to Remote.BuildPath, so their bundles are released."));
            Assert.That(Missing(), Has.Some.StartsWith("Remote: set the bundle provider to ToabaBundleProvider"));
            Assert.That(Missing(), Has.Some.StartsWith("Turn on Build Remote Catalog"));

            Assert.That(AddressablesContent.Apply(settings), Is.False);

            Assert.That(Missing(), Is.Empty);
            Assert.That(
                settings.profileSettings.GetValueByName(settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath),
                Is.EqualTo(AddressablesContent.LoadPath));
            Assert.That(schema.AssetBundleProviderType.Value, Is.EqualTo(typeof(ToabaBundleProvider)));
            Assert.That(settings.BuildRemoteCatalog, Is.True);
            Assert.That(
                settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().AssetBundleProviderType.Value,
                Is.EqualTo(typeof(AssetBundleProvider)));
            Assert.That(settings.FindGroup(AddressablesContent.GroupName), Is.Null);
            Assert.That(AddressablesContent.Check(settings).Select(item => item.Text), Has.Some.EqualTo("Groups loading from Toaba: Remote"));
        }

        [Test]
        public void Without_a_remote_group_set_up_adds_one_that_loads_from_Toaba()
        {
            Assert.That(Missing(), Has.Some.StartsWith("Add a group that loads from Remote.LoadPath."));

            Assert.That(AddressablesContent.Apply(settings), Is.True);

            Assert.That(Missing(), Is.Empty);
            var schema = settings.FindGroup(AddressablesContent.GroupName).GetSchema<BundledAssetGroupSchema>();
            Assert.That(schema.LoadPath.GetName(settings), Is.EqualTo(AddressableAssetSettings.kRemoteLoadPath));
            Assert.That(schema.BuildPath.GetName(settings), Is.EqualTo(AddressableAssetSettings.kRemoteBuildPath));
            Assert.That(schema.AssetBundleProviderType.Value, Is.EqualTo(typeof(ToabaBundleProvider)));
            Assert.That(AddressablesContent.Apply(settings), Is.False);
            Assert.That(settings.groups.Count(group => group.Name == AddressablesContent.GroupName), Is.EqualTo(1));
        }

        [Test]
        public void Each_profile_has_its_environment_bucket_and_tag_built_into_the_load_path()
        {
            var production = settings.activeProfileId;
            var development = settings.profileSettings.AddProfile("Development", production);
            AddressablesContent.Apply(settings);

            Assert.That(AddressablesContent.Read(settings), Is.EqualTo(new ContentTarget("", "", "latest")));

            AddressablesContent.Write(settings, new ContentTarget("production", "main", "latest"));
            settings.activeProfileId = development;
            AddressablesContent.Write(settings, new ContentTarget("development", "main", "beta"));

            Assert.That(AddressablesContent.Read(settings), Is.EqualTo(new ContentTarget("development", "main", "beta")));
            Assert.That(Missing(), Has.Some.StartsWith("Profile Development: set Remote.LoadPath to"));
            settings.activeProfileId = production;
            Assert.That(AddressablesContent.Read(settings), Is.EqualTo(new ContentTarget("production", "main", "latest")));
            Assert.That(
                settings.profileSettings.EvaluateString(production, "[" + AddressableAssetSettings.kRemoteLoadPath + "]"),
                Is.EqualTo($"{{Toaba.ContentPath.Url}}/environments/production/buckets/main/tags/latest/files/{ContentPath.BuildTarget}"));
        }

        [Test]
        public void Only_a_build_target_folder_of_its_own_is_emptied_before_a_build()
        {
            var project = Path.Combine(Path.GetTempPath(), "Game");
            var target = ContentPath.BuildTarget;

            Assert.That(AddressablesContent.CanClear(Path.Combine(project, "ServerData", target), project), Is.True);
            Assert.That(AddressablesContent.CanClear(Path.Combine(project, "ServerData"), project), Is.False);
            Assert.That(AddressablesContent.CanClear(Path.Combine(project, "Assets", target), project), Is.False);
            Assert.That(AddressablesContent.CanClear(Path.Combine(project, "ProjectSettings", "x", target), project), Is.False);
            var inside = Path.Combine(Path.GetTempPath(), target);
            Assert.That(AddressablesContent.CanClear(inside, Path.Combine(inside, "Game")), Is.False);
        }

        [Test]
        public void Without_Addressables_settings_the_checklist_asks_for_them()
        {
            Assert.That(AddressablesContent.Check(null), Is.EqualTo(new[] { (false, "Create the Addressables settings.") }));
        }
    }
}
#endif
