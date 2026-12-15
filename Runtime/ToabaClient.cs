using System;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// One Toaba app. The static services use the app set in Project Settings → Toaba; create a
    /// client only to use another app.
    /// </summary>
    public sealed class ToabaClient
    {
        static ToabaClient shared;

        readonly ApiClient api;
        AppLifecycle lifecycle;
        StatusService status;
        ContentService content;
        GameDataService gameData;
        FunctionsService functions;
        StateService state;

        public string AppId { get; }

        public PlayersService Players { get; }

        /// <summary>Created on first use of it or <see cref="Clock"/>, which starts the first sync.</summary>
        public StatusService Status => status ??= new StatusService(AppId, api, lifecycle: Lifecycle);

        public ClockService Clock => Status.Clock;

        public ContentService Content
        {
            get => content ??= new ContentService(AppId, api);
            internal set => content = value;
        }

        /// <summary>Created on first use, for the player's channel.</summary>
        internal GameDataService GameData
        {
            get => gameData ??= new GameDataService(AppId, api, Players, lifecycle: Lifecycle);
            set => gameData = value;
        }

        public FunctionsService Functions => functions ??= new FunctionsService(api, Players, () => gameData, () => state);

        internal StateService State
        {
            get => state ??= new StateService(Players, Clock, Lifecycle);
            set => state = value;
        }

        // One for the services, while the game plays.
        AppLifecycle Lifecycle => lifecycle ??= Application.isPlaying ? AppLifecycle.Create() : null;

        public ToabaClient(string appId, string publishableKey)
            : this(Required(appId, nameof(appId)), new ApiClient(Required(publishableKey, nameof(publishableKey))), null)
        {
        }

        internal ToabaClient(string appId, ApiClient api, ISecureStore store, IBrowser browser = null)
        {
            AppId = appId;
            this.api = api;
            Players = new PlayersService(
                api.WithHeaders(ClientContext.Headers()), store ?? SecureStore.ForPlatform(appId), browser, Lifecycle);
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
