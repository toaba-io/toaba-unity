using System;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    internal sealed class SavedValues
    {
        readonly ISecureStore store;

        public SavedValues(ISecureStore store) => this.store = store;

        /// <summary>Null when there is no value or it can't be read.</summary>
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

        // A failing store doesn't fail the call: the value in memory works until the game closes.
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
