using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>What the Content card asks of Addressables, which the Toaba Addressables editor assembly provides once Addressables is installed.</summary>
    internal interface IAddressablesContent
    {
        IReadOnlyList<string> Profiles { get; }

        /// <summary>The active Addressables profile.</summary>
        string Profile { get; set; }

        /// <summary>Where the active profile releases to and loads from.</summary>
        ContentTarget Target { get; set; }

        /// <summary>What content releases need, each done or what is missing.</summary>
        IReadOnlyList<(bool Done, string Text)> Check();

        /// <summary>Sets up everything <see cref="Check"/> finds missing, and answers what to know about it.</summary>
        string SetUp();

        /// <summary>Builds the content into an emptied remote build folder, named for the build target, and answers the folder.</summary>
        string Build();
    }

    /// <summary>
    /// The active Addressables profile's environment, bucket and tag, whether the project is set up
    /// for content releases, and Build &amp; Release.
    /// </summary>
    internal sealed class ContentSection
    {
        public const string About = "Your Addressables content, delivered by Toaba. Build & Release uploads it, and players get new assets without a game update.";
        const string Package = "com.unity.addressables";

        internal static IAddressablesContent Addressables;

        /// <summary>Raised when a release ends, whichever started it.</summary>
        internal static event Action Released;

        static readonly ResultLine result = new ResultLine("Toaba.Content.Result");

        readonly Action repaint;
        readonly Remote<Choices<Listed>> environments;
        readonly Remote<Choices<ContentBucket>> buckets;
        AddRequest installing;

        public ContentSection(Action repaint)
        {
            this.repaint = repaint;
            environments = new Remote<Choices<Listed>>(
                async appId => new Choices<Listed>(await ContentPublish.EnvironmentsAsync(EditorLogin.Current, appId), environment => environment.Name),
                repaint);
            buckets = new Remote<Choices<ContentBucket>>(
                async key =>
                {
                    var (appId, environment) = ToabaWindow.Split(key);
                    return new Choices<ContentBucket>(await ContentPublish.BucketsAsync(EditorLogin.Current, appId, environment), bucket => bucket.Name);
                },
                repaint);
        }

        public void Draw(ToabaSettings settings, bool appListed)
        {
            var appId = appListed ? settings.AppId.Trim() : null;
            environments.For(Addressables == null ? null : appId);
            if (!appListed)
                WindowGui.Muted("Pick an app above to release its content.");
            else if (Addressables == null)
                DrawInstall();
            else
                DrawContent(appId);
        }

        void DrawInstall()
        {
            WindowGui.Muted("Content delivery works with Addressables 2.0 or later. Install it to start.");
            if (installing is { IsCompleted: true, Status: StatusCode.Failure })
                WindowGui.Notice($"Couldn't install Addressables. {installing.Error?.message}", MessageType.Error);
            GUILayout.Space(8);
            var busy = installing is { IsCompleted: false };
            WindowGui.Row(() =>
            {
                using (new EditorGUI.DisabledScope(busy || !EditorJob.Idle))
                    if (WindowGui.Primary(busy ? "Installing Addressables…" : "Install Addressables"))
                        Install();
            });
        }

        void Install()
        {
            installing = Client.Add(Package);
            EditorApplication.update += WaitForInstall;
        }

        void WaitForInstall()
        {
            if (!installing.IsCompleted)
                return;
            EditorApplication.update -= WaitForInstall;
            repaint();
        }

        void DrawContent(string appId)
        {
            var profiles = new Choices<string>(Addressables.Profiles, profile => profile);
            WindowGui.Dropdown("Profile", profiles, profiles.Items.IndexOf(Addressables.Profile), "Set up Addressables first", Pick);

            var target = Addressables.Target;
            var environmentIndex = environments.Value?.Items.FindIndex(item => item.Id == target.Environment) ?? -1;
            WindowGui.Dropdown(
                "Environment", environments.Value, environmentIndex,
                environments.Value != null ? "Pick an environment…" : environments.Waiting("the environments"),
                picked => Pick(new ContentTarget(picked.Id, target.Bucket, target.Tag)));
            buckets.For(environmentIndex >= 0 ? $"{appId}/{target.Environment}" : null);
            var bucketIndex = buckets.Value?.Items.FindIndex(item => item.Id == target.Bucket) ?? -1;
            WindowGui.Dropdown(
                "Bucket", buckets.Value, bucketIndex,
                environmentIndex < 0 ? "Pick an environment first" : buckets.Value != null ? "Pick a bucket…" : buckets.Waiting("the buckets"),
                picked => Pick(new ContentTarget(target.Environment, picked.Id, target.Tag)));

            var typed = EditorGUILayout.DelayedTextField("Tag", target.Tag).Trim();
            if (typed != target.Tag)
                EditorApplication.delayCall += () => Pick(new ContentTarget(target.Environment, target.Bucket, typed.Length > 0 ? typed : ContentPublish.Latest));
            if (!ContentPublish.IsTag(target.Tag))
                WindowGui.Notice(TagRule, MessageType.Warning);

            var bucket = bucketIndex >= 0 ? buckets.Value.Items[bucketIndex] : null;
            WindowGui.Line(Status(target, environmentIndex >= 0, bucket), Reload);

            GUILayout.Space(8);
            var checks = Addressables.Check();
            foreach (var (done, text) in checks)
                WindowGui.Check(done, text);

            GUILayout.Space(8);
            WindowGui.Row(() =>
            {
                using (new EditorGUI.DisabledScope(!EditorJob.Idle))
                {
                    if (checks.Any(check => !check.Done) && WindowGui.Secondary("Set up"))
                        EditorApplication.delayCall += SetUp;
                    using (new EditorGUI.DisabledScope(Blocker() != null || bucket == null || bucket.WriteAccess == ContentPublish.PromotionOnly))
                        if (WindowGui.Primary($"Build & Release to {target.Environment}/{target.Bucket}"))
                            EditorApplication.delayCall += () => Release("Building the Addressables content", Addressables.Build);
                }
            });
            WindowGui.Result(result);
        }

        static string TagRule =>
            $"A tag is lowercase letters, digits and single hyphens, starting with a letter, such as live-1. {ContentPublish.Latest} follows every release by itself.";

        string Status(ContentTarget target, bool environmentListed, ContentBucket bucket) =>
            environments.Error != null ? $"Couldn't read the app's content environments. {environments.Error}"
            : environments.Value == null ? environments.Waiting("the environments")
            : environments.Value.Items.Count == 0 ? "The app has no content environments yet. Create one on the dashboard."
            : !environmentListed ? target.Environment.Length == 0
                ? "Pick the environment and bucket this profile releases to."
                : $"The app has no environment {target.Environment}. Pick one of its environments."
            : buckets.Error != null ? $"Couldn't read the buckets of {target.Environment}. {buckets.Error}"
            : buckets.Value == null ? buckets.Waiting("the buckets")
            : buckets.Value.Items.Count == 0 ? $"Environment {target.Environment} has no buckets yet. Create one on the dashboard."
            : bucket == null ? target.Bucket.Length == 0
                ? "Pick the bucket this profile releases to."
                : $"Environment {target.Environment} has no bucket {target.Bucket}. Pick one of its buckets."
            : Serving(bucket, target.Tag, DateTimeOffset.UtcNow);

        /// <summary>What the tag serves in the bucket.</summary>
        internal static string Serving(ContentBucket bucket, string tag, DateTimeOffset now) =>
            bucket.WriteAccess == ContentPublish.PromotionOnly ? ContentPublish.PromotionOnlyLine(bucket.Id)
            : bucket.Tags.FirstOrDefault(found => found.Id == tag) is { } served
                ? $"Tag <b>{tag}</b> serves release {served.Release.ReleaseNum}, moved there {WindowGui.Ago(now - served.UpdateTime)}."
                : $"Tag <b>{tag}</b> serves nothing yet. Build & Release creates it.";

        internal void Reload()
        {
            environments.Reload();
            buckets.Reload();
        }

        void Pick(string profile)
        {
            Addressables.Profile = profile;
            repaint();
        }

        void Pick(ContentTarget target)
        {
            Addressables.Target = target;
            repaint();
        }

        void SetUp()
        {
            try
            {
                result.Set(false, Addressables.SetUp());
            }
            catch (Exception error)
            {
                result.Set(true, $"Couldn't set up Addressables. {error.Message}");
            }
            repaint();
        }

        /// <summary>What keeps the active profile's content from being released now, or null.</summary>
        internal static string Blocker()
        {
            var target = Addressables?.Target ?? default;
            return Addressables == null ? "Install Addressables 2.0 or later first."
                : !EditorJob.Idle ? "Wait for the running Toaba job to end first."
                : EditorLogin.Current.Login == null ? $"Sign in to Toaba in {ToabaWindow.Name} first."
                : string.IsNullOrWhiteSpace(ToabaSettings.Load()?.AppId) ? $"Pick an app in {ToabaWindow.Name} first."
                : Addressables.Check().Any(check => !check.Done) ? $"Set up Addressables for Toaba in {ToabaWindow.Name} first."
                : target.Environment.Length == 0 || target.Bucket.Length == 0
                    ? $"Pick the environment and bucket of profile {Addressables.Profile} in {ToabaWindow.Name} first."
                : !ContentPublish.IsTag(target.Tag) ? TagRule
                : null;
        }

        /// <summary>Builds the content with <paramref name="build"/>, which answers its folder, and releases it to the active profile's bucket and tag.</summary>
        internal static async void Release(string detail, Func<string> build)
        {
            var appId = ToabaSettings.Load().AppId.Trim();
            var target = Addressables.Target;
            result.Set(false, null);
            var (failed, line) = await EditorJob.RunAsync(ContentPublish.Title, detail, cancellation =>
            {
                var folder = build();
                return ContentPublish.PublishAsync(EditorLogin.Current, appId, target, folder, Path.GetFileName(folder), EditorJob.Step, cancellation);
            }, ContentPublish.Explain);
            result.Set(failed, line);
            Released?.Invoke();
        }
    }
}
