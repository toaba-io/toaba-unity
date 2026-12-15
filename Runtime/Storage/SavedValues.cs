using System;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    // Values kept as JSON in the device's secure store.
    internal sealed class SavedValues
    {
        readonly ISecureStore store;

        public SavedValues(ISecureStore store) => this.store = store;

        /// <summary>The value saved under the key, or null when there's none or it can't be read.</summary>
        public T Load<T>(string key) where T : class
        {
            string saved = null;
            UseStore("read", () => saved = store.Read(key));
            if (saved == null)
                return null;
            try
            {
                return Json.Deserialize<T>(saved);
            }
            catch (JsonException)
            {
                Forget(key);
                return null;
            }
        }

        public void Save(string key, object value) => UseStore("save", () => store.Write(key, Json.Serialize(value)));

        public void Forget(string key) => UseStore("delete", () => store.Delete(key));

        // A failing store mustn't fail the call: what is in memory still works until the game quits.
        static void UseStore(string action, Action use)
        {
            try
            {
                use();
            }
            catch (Exception error)
            {
                Debug.LogError($"Toaba couldn't {action} its saved data: {error.Message}");
            }
        }
    }
}
