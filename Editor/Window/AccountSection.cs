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

        public bool SigningIn => signingIn != null;

        static DeviceAuthorization Pending() =>
            Json.Deserialize<DeviceAuthorization>(SessionState.GetString(PendingKey, "")) is { } pending
            && pending.ExpireTime > DateTimeOffset.UtcNow
                ? pending
                : null;

        /// <summary>The window while no one is signed in: the welcome, or the sign-in under way.</summary>
        public void Draw() => WindowGui.Welcome(signingIn != null ? DrawSigningIn : DrawSignedOut);

        public void DrawStrip(Login login)
        {
            WindowGui.HeaderLines(login.Person ?? login.Org.Name, login.Person == null ? null : login.Org.Name);
            GUILayout.Space(10);
            if (WindowGui.HeaderButton("Sign out"))
                SignOut();
        }

        void DrawSignedOut()
        {
            WindowGui.Lead("Connect this project to its Toaba app, generate code for its game data, deploy its functions and release its content.");
            GUILayout.Space(16);
            WindowGui.Row(() =>
            {
                if (WindowGui.Primary("Sign in"))
                    SignIn(Start);
            }, centered: true);
            GUILayout.Space(6);
            WindowGui.Note("You approve the sign-in in your browser.");
            if (error != null)
            {
                GUILayout.Space(10);
                WindowGui.Notice(error, MessageType.Error);
            }
        }

        void DrawSigningIn()
        {
            if (device == null)
                WindowGui.Lead("Starting the sign-in…");
            else
            {
                WindowGui.Lead("Approve the sign-in in your browser if it shows this code:");
                GUILayout.Space(10);
                WindowGui.Code(device.UserCode);
            }
            GUILayout.Space(14);
            WindowGui.Row(() =>
            {
                if (device != null && WindowGui.Secondary("Open the page again"))
                    Application.OpenURL(device.Page);
                if (WindowGui.Secondary("Cancel"))
                    Cancel();
            }, centered: true);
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
