using System;
using System.Threading;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>Toaba's time, which players can't move by changing the device clock.</summary>
    public sealed class ClockService
    {
        const double MaxRoundTripSeconds = 3;
        static readonly TimeSpan JumpThreshold = TimeSpan.FromSeconds(5);

        readonly StatusService status;
        readonly ApiClient api;
        readonly Func<DateTimeOffset> device;
        DateTimeOffset? anchor;
        double anchorSeconds;
        DateTimeOffset deviceMark;
        double realtimeMark;

        /// <summary>Raised when a sync sets the clock.</summary>
        public event Action Synced;

        /// <summary>
        /// Raised on resume or at a sync when the device clock jumped by more than 5 seconds; positive is forward. On
        /// consoles a resume can look like a jump forward.
        /// </summary>
        public event Action<TimeSpan> DeviceClockChanged;

        /// <summary>
        /// False before the first sync, and after a resume that found the device clock moved, until the next sync.
        /// </summary>
        public bool IsSynced { get; private set; }

        /// <summary>How far the device clock was ahead of Toaba's at the last sync; null before it.</summary>
        public TimeSpan? DeviceSkew { get; private set; }

        /// <summary>The UTC offset of the game's days, set in the dashboard; zero until the first sync.</summary>
        public TimeSpan UtcOffset { get; internal set; }

        /// <summary>
        /// Toaba's time, or the device's before the first sync. Use it for display only, and <see cref="TryGetUtcNow"/> for
        /// anything a player gains from.
        /// </summary>
        public DateTimeOffset UtcNow => ServerNow ?? device().ToUniversalTime();

        DateTimeOffset? ServerNow => anchor?.AddSeconds(api.Realtime - anchorSeconds);

        DateTimeOffset SyncedNow => TryGetUtcNow(out var now)
            ? now
            : throw new ToabaException(ErrorCodes.ClockNotSynced, "The clock isn't synced: check IsSynced first.");

        internal ClockService(StatusService status, ApiClient api, Func<DateTimeOffset> device = null)
        {
            this.status = status;
            this.api = api;
            this.device = device ?? (() => DateTimeOffset.UtcNow);
            deviceMark = this.device();
            realtimeMark = api.Realtime;
        }

        /// <summary>Toaba's time. False while <see cref="IsSynced"/> is.</summary>
        public bool TryGetUtcNow(out DateTimeOffset now)
        {
            now = default;
            if (!IsSynced)
                return false;
            now = ServerNow.Value;
            return true;
        }

        /// <summary>
        /// Syncs the clock and the app's status, or joins the sync in progress. Cancelling only stops the waiting.
        /// </summary>
        public Awaitable SyncAsync(CancellationToken cancellation = default) => status.SyncAsync(cancellation);

        /// <summary>The next daily reset at <paramref name="timeOfDay"/> in <see cref="UtcOffset"/>.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public DateTimeOffset NextReset(TimeSpan timeOfDay) => Next(null, timeOfDay, UtcOffset);

        /// <summary>The next weekly reset on <paramref name="day"/> at <paramref name="timeOfDay"/> in <see cref="UtcOffset"/>.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public DateTimeOffset NextReset(DayOfWeek day, TimeSpan timeOfDay) => Next(day, timeOfDay, UtcOffset);

        /// <summary>The next daily reset at <paramref name="timeOfDay"/> in <paramref name="utcOffset"/>.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public DateTimeOffset NextReset(TimeSpan timeOfDay, TimeSpan utcOffset) => Next(null, timeOfDay, utcOffset);

        /// <summary>The next weekly reset on <paramref name="day"/> at <paramref name="timeOfDay"/> in <paramref name="utcOffset"/>.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public DateTimeOffset NextReset(DayOfWeek day, TimeSpan timeOfDay, TimeSpan utcOffset) =>
            Next(day, timeOfDay, utcOffset);

        /// <summary>Whether now is at or after <paramref name="start"/> and before <paramref name="end"/>.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public bool IsOpen(DateTimeOffset start, DateTimeOffset end)
        {
            var now = SyncedNow;
            return start <= now && now < end;
        }

        /// <summary>The time left until <paramref name="end"/>, or zero once it's passed.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.ClockNotSynced"/> until synced.</exception>
        public TimeSpan Remaining(DateTimeOffset end)
        {
            var left = end - SyncedNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        // In ApiClient.Realtime seconds. A slow answer is skipped: it could be off by half its round trip.
        internal void Set(DateTimeOffset serverTime, double sent, double received)
        {
            if (received - sent > MaxRoundTripSeconds)
                return;
            var at = (sent + received) / 2;
            anchor = serverTime.ToUniversalTime();
            anchorSeconds = at;
            IsSynced = true;
            var deviceNow = device();
            var realtime = api.Realtime;
            DeviceSkew = deviceNow - anchor.Value.AddSeconds(realtime - at);
            CheckDeviceClock(deviceNow, realtime);
            Events.Raise(Synced);
        }

        // A moved device clock can hide a suspension that real time didn't count, so wait for a sync.
        internal void Resume()
        {
            if (CheckDeviceClock(device(), api.Realtime))
                IsSynced = false;
        }

        bool CheckDeviceClock(DateTimeOffset deviceNow, double realtime)
        {
            var jump = deviceNow - deviceMark - TimeSpan.FromSeconds(realtime - realtimeMark);
            deviceMark = deviceNow;
            realtimeMark = realtime;
            if (jump.Duration() <= JumpThreshold)
                return false;
            Events.Raise(DeviceClockChanged, jump);
            return true;
        }

        DateTimeOffset Next(DayOfWeek? day, TimeSpan timeOfDay, TimeSpan utcOffset)
        {
            if (timeOfDay < TimeSpan.Zero || timeOfDay >= TimeSpan.FromDays(1))
                throw new ArgumentOutOfRangeException(nameof(timeOfDay), "Must be from 00:00 up to 24:00.");
            var now = SyncedNow.ToOffset(utcOffset);
            var date = day is { } weekday ? now.Date.AddDays(((int)weekday - (int)now.DayOfWeek + 7) % 7) : now.Date;
            var reset = new DateTimeOffset(date + timeOfDay, utcOffset);
            return reset > now ? reset : reset.AddDays(day == null ? 1 : 7);
        }
    }
}
