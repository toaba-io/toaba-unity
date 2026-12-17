using System;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>The window's look: the header, cards, rows and buttons, in both editor skins.</summary>
    internal static class WindowGui
    {
        public const float LabelWidth = 120;
        const float HeaderHeight = 48;
        const float LogoHeight = 28;
        const float ButtonWidth = 160;

        public static readonly Texture2D Icon = Load("80ef09ddc4524d57a58e74870afe0b55");
        static readonly Texture2D Logo = Load("45d72a3813b74a17a4ac548b90b30e76");
        static readonly Texture2D DarkLogo = Load("eec6a0f00fdd46199385b75f4aaf20b2");

        static Styles styles;

        static Styles Style => styles?.Pro == EditorGUIUtility.isProSkin ? styles : styles = new Styles();

        static Texture2D Load(string guid) => AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));

        public static void Header(Action right)
        {
            using (new EditorGUILayout.HorizontalScope(Style.Header))
            {
                var logo = EditorGUIUtility.isProSkin ? DarkLogo : Logo;
                var rect = GUILayoutUtility.GetRect(LogoHeight * 3, HeaderHeight, GUILayout.ExpandWidth(false));
                if (logo != null)
                    GUI.DrawTexture(rect, logo, ScaleMode.ScaleToFit);
                GUILayout.FlexibleSpace();
                right?.Invoke();
            }
        }

        public static void HeaderLines(string top, string bottom) =>
            Middle(() =>
            {
                GUILayout.Label(top, Style.HeaderTop);
                if (bottom != null)
                    GUILayout.Label(bottom, Style.HeaderBottom);
            });

        public static bool HeaderButton(string text) => Middle(() => GUILayout.Button(text, EditorStyles.miniButton));

        static void Middle(Action draw) =>
            Middle(() =>
            {
                draw();
                return true;
            });

        static T Middle<T>(Func<T> draw)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Height(HeaderHeight)))
            {
                GUILayout.FlexibleSpace();
                var drawn = draw();
                GUILayout.FlexibleSpace();
                return drawn;
            }
        }

        public static void Footer(Action draw)
        {
            using (new EditorGUILayout.HorizontalScope(Style.Footer))
                draw();
        }

        public static void Card(string title, string about, Action draw)
        {
            using (new EditorGUILayout.VerticalScope(Style.Card))
            {
                GUILayout.Label(title, Style.Title);
                GUILayout.Label(about, Style.About);
                GUILayout.Space(8);
                draw();
            }
        }

        /// <summary>A narrow centered column, for the window's signed-out states.</summary>
        public static void Welcome(Action draw)
        {
            GUILayout.Space(28);
            Row(() =>
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.MaxWidth(380)))
                    draw();
            }, centered: true);
        }

        public static void Lead(string text) => GUILayout.Label(text, Style.Lead);

        public static void Note(string text) => GUILayout.Label(text, Style.Note);

        public static void Muted(string text) => GUILayout.Label(text, Style.About);

        public static void Notice(string text, MessageType type) =>
            GUILayout.Label(new GUIContent(text, NoticeIcon(type)), Style.Notice);

        static Texture NoticeIcon(MessageType type) =>
            type switch
            {
                MessageType.Error => EditorGUIUtility.IconContent("console.erroricon").image,
                MessageType.Warning => EditorGUIUtility.IconContent("console.warnicon").image,
                MessageType.Info => EditorGUIUtility.IconContent("console.infoicon").image,
                _ => null,
            };

        /// <summary>An item of a checklist, marked done or missing.</summary>
        public static void Check(bool done, string text) =>
            GUILayout.Label(new GUIContent(text, EditorGUIUtility.IconContent(done ? "TestPassed" : "console.warnicon.sml").image), Style.Rich);

        /// <summary>A line that may hold &lt;b&gt;, with a button that reads what it says again.</summary>
        public static void Line(string text, Action refresh)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(text, Style.Rich);
                Refresh(refresh);
            }
        }

        public static void Indented(Action draw)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(14);
                using (new EditorGUILayout.VerticalScope())
                    draw();
            }
        }

        public static void Code(string code) =>
            Row(() =>
            {
                using (new EditorGUILayout.VerticalScope(Style.CodeBox, GUILayout.Width(260)))
                    EditorGUILayout.SelectableLabel(code, Style.Code, GUILayout.Height(40));
            }, centered: true);

        public static void Row(Action draw, bool centered = false)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                draw();
                if (centered)
                    GUILayout.FlexibleSpace();
            }
        }

        public static bool Primary(string text) => GUILayout.Button(text, Style.Primary, GUILayout.MinWidth(ButtonWidth));

        public static bool Secondary(string text) => GUILayout.Button(text, Style.Secondary, GUILayout.MinWidth(ButtonWidth));

        public static void Dropdown<T>(string label, Choices<T> choices, int index, string placeholder, Action<T> pick, Action refresh = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var field = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(true), EditorGUIUtility.TrTempContent(label));
                var picked = choices != null && index >= 0;
                using (new EditorGUI.DisabledScope(choices == null || choices.Items.Count == 0))
                    if (EditorGUI.DropdownButton(
                            field, picked ? choices.Labels[index] : EditorGUIUtility.TrTempContent(placeholder), FocusType.Keyboard,
                            picked ? EditorStyles.popup : Style.Placeholder))
                        EditorUtility.DisplayCustomMenu(field, choices.Labels, index, (_, _, chosen) => pick(choices.Items[chosen]), null);
                if (refresh != null)
                    Refresh(refresh);
            }
        }

        static void Refresh(Action refresh)
        {
            if (GUILayout.Button(Style.Refresh, EditorStyles.miniButton, GUILayout.Width(28)))
                refresh();
        }

        /// <summary>The box with what a card's last action did, when it did something.</summary>
        public static void Result(ResultLine result)
        {
            if (result.Line != null)
                Notice(result.Line, result.Failed ? MessageType.Error : MessageType.Info);
        }

        public static string Ago(TimeSpan elapsed) =>
            elapsed.TotalMinutes < 1 ? "just now"
            : elapsed.TotalHours < 1 ? $"{(int)elapsed.TotalMinutes} min ago"
            : elapsed.TotalDays < 1 ? $"{(int)elapsed.TotalHours} h ago"
            : (int)elapsed.TotalDays == 1 ? "1 day ago"
            : $"{(int)elapsed.TotalDays} days ago";

        public static void Value(string label, string value) =>
            EditorGUI.SelectableLabel(
                EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(true), EditorGUIUtility.TrTempContent(label)), value);

        /// <summary>A value with small buttons after it, such as one that changes it.</summary>
        public static void Value(string label, string value, params (string Text, Action Pressed)[] buttons)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Value(label, value);
                foreach (var (text, pressed) in buttons)
                    if (GUILayout.Button(text, EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                        pressed();
            }
        }

        sealed class Styles
        {
            public readonly bool Pro = EditorGUIUtility.isProSkin;

            public readonly GUIStyle Header = new GUIStyle(EditorStyles.toolbar)
            {
                fixedHeight = 0, padding = new RectOffset(12, 12, 0, 0), margin = new RectOffset(0, 0, 0, 0),
            };

            public readonly GUIStyle Footer = new GUIStyle(EditorStyles.toolbar)
            {
                fixedHeight = 0, padding = new RectOffset(10, 10, 5, 5), margin = new RectOffset(0, 0, 0, 0),
            };

            public readonly GUIStyle HeaderTop = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight, stretchWidth = true };
            public readonly GUIStyle HeaderBottom = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight, stretchWidth = true, normal = { textColor = Grey } };
            public readonly GUIStyle Card = new GUIStyle(EditorStyles.helpBox) { padding = new RectOffset(12, 12, 10, 12), margin = new RectOffset(10, 10, 10, 10) };
            public readonly GUIStyle Title = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13 };
            public readonly GUIStyle About = new GUIStyle(EditorStyles.wordWrappedLabel) { normal = { textColor = Grey } };
            public readonly GUIStyle Rich = new GUIStyle(EditorStyles.wordWrappedLabel) { richText = true };
            public readonly GUIStyle Lead = new GUIStyle(EditorStyles.wordWrappedLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 13 };
            public readonly GUIStyle Note = new GUIStyle(EditorStyles.wordWrappedLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Grey } };
            public readonly GUIStyle Notice = new GUIStyle(EditorStyles.helpBox) { fontSize = EditorStyles.label.fontSize, padding = new RectOffset(8, 8, 6, 6) };
            public readonly GUIStyle CodeBox = new GUIStyle(EditorStyles.helpBox) { padding = new RectOffset(8, 8, 6, 6) };
            public readonly GUIStyle Code = new GUIStyle(EditorStyles.boldLabel) { fontSize = 26, alignment = TextAnchor.MiddleCenter };
            public readonly GUIStyle Secondary = new GUIStyle(GUI.skin.button) { fixedHeight = 30, padding = new RectOffset(20, 20, 0, 0) };
            public readonly GUIStyle Primary;

            public Styles() => Primary = new GUIStyle(Secondary) { fontStyle = FontStyle.Bold };

            public readonly GUIStyle Placeholder = new GUIStyle(EditorStyles.popup)
            {
                normal = { textColor = Grey }, hover = { textColor = Grey }, focused = { textColor = Grey }, active = { textColor = Grey },
            };

            public readonly GUIContent Refresh = EditorGUIUtility.TrIconContent("Refresh", "Read again");

            static Color Grey => EditorStyles.label.normal.textColor * new Color(1, 1, 1, 0.7f);
        }
    }
}
