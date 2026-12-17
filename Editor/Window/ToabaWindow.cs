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
        FunctionsSection functions;
        ContentSection content;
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
            functions = new FunctionsSection(RepaintIfOpen);
            content = new ContentSection(RepaintIfOpen);
            EditorLogin.Current.Changed += RepaintIfOpen;
            FunctionsWatch.Checked += RepaintIfOpen;
            ContentSection.Released += content.Reload;
            FunctionsWatch.Check();
        }

        void OnDisable()
        {
            EditorLogin.Current.Changed -= RepaintIfOpen;
            FunctionsWatch.Checked -= RepaintIfOpen;
            ContentSection.Released -= content.Reload;
        }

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
                    {
                        var listed = app.Lists(settings?.AppId);
                        WindowGui.Card("Game data", GameDataSection.About, () => gameData.Draw(settings, listed));
                        WindowGui.Card("Functions", FunctionsSection.About, () => functions.Draw(settings, listed));
                        WindowGui.Card("Content", ContentSection.About, () => content.Draw(settings, listed));
                    }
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

        /// <summary>The two parts of a key such as app_1/main, which a <see cref="Remote{T}"/> reads by.</summary>
        internal static (string First, string Second) Split(string key)
        {
            var parts = key.Split('/', 2);
            return (parts[0], parts[1]);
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

    /// <summary>What a card's last action did, kept in the session so it outlasts a domain reload.</summary>
    internal sealed class ResultLine
    {
        readonly string key;

        public ResultLine(string key)
        {
            this.key = key;
            Line = SessionState.GetString(key, "") is { Length: > 0 } line ? line : null;
            Failed = SessionState.GetBool(key + ".Failed", false);
        }

        public string Line { get; private set; }

        public bool Failed { get; private set; }

        public void Set(bool failed, string line)
        {
            (Failed, Line) = (failed, line);
            Keep(failed, line);
        }

        /// <summary>Keeps a line to show after a domain reload, leaving what is shown now.</summary>
        public void Keep(bool failed, string line)
        {
            SessionState.SetString(key, line ?? "");
            SessionState.SetBool(key + ".Failed", failed);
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
