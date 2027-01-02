using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>Whether the app is in maintenance, and whether the game needs an update.</summary>
    public sealed class StatusService
    {
        const double RefreshSeconds = 300;
        static readonly double[] RetrySeconds = { 2, 5, 15, 30, 60, 120, RefreshSeconds };

        readonly string path;
        readonly ApiClient api;
        readonly string gameVersion;
        readonly Func<bool> connected;
        readonly System.Random random = new System.Random();
        readonly SharedTask syncing;
        double due;
        int misses; // syncs in a row that left the clock unsynced
        int syncs;
        bool current; // whether the last sync succeeded

        /// <summary>
        /// Whether maintenance is on in the dashboard; the game decides what to do. False until the first sync.
        /// </summary>
        public bool InMaintenance { get; private set; }

        /// <summary>Raised when a sync sees <see cref="InMaintenance"/> change.</summary>
        public event Action<bool> MaintenanceChanged;

        /// <summary>The oldest game version that may play, such as "1.4.0", or null for none.</summary>
        public string MinVersion { get; private set; }

        /// <summary>
        /// Whether <see cref="Application.version"/> is below <see cref="MinVersion"/>; the game decides what to do.
        /// False until the first sync.
        /// </summary>
        public bool UpdateRequired { get; private set; }

        /// <summary>Raised when a sync sees <see cref="UpdateRequired"/> change.</summary>
        public event Action<bool> UpdateRequiredChanged;

        internal ClockService Clock { get; }

        internal bool Syncing => syncing.Running;

        internal StatusService(
            string appId,
            ApiClient api,
            Func<DateTimeOffset> device = null,
            string gameVersion = null,
            AppLifecycle lifecycle = null,
            Func<bool> connected = null)
        {
            path = $"/v1/apps/{Uri.EscapeDataString(appId)}/status";
            this.api = api;
            this.gameVersion = gameVersion ?? Application.version;
            this.connected = connected ?? (() => false);
            syncing = new SharedTask(SyncOnceAsync);
            Clock = new ClockService(this, api, device);
            if (lifecycle != null)
            {
                lifecycle.Resumed += Resume;
                lifecycle.Updated += () => Poll(lifecycle.InForeground);
                SyncInBackground();
            }
        }

        internal async Awaitable SyncAsync(CancellationToken cancellation) => await syncing.RunAsync(cancellation);

        // A sync in progress can be from before the change, or have measured a suspension.
        internal Task SyncAgainAsync()
        {
            syncing.Forget();
            return syncing.RunAsync();
        }

        internal void Resume()
        {
            Clock.Resume();
            SharedTask.RunInBackground(SyncAgainAsync);
        }

        // While connected, Toaba says when the status changes.
        internal void Poll(bool foreground)
        {
            // Games that lose their connection together then ask at different moments.
            if (current && connected())
                due = api.Realtime + RefreshSeconds * random.NextDouble();
            else if (foreground && !Syncing && api.Realtime >= due)
                SyncInBackground();
        }

        async Task SyncOnceAsync()
        {
            var sync = ++syncs;
            current = false;
            try
            {
                var response = await api.SendAsync("GET", path);
                if (sync != syncs)
                    return;
                // Only server_time is required, so a bad field never keeps the clock from syncing.
                // The clock is set last: a Synced handler sees the new status.
                var status = response.Data<JObject>();
                var serverTime = ServerTime(status);
                var offset = Field(status, "utc_offset_minutes", 0L);
                Clock.UtcOffset = TimeSpan.FromMinutes(offset is >= -720 and <= 840 ? offset : 0);
                var wasInMaintenance = InMaintenance;
                var wasUpdateRequired = UpdateRequired;
                InMaintenance = Field(status, "maintenance", false);
                MinVersion = Field<string>(status, "min_version", null);
                UpdateRequired = GameVersion.IsBelow(gameVersion, MinVersion);
                Clock.Set(serverTime, response.Sent, response.Received);
                current = true;
                if (InMaintenance != wasInMaintenance)
                    Events.Raise(MaintenanceChanged, InMaintenance);
                if (UpdateRequired != wasUpdateRequired)
                    Events.Raise(UpdateRequiredChanged, UpdateRequired);
            }
            finally
            {
                if (sync == syncs)
                {
                    misses = Clock.IsSynced ? 0 : misses + 1;
                    due = api.Realtime + (misses == 0 ? RefreshSeconds : RetrySeconds[Math.Min(misses, RetrySeconds.Length) - 1]);
                }
            }
        }

        void SyncInBackground() => SharedTask.RunInBackground(() => syncing.RunAsync());

        static DateTimeOffset ServerTime(JObject status) =>
            Json.Time(Field<string>(status, "server_time", null))
            ?? throw new ToabaException(ErrorCodes.UnexpectedResponse, "Toaba's status had no server_time.");

        static T Field<T>(JObject status, string name, T fallback) =>
            status?[name] is JValue { Value: T value } ? value : fallback;
    }
}
