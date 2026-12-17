#if TOABA_ADDRESSABLES
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.Exceptions;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Toaba.Tests
{
    public class AddressablesTests
    {
        const string Asset = "Assets/ToabaTests/hello.txt";
        const string BundlePath = "StandaloneLinux64/hello.bundle";

        byte[] bundle;
        ContentBackend backend;
        ResourceManager manager;

        // A real bundle with one text asset.
        [OneTimeSetUp]
        public void BuildBundle()
        {
            var output = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(Path.GetDirectoryName(Asset));
            File.WriteAllText(Asset, "hello");
            AssetDatabase.ImportAsset(Asset);
            try
            {
                var build = new AssetBundleBuild { assetBundleName = "hello.bundle", assetNames = new[] { Asset } };
                BuildPipeline.BuildAssetBundles(
                    output, new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression, EditorUserBuildSettings.activeBuildTarget);
                bundle = File.ReadAllBytes(Path.Combine(output, "hello.bundle"));
            }
            finally
            {
                AssetDatabase.DeleteAsset(Path.GetDirectoryName(Asset));
                Directory.Delete(output, true);
            }
        }

        [SetUp]
        public void SetUp()
        {
            backend = new ContentBackend();
            backend.Release("latest", (BundlePath, bundle));
            var api = backend.Api();
            ToabaClient.Shared = new ToabaClient("app_1", api, new MemoryStore())
            {
                Content = new ContentService("app_1", api, backend.Folder, _ => null),
            };
            ContentPath.Reset();
            manager = new ResourceManager();
            manager.ResourceProviders.Add(new ToabaBundleProvider());
        }

        [TearDown]
        public void TearDown()
        {
            manager.Dispose();
            AssetBundle.UnloadAllAssetBundles(true);
            ToabaClient.Shared = null;
            ContentPath.Reset();
            backend.Dispose();
        }

        string Url => $"{ContentPath.Url}/environments/production/buckets/main/tags/latest/files/{BundlePath}";

        static ContentSet Set => Content.Set("production", "main", "latest");

        IResourceLocation Bundle(string url) =>
            new ResourceLocationBase("hello", url, typeof(ToabaBundleProvider).FullName, typeof(IAssetBundleResource))
            {
                Data = new AssetBundleRequestOptions { BundleName = "hello", BundleSize = bundle.Length, Hash = "" },
            };

        // What Addressables.GetDownloadSizeAsync adds up for each bundle.
        long DownloadSize(IResourceLocation location) =>
            ((AssetBundleRequestOptions)location.Data).ComputeSize(location, manager);

        async Task<AsyncOperationHandle<IAssetBundleResource>> Load(IResourceLocation location)
        {
            var handle = manager.ProvideResource<IAssetBundleResource>(location);
            var end = Time.realtimeSinceStartupAsDouble + 15;
            while (!handle.IsDone)
            {
                Assert.That(Time.realtimeSinceStartupAsDouble, Is.LessThan(end), "The load didn't finish.");
                // Outside Play Mode an idle Editor has no next frame to wait for.
                await Task.Yield();
            }
            return handle;
        }

        static string Text(AsyncOperationHandle<IAssetBundleResource> handle)
        {
            Assert.That(handle.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), handle.OperationException?.ToString());
            return handle.Result.GetAssetBundle().LoadAsset<TextAsset>(Asset).text;
        }

        [Test]
        public void The_games_environment_bucket_and_tag_replace_the_ones_built_in()
        {
            Assert.That(Url, Is.EqualTo($"{backend.Server.Url}{ContentBackend.Tags}latest/files/{BundlePath}"));
            Assert.That(ContentPath.TransformInternalId(Bundle(Url)), Is.EqualTo(Url));

            ContentPath.Tag = "beta";
            ContentPath.Environment = "staging";

            Assert.That(ContentPath.TransformInternalId(Bundle(Url + "?v=1")),
                Is.EqualTo($"{backend.Server.Url}/v1/content/apps/app_1/environments/staging/buckets/main/tags/beta/files/{BundlePath}?v=1"));
            var elsewhere = $"{backend.Server.Url}/elsewhere/hello.bundle";
            Assert.That(ContentPath.TransformInternalId(Bundle(elsewhere)), Is.EqualTo(elsewhere));
        }

        [Test]
        public void The_key_goes_only_to_Toaba_and_the_games_override_still_runs()
        {
            var seen = new List<string>();
            manager.WebRequestOverride = web => seen.Add(web.url);
            ContentPath.Install(manager);
            using var ours = UnityWebRequest.Get(Url);
            using var theirs = UnityWebRequest.Get("https://example.com/hello.bundle");

            manager.WebRequestOverride(ours);
            manager.WebRequestOverride(theirs);

            Assert.That(ours.GetRequestHeader("apikey"), Is.EqualTo("pk_test"));
            Assert.That(theirs.GetRequestHeader("apikey"), Is.Null.Or.Empty);
            Assert.That(seen, Is.EqualTo(new[] { ours.url, theirs.url }));
        }

        [Test]
        public void A_private_buckets_token_goes_only_to_that_buckets_urls()
        {
            ToabaClient.Shared.Content.SetBucketToken("production", "main", "toaba_bkt_1");
            ContentPath.Install(manager);
            using var ours = UnityWebRequest.Get(Url);
            using var otherBucket = UnityWebRequest.Get(Url.Replace("/buckets/main/", "/buckets/mainland/"));
            using var theirs = UnityWebRequest.Get("https://example.com/hello.bundle");

            manager.WebRequestOverride(ours);
            manager.WebRequestOverride(otherBucket);
            manager.WebRequestOverride(theirs);

            Assert.That(ours.GetRequestHeader("Authorization"), Is.EqualTo("Bearer toaba_bkt_1"));
            Assert.That(otherBucket.GetRequestHeader("Authorization"), Is.Null.Or.Empty);
            Assert.That(theirs.GetRequestHeader("Authorization"), Is.Null.Or.Empty);
        }

        [Test]
        public async Task A_bundle_that_isnt_on_the_device_is_downloaded_once_and_loaded_from_its_file()
        {
            ContentPath.Install(manager);
            var location = Bundle(Url);

            var first = await Load(location);
            var second = await Load(location);

            Assert.That(Text(first), Is.EqualTo("hello"));
            Assert.That(Text(second), Is.EqualTo("hello"));
            first.Release();
            second.Release();
            Assert.That(DownloadSize(location), Is.EqualTo(0));
            var third = await Load(location);
            Assert.That(Text(third), Is.EqualTo("hello"));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(1));
            third.Release();
        }

        [Test]
        public async Task The_games_id_function_still_runs_and_a_bundle_on_the_device_needs_no_download()
        {
            manager.InternalIdTransformFunc = location => location.InternalId + "?game=1";
            ContentPath.Install(manager);
            var location = Bundle(Url);

            var before = (manager.TransformInternalId(location), DownloadSize(location));
            await Set.DownloadAsync();

            Assert.That(before, Is.EqualTo((Url + "?game=1", (long)bundle.Length)));
            Assert.That(Set.TryGetLocalPath(BundlePath, out var file), Is.True);
            Assert.That(manager.TransformInternalId(location), Is.EqualTo(file));
            Assert.That(DownloadSize(location), Is.EqualTo(0));
        }

        [Test]
        public async Task A_download_only_request_downloads_the_bundle_without_loading_it()
        {
            // The type Addressables.DownloadDependenciesAsync wraps locations in.
            var type = typeof(AssetBundleProvider).Assembly.GetType(
                "UnityEngine.ResourceManagement.ResourceProviders.DownloadOnlyLocation", true);
            var location = (IResourceLocation)Activator.CreateInstance(type, Bundle(Url));

            var handle = await Load(location);

            Assert.That(handle.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), handle.OperationException?.ToString());
            Assert.That(handle.Result, Is.Null);
            Assert.That(AssetBundle.GetAllLoadedAssetBundles(), Is.Empty);
            handle.Release();

            // It then loads from its file, with no other request.
            var loaded = await Load(Bundle(Url));

            Assert.That(Text(loaded), Is.EqualTo("hello"));
            Assert.That(backend.ObjectRequests(), Has.Length.EqualTo(1));
            loaded.Release();
        }

        [Test]
        public async Task A_load_that_waits_for_completion_fails_for_a_bundle_that_isnt_on_the_device()
        {
            var missing = manager.ProvideResource<IAssetBundleResource>(Bundle(Url));
            missing.WaitForCompletion();
            var error = missing.OperationException;
            missing.Release();
            await Set.DownloadAsync();

            var downloaded = manager.ProvideResource<IAssetBundleResource>(Bundle(Url));
            downloaded.WaitForCompletion();

            Assert.That(error, Is.InstanceOf<InvalidOperationException>());
            Assert.That(Text(downloaded), Is.EqualTo("hello"));
            downloaded.Release();
        }

        [Test]
        public async Task An_engine_error_is_inside_the_operations_exception()
        {
            var handle = await Load(Bundle(Url + ".unknown"));

            Assert.That(handle.Status, Is.EqualTo(AsyncOperationStatus.Failed));
            Assert.That(handle.OperationException, Is.InstanceOf<ProviderException>());
            Assert.That(((ToabaException)handle.OperationException.InnerException).Code, Is.EqualTo(ErrorCodes.NotFound));
            handle.Release();
        }

        [Test]
        public async Task A_bundle_from_elsewhere_loads_as_Addressables_loads_it()
        {
            backend.Elsewhere["/elsewhere/hello.bundle"] = bundle;
            ContentPath.Install(manager);

            var handle = await Load(Bundle($"{backend.Server.Url}/elsewhere/hello.bundle"));

            Assert.That(Text(handle), Is.EqualTo("hello"));
            Assert.That(backend.Server.Requests.Select(request => request.Path), Is.EqualTo(new[] { "/elsewhere/hello.bundle" }));
            handle.Release();
        }
    }
}
#endif
