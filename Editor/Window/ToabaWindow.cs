using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>Toaba in the editor: the login, the project's app, and a section for each tool.</summary>
    internal sealed class ToabaWindow : EditorWindow
    {
        internal const string Name = "the Toaba window";

        AccountSection account;
        AppSection app;
        GameDataSection gameData;
        Vector2 scroll;

        [MenuItem("Tools/Toaba/Open Window")]
        public static void Open() => GetWindow<ToabaWindow>("Toaba");

        void OnEnable()
        {
            account = new AccountSection(RepaintIfOpen);
            app = new AppSection(RepaintIfOpen);
            gameData = new GameDataSection(RepaintIfOpen);
            EditorLogin.Current.Changed += RepaintIfOpen;
        }

        void OnDisable() => EditorLogin.Current.Changed -= RepaintIfOpen;

        void OnDestroy() => account.Cancel();

        void RepaintIfOpen()
        {
            if (this != null)
                Repaint();
        }

        void OnGUI()
        {
            var settings = ToabaSettings.Load();
            using var scrolled = new EditorGUILayout.ScrollViewScope(scroll);
            scroll = scrolled.scrollPosition;
            Box("Account", account.Draw);
            Box("App", () => app.Draw(settings));
            Box("Game data", () => gameData.Draw(settings, app.Lists(settings?.AppId)));
        }

        static void Box(string title, Action draw)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                draw();
            }
        }

        /// <summary>Sets string fields of the project's settings, with undo.</summary>
        internal static void SetSettings(ToabaSettings settings, params (string Property, string Value)[] values)
        {
            var serialized = new SerializedObject(settings);
            foreach (var (property, value) in values)
                serialized.FindProperty(property).stringValue = value;
            if (serialized.ApplyModifiedProperties())
                AssetDatabase.SaveAssetIfDirty(settings);
        }
    }

    /// <summary>What the window reads from Toaba for one key, such as an org's apps, read again when the key changes.</summary>
    internal sealed class Remote<T> where T : class
    {
        readonly Func<string, Task<T>> read;
        readonly Action repaint;
        string key;

        public Remote(Func<string, Task<T>> read, Action repaint)
        {
            this.read = read;
            this.repaint = repaint;
        }

        public T Value { get; private set; }

        public string Error { get; private set; }

        public void For(string wanted)
        {
            if (wanted == key)
                return;
            key = wanted;
            Value = null;
            Error = null;
            if (wanted != null)
                Read(wanted);
        }

        public void Reload()
        {
            Error = null;
            if (key != null)
                Read(key);
        }

        async void Read(string wanted)
        {
            try
            {
                Value = await read(wanted);
            }
            catch (Exception error)
            {
                Error = error.Message;
            }
            repaint();
        }
    }

    /// <summary>A dropdown's items with their labels.</summary>
    internal sealed class Choices<T>
    {
        public readonly List<T> Items;
        public readonly string[] Labels;

        public Choices(IEnumerable<T> items, Func<T, string> label)
        {
            Items = items.ToList();
            Labels = Items.Select(label).ToArray();
        }
    }
}
