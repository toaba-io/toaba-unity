using System;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// One Toaba app. The static classes use the app set in Project Settings → Toaba. Create a client for another
    /// app's Players, Functions, Status, Clock and Content; game data, player state, offers and mail are only for the
    /// app in the settings.
    /// </summary>
    public sealed class ToabaClient
    {
        static ToabaClient shared;

        readonly ApiClient api;
        readonly SavedValues savedValues;
        readonly AppLifecycle lifecycle;
        readonly Retries retries;
        readonly LiveUpdates live;
        StatusService status;
        ContentService content;
        GameDataService gameData;
        FunctionsService functions;
        StateService state;
        OffersService offers;
        MailboxService mailbox;

        /// <summary>The ID of the client's app.</summary>
        public string AppId { get; }

        /// <summary>The app's player on this device.</summary>
        public PlayersService Players { get; }

        /// <summary>The app's status. The first use of it or <see cref="Clock"/> starts syncing.</summary>
        public StatusService Status
        {
            get
            {
                if (status == null)
                {
                    status = new StatusService(AppId, api, lifecycle: lifecycle, connected: () => live?.IsConnected == true);
                    live?.Follow("toaba.status.changed", status.SyncAgainAsync);
                }
                return status;
            }
        }

        /// <summary>The app's time from Toaba, synced with <see cref="Status"/>.</summary>
        public ClockService Clock => Status.Clock;

        /// <summary>The app's content buckets.</summary>
        public ContentService Content
        {
            get => content ??= new ContentService(AppId, api);
            internal set => content = value;
        }

        internal GameDataService GameData
        {
            get => gameData ?? (GameData = new GameDataService(AppId, api, Players, Clock, lifecycle: lifecycle));
            set
            {
                gameData = value;
                gameData.GiftArrived += () => _ = state?.CatchUpAsync();
                gameData.Used += () => Offers.GameDataUsed();
            }
        }

        /// <summary>The app's functions, called as the player signed in to <see cref="Players"/>.</summary>
        public FunctionsService Functions => functions ??=
            new FunctionsService(retries, Players, savedValues, () => gameData, () => state);

        internal StateService State
        {
            get => state ?? (State = new StateService(Players, Clock, lifecycle));
            set
            {
                state = value;
                state.Changed += () => offers?.Raise();
            }
        }

        internal OffersService Offers
        {
            get => offers ??= new OffersService(Players, Clock, GameData, State, retries, savedValues, Application.OpenURL, lifecycle);
            set => offers = value;
        }

        internal MailboxService Mailbox
        {
            get => mailbox ?? (Mailbox = new MailboxService(Players, Clock, lifecycle));
            set
            {
                mailbox = value;
                live?.Follow("toaba.mailbox.changed", mailbox.ReadAgainAsync);
            }
        }

        /// <summary>A client for the app with this ID, using its publishable key from the dashboard.</summary>
        public ToabaClient(string appId, string publishableKey)
            : this(Required(appId, nameof(appId)), new ApiClient(Required(publishableKey, nameof(publishableKey))), null)
        {
        }

        internal ToabaClient(string appId, ApiClient api, ISecureStore store, IBrowser browser = null, AppLifecycle lifecycle = null)
        {
            AppId = appId;
            this.api = api;
            savedValues = new SavedValues(store ?? SecureStore.ForPlatform(appId));
            this.lifecycle = lifecycle ??= Application.isPlaying ? AppLifecycle.Create() : null;
            Players = new PlayersService(api.WithHeaders(ClientContext.Headers()), savedValues, browser, lifecycle);
            retries = new Retries(api, Players, lifecycle);
            live = lifecycle == null ? null : new LiveUpdates(Players, api, () => status?.Clock, lifecycle);
        }

        internal static ToabaClient Shared
        {
            get => shared ??= FromSettings();
            set => shared = value;
        }

        internal static bool IsSetUp => shared != null || HasKeys(ToabaSettings.Load());

        static ToabaClient FromSettings()
        {
            var settings = ToabaSettings.Load();
            if (!HasKeys(settings))
                throw new InvalidOperationException(
                    "Toaba isn't set up: enter the app ID and publishable key in Project Settings → Toaba.");
            return new ToabaClient(settings.AppId, settings.PublishableKey);
        }

        internal static bool HasKeys(ToabaSettings settings) =>
            settings != null && !string.IsNullOrWhiteSpace(settings.AppId) && !string.IsNullOrWhiteSpace(settings.PublishableKey);

        internal static string Required(string value, string name) =>
            string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name} is required.", name) : value.Trim();

        // Statics survive entering Play Mode when domain reload is off.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetShared() => shared = null;
    }
}
