using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>The app's channels, the functions each runs, and deploying a build to one, as <c>toaba functions</c> does.</summary>
    internal static class FunctionsDeploy
    {
        internal const string Title = "Deploy Functions";
        internal const string Deploying = "deploying";
        internal const string Failed = "failed";
        static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);
        static readonly TimeSpan Wait = TimeSpan.FromMinutes(10);

        static string ChannelPath(string appId, string channel) =>
            $"/v1/functions/apps/{Uri.EscapeDataString(appId)}/channels/{Uri.EscapeDataString(channel)}";

        public static async Task<IReadOnlyList<string>> ChannelsAsync(EditorLogin login, string appId) =>
            (await login.ListAsync<Listed>($"/v1/iam/apps/{Uri.EscapeDataString(appId)}/channels")).Select(channel => channel.Name).ToList();

        /// <summary>The channel's own functions, or null when it has none deployed.</summary>
        public static async Task<FunctionsDeployment> DeploymentAsync(
            EditorLogin login, string appId, string channel, CancellationToken cancellation = default)
        {
            try
            {
                return await login.GetAsync<FunctionsDeployment>(ChannelPath(appId, channel) + "/deployment", cancellation);
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                return null;
            }
        }

        /// <summary>What the channel runs: its own functions, or main's while none of its own serve.</summary>
        public static async Task<ChannelFunctions> ReadAsync(EditorLogin login, string appId, string channel, CancellationToken cancellation = default)
        {
            var own = await DeploymentAsync(login, appId, channel, cancellation);
            var main = channel == PlayersService.MainChannel || own?.Serving != null
                ? null
                : (await DeploymentAsync(login, appId, PlayersService.MainChannel, cancellation))?.Serving;
            return new ChannelFunctions(channel, own, main);
        }

        /// <summary>
        /// Uploads the build to the channel and waits until it serves. A build that fails to start
        /// leaves the channel running what it ran before. Once uploaded, <paramref name="uploaded"/>
        /// gets what to say should the wait stop. Answers what changed.
        /// </summary>
        public static async Task<string> DeployAsync(
            EditorLogin login, string appId, string channel, FunctionsBundle bundle, Action<string> step, Action<string> uploaded,
            CancellationToken cancellation)
        {
            step($"Reading channel {channel}");
            var before = await ReadAsync(login, appId, channel, cancellation);
            if (before.Own?.Serving?.BundleSha256 == bundle.Sha256)
                return $"Channel {channel} already serves this build: nothing to deploy.";

            step($"Uploading {EditorUtility.FormatBytes(new FileInfo(bundle.Zip).Length)}");
            var sha256 = await UploadAsync(login, appId, channel, bundle.Zip, cancellation);
            uploaded($"Functions {Short(sha256)} carry on deploying to channel {channel}. Refresh to see when they serve.");
            step($"Starting {Short(sha256)} on channel {channel}");
            var deployment = await SettledAsync(login, appId, channel, sha256, cancellation);
            if (deployment.Latest.State == Failed)
                throw new InvalidOperationException(Failure(channel, deployment));
            return $"Channel {channel} serves functions {Short(sha256)}. Players get them within 30 seconds.\n"
                   + Changes(bundle.Functions, before.Functions);
        }

        static async Task<string> UploadAsync(EditorLogin login, string appId, string channel, string zip, CancellationToken cancellation)
        {
            try
            {
                return (await login.PutAsync<Started>(
                    ChannelPath(appId, channel) + "/bundle", File.ReadAllBytes(zip), "application/zip", cancellation)).BundleSha256;
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                throw new ToabaException(
                    error.Code, $"Channel {channel} doesn't exist. Create it on the dashboard's Channels page.", error.Status, requestId: error.RequestId);
            }
        }

        static async Task<FunctionsDeployment> SettledAsync(EditorLogin login, string appId, string channel, string sha256, CancellationToken cancellation)
        {
            var deadline = login.Now + Wait;
            while (true)
            {
                if (await ReadUnlessTransientAsync(login, appId, channel, cancellation) is { } deployment
                    && deployment.Latest?.BundleSha256 == sha256 && deployment.Latest.State != Deploying)
                    return deployment;
                if (login.Now >= deadline)
                    throw new InvalidOperationException(
                        $"Functions {Short(sha256)} are still deploying to channel {channel} after {Wait.TotalMinutes:0} minutes. "
                        + "The deploy carries on: refresh to see when they serve.");
                await login.WaitAsync(Poll, cancellation);
            }
        }

        static async Task<FunctionsDeployment> ReadUnlessTransientAsync(EditorLogin login, string appId, string channel, CancellationToken cancellation)
        {
            try
            {
                return await DeploymentAsync(login, appId, channel, cancellation);
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NetworkError || error.Status >= 500)
            {
                return null;
            }
        }

        static string Failure(string channel, FunctionsDeployment deployment) =>
            $"Functions {Short(deployment.Latest.BundleSha256)} failed to start:\n{Reason(deployment.Latest)}\n"
            + (deployment.Serving is { } serving
                ? $"Channel {channel} still serves functions {Short(serving.BundleSha256)}."
                : $"Channel {channel} runs what it ran before.");

        internal static string Reason(Deployment deployment) => deployment.Message ?? "No reason given.";

        internal static string Changes(IReadOnlyCollection<string> deployed, IReadOnlyCollection<string> before)
        {
            var added = deployed.Except(before).OrderBy(name => name, StringComparer.Ordinal).ToList();
            var removed = before.Except(deployed).OrderBy(name => name, StringComparer.Ordinal).ToList();
            var total = FunctionsProject.Count(deployed.Distinct().Count());
            return added.Count + removed.Count == 0
                ? $"Same {total}."
                : string.Join(" ", new[]
                {
                    added.Count > 0 ? $"Added {string.Join(", ", added)}." : null,
                    removed.Count > 0 ? $"Removed {string.Join(", ", removed)}." : null,
                    $"{total} in all.",
                }.Where(part => part != null));
        }

        internal static string Short(string sha256) => sha256.Substring(0, 8);

        internal static string Explain(Exception error) => error is ToabaException toaba
            ? toaba.Code switch
            {
                ErrorCodes.BundleTooLarge => "The build is over 100 MB, the most Toaba takes.",
                ErrorCodes.TooManyUploads => "Toaba is taking in as many builds as it can. Deploy again shortly.",
                ErrorCodes.UploadTimedOut => "The upload took longer than 5 minutes. Deploy again.",
                ErrorCodes.ValidationFailed when toaba.FieldErrors.Count > 0 =>
                    "Toaba refused the build: "
                    + string.Join("; ", toaba.FieldErrors.Select(field => $"{field.Key} {string.Join(", ", field.Value)}")) + ".",
                _ => EditorJob.Explain(error, "deploy the app's functions", "deploy the functions"),
            }
            : error.Message;

        sealed class Started
        {
            public string BundleSha256 { get; set; }
        }
    }

    /// <summary>What a channel runs: its own functions, or main's.</summary>
    internal sealed class ChannelFunctions
    {
        public readonly string Channel;
        public readonly FunctionsDeployment Own;
        public readonly Deployment Main;

        public ChannelFunctions(string channel, FunctionsDeployment own, Deployment main)
        {
            Channel = channel;
            Own = own;
            Main = main;
        }

        public Deployment Serving => Own?.Serving ?? Main;

        public IReadOnlyList<string> Functions => Serving?.Functions ?? (IReadOnlyList<string>)Array.Empty<string>();

        /// <summary>The latest deploy while it is starting or after it failed.</summary>
        public Deployment Pending => Own?.Latest is { } latest && latest.Id != Own.Serving?.Id ? latest : null;
    }

    internal sealed class FunctionsDeployment
    {
        public Deployment Serving { get; set; }
        public Deployment Latest { get; set; }
    }

    internal sealed class Deployment
    {
        public string Id { get; set; }
        public string BundleSha256 { get; set; }
        public string State { get; set; }
        public string Message { get; set; }
        public List<string> Functions { get; set; }
        public DateTimeOffset CreateTime { get; set; }
    }
}
