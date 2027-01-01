using System;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// One Toaba app. The static services use the app set in Project Settings → Toaba, and game
    /// data and player state always follow that app. A client created for another app serves its
    /// Players, Functions, Status, Clock and Content.
    /// </summary>
    public sealed class ToabaClient
    {
        static ToabaClient shared;

        readonly ApiClient api;
        readonly SavedValues savedValues;
        readonly AppLifecycle lifecycle;
        readonly Retries retries;
        StatusService status;
        ContentService content;
        GameDataService gameData;
        FunctionsService functions;
        StateService state;
        OffersService offers;

        /// <summary>The ID of the client's app.</summary>
        public string AppId { get; }

        /// <summary>The app's player on this device.</summary>
        public PlayersService Players { get; }

        /// <summary>Created on first use of it or <see cref="Clock"/>, which starts the first sync.</summary>
        public StatusService Status => status ??= new StatusService(AppId, api, lifecycle: lifecycle);

        /// <summary>The app's time from Toaba, synced with <see cref="Status"/>.</summary>
        public ClockService Clock => Status.Clock;

        /// <summary>The app's content buckets.</summary>
        public ContentService Content
        {
            get => content ??= new ContentService(AppId, api);
            internal set => content = value;
        }

        /// <summary>Created on first use, for the player's channel.</summary>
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
            get => offers ??= new OffersService(Players, Clock, GameData, State, retries, lifecycle);
            set => offers = value;
        }

        /// <summary>A client for the app with this ID, using its publishable key from the dashboard.</summary>
        public ToabaClient(string appId, string publishableKey)
            : this(Required(appId, nameof(appId)), new ApiClient(Required(publishableKey, nameof(publishableKey))), null)
        {
        }

        internal ToabaClient(string appId, ApiClient api, ISecureStore store, IBrowser browser = null)
        {
            AppId = appId;
            this.api = api;
            savedValues = new SavedValues(store ?? SecureStore.ForPlatform(appId));
            lifecycle = Application.isPlaying ? AppLifecycle.Create() : null;
            Players = new PlayersService(api.WithHeaders(ClientContext.Headers()), savedValues, browser, lifecycle);
            retries = new Retries(api, Players, lifecycle);
        }

        internal static ToabaClient Shared
        {
            get => shared ??= FromSettings();
            set => shared = value;
        }

        /// <summary>Whether the app's ID and key are entered, so <see cref="Shared"/> can be used.</summary>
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

        // Statics survive entering Play Mode when domain reload is off. GameDataSchema is left
        // alone: generated code registers at this same stage, in no set order.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetShared() => shared = null;
    }
}
