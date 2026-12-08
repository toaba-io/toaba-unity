using UnityEngine;

namespace Toaba
{
    // Edited in Project Settings → Toaba. It lives in a Resources folder so builds include it.
    internal sealed class ToabaSettings : ScriptableObject
    {
        public const string ResourceName = "ToabaSettings";

        [SerializeField] string appId;
        [SerializeField] string publishableKey;
        [SerializeField] string contentEnvironment;
        [SerializeField] string contentBucket;
        [SerializeField] string contentTag;
        [SerializeField] string gameDataBookmark;

        public string AppId => appId;
        public string PublishableKey => publishableKey;

        /// <summary>The content set Addressables loads from, unless the game sets another.</summary>
        public string ContentEnvironment => contentEnvironment;

        public string ContentBucket => contentBucket;
        public string ContentTag => contentTag;

        /// <summary>The bookmark the game data comes from; production when empty.</summary>
        public string GameDataBookmark => gameDataBookmark;

        public static ToabaSettings Load() => Resources.Load<ToabaSettings>(ResourceName);
    }
}
