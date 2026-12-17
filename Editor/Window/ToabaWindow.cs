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
        const string Docs = "https://docs.toaba.io/docs/engines/unity";

        AccountSection account;
        AppSection app;
        GameDataSection gameData;
        Vector2 scroll;

        [MenuItem("Tools/Toaba/Open Window")]
        public static void Open() => GetWindow<ToabaWindow>();

        void OnEnable()
        {
            titleContent = new GUIContent("Toaba", WindowGui.Icon);
            minSize = new Vector2(380, 320);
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
            var login = account.SigningIn ? null : EditorLogin.Current.Login;
            EditorGUIUtility.labelWidth = WindowGui.LabelWidth;
            WindowGui.Header(login == null ? null : () => account.DrawStrip(login));
            using (var scrolled = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = scrolled.scrollPosition;
                if (login == null)
                    account.Draw();
                else
                {
                    WindowGui.Card("App", AppSection.About, () => app.Draw(settings, login));
                    if (app.Read)
                        WindowGui.Card("Game data", GameDataSection.About, () => gameData.Draw(settings, app.Lists(settings?.AppId)));
                }
            }
            WindowGui.Footer(DrawFooter);
            EditorGUIUtility.labelWidth = 0;
        }

        static void DrawFooter()
        {
            var show = WindowStartup.ShowAtStartup;
            if (GUILayout.Toggle(show, "Show at startup") != show)
                WindowStartup.ShowAtStartup = !show;
            GUILayout.FlexibleSpace();
            if (EditorGUILayout.LinkButton("Documentation"))
                Application.OpenURL(Docs);
            GUILayout.Space(8);
            if (EditorGUILayout.LinkButton("Project settings"))
                ToabaSettingsProvider.Open();
        }

        /// <summary>Sets a string field of the project's settings, with undo.</summary>
        internal static void SetSetting(ToabaSettings settings, string property, string value)
        {
            var serialized = new SerializedObject(settings);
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

        public string Waiting(string what) => Error != null ? $"Couldn't read {what}" : $"Reading {what}…";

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
        public readonly GUIContent[] Labels;

        public Choices(IEnumerable<T> items, Func<T, string> label)
        {
            Items = items.ToList();
            Labels = Items.Select(item => new GUIContent(label(item))).ToArray();
        }
    }
}
