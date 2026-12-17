using System;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// Who is signed in, to which org, and signing in and out. A sign-in waiting for approval is kept
    /// in the session, so it carries on after a domain reload.
    /// </summary>
    internal sealed class AccountSection
    {
        const string PendingKey = "Toaba.SignIn";
        static GUIStyle codeStyle;

        readonly Action repaint;
        CancellationTokenSource signingIn;
        DeviceAuthorization device;
        string error;

        public AccountSection(Action repaint)
        {
            this.repaint = repaint;
            if (Pending() is { } pending)
                SignIn(_ => Task.FromResult(pending));
        }

        static DeviceAuthorization Pending() =>
            Json.Deserialize<DeviceAuthorization>(SessionState.GetString(PendingKey, "")) is { } pending
            && pending.ExpireTime > DateTimeOffset.UtcNow
                ? pending
                : null;

        public void Draw()
        {
            var login = EditorLogin.Current.Login;
            if (signingIn != null)
                DrawSigningIn();
            else if (login != null)
            {
                if (login.Person != null)
                    EditorGUILayout.LabelField("Signed in as", login.Person);
                EditorGUILayout.LabelField("Org", login.Org.Name);
                if (GUILayout.Button("Sign out", GUILayout.Width(120)))
                    SignOut();
            }
            else
            {
                EditorGUILayout.LabelField(
                    "Sign in with your Toaba account to pick your app and generate game data code.", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Sign in", GUILayout.Width(120)))
                    SignIn(Start);
            }
            if (error != null)
                EditorGUILayout.HelpBox(error, MessageType.Error);
        }

        void DrawSigningIn()
        {
            if (device == null)
                EditorGUILayout.LabelField("Starting the sign-in…");
            else
            {
                EditorGUILayout.LabelField("Approve the sign-in in your browser if it shows this code:", EditorStyles.wordWrappedLabel);
                codeStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 20 };
                EditorGUILayout.SelectableLabel(device.UserCode, codeStyle, GUILayout.Height(30));
                if (GUILayout.Button("Open the page again", GUILayout.Width(160)))
                    Application.OpenURL(device.Page);
            }
            if (GUILayout.Button("Cancel", GUILayout.Width(120)))
                Cancel();
        }

        public void Cancel() => signingIn?.Cancel();

        static async Task<DeviceAuthorization> Start(CancellationToken cancellation)
        {
            var started = await EditorLogin.Current.StartSignInAsync(cancellation);
            SessionState.SetString(PendingKey, Json.Serialize(started));
            Application.OpenURL(started.Page);
            return started;
        }

        async void SignIn(Func<CancellationToken, Task<DeviceAuthorization>> start)
        {
            using var cancel = new CancellationTokenSource();
            signingIn = cancel;
            error = null;
            try
            {
                device = await start(cancel.Token);
                repaint();
                await EditorLogin.Current.WaitForSignInAsync(device, cancel.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception failure)
            {
                error = failure is ToabaException { Code: ErrorCodes.AccessDenied or ErrorCodes.ExpiredToken }
                    ? failure.Message
                    : $"Couldn't sign in. {failure.Message}";
            }
            finally
            {
                SessionState.EraseString(PendingKey);
                signingIn = null;
                device = null;
                repaint();
            }
        }

        async void SignOut()
        {
            error = null;
            try
            {
                await EditorLogin.Current.SignOutAsync();
            }
            catch (Exception failure)
            {
                error = $"Signed out of the editor. Toaba couldn't end the login ({failure.Message}); revoke it in the dashboard.";
            }
            repaint();
        }
    }
}
