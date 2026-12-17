using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// The developer's login on this machine, which the editor's tools call Toaba with. It lives in the
    /// user's secure store, one per Toaba URL, shared by every project and every open editor; the
    /// store always has the newest tokens, since each refresh replaces both.
    /// </summary>
    internal sealed class EditorLogin
    {
        internal const string Ended = "Your Toaba login has ended. Sign in again in " + ToabaWindow.Name + ".";
        static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);
        static readonly RequestOptions Upload = new RequestOptions { TimeoutSeconds = 5 * 60 };
        static EditorLogin current;

        readonly ApiClient api;
        readonly SavedValues store;
        readonly string key;
        readonly Func<DateTimeOffset> now;
        Task<Login> refreshing;

        public static EditorLogin Current => current ??= new EditorLogin(
            ApiClient.DefaultUrl("https://manage.toaba.io"),
            SecureStore.ForPlatform(
                "editor", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toaba", "Editor")));

        public Login Login { get; private set; }

        public event Action Changed;

        public EditorLogin(string url, ISecureStore store, Func<TimeSpan, CancellationToken, Awaitable> wait = null, Func<DateTimeOffset> now = null)
        {
            api = new ApiClient(null, url, wait ?? DelayAsync);
            this.store = new SavedValues(store);
            key = StoreKey(api.Url(""));
            this.now = now ?? (() => DateTimeOffset.UtcNow);
            Login = this.store.Load<Login>(key);
        }

        // Escaped, since a file holds it on some platforms.
        internal static string StoreKey(string url) => "login-" + Uri.EscapeDataString(url);

        // Without frames, which Edit Mode runs only when something asks for them.
        static async Awaitable DelayAsync(TimeSpan duration, CancellationToken cancellation) => await Task.Delay(duration, cancellation);

        public Task<DeviceAuthorization> StartSignInAsync(CancellationToken cancellation) => DeviceLogin.StartAsync(api, now(), cancellation);

        /// <summary>Waits for the person to approve the device login, then reads who signed in and keeps the login.</summary>
        public async Task WaitForSignInAsync(DeviceAuthorization device, CancellationToken cancellation)
        {
            var tokens = await DeviceLogin.WaitForApprovalAsync(api, device, cancellation);
            var who = (await RequestAsync("GET", "/v1/iam/access_tokens/current", null, null, tokens.AccessToken, cancellation)).Data<CurrentToken>();
            if (who?.Org?.Id == null)
                throw new ToabaException(ErrorCodes.UnexpectedResponse, "Couldn't read who signed in from Toaba's answer.");
            Keep(Login.From(tokens, now(), who.Org, who.Owner?.Email ?? who.Owner?.Name));
        }

        /// <summary>Forgets the login and ends it on Toaba.</summary>
        public async Task SignOutAsync()
        {
            var ending = Reload();
            Forget();
            if (ending != null)
                await DeviceLogin.RevokeAsync(api, ending.RefreshToken, CancellationToken.None);
        }

        public DateTimeOffset Now => now();

        public async Task<T> GetAsync<T>(string path, CancellationToken cancellation = default) =>
            (await SendAsync("GET", path, null, null, cancellation)).Data<T>();

        /// <summary>Puts <paramref name="content"/>, such as a zip, taking up to five minutes.</summary>
        public async Task<T> PutAsync<T>(string path, byte[] content, string contentType, CancellationToken cancellation = default) =>
            (await SendAsync("PUT", path, content, contentType, cancellation, Upload)).Data<T>();

        /// <summary>Sends <paramref name="body"/> as JSON, or nothing when it is null, and answers the response to read.</summary>
        public Task<ApiResponse> JsonAsync(string method, string path, object body, CancellationToken cancellation = default) =>
            SendAsync(method, path, body == null ? null : Encoding.UTF8.GetBytes(Json.Serialize(body)), "application/json", cancellation);

        public async Task WaitAsync(TimeSpan duration, CancellationToken cancellation) => await api.WaitAsync(duration, cancellation);

        public async Task<IReadOnlyList<T>> ListAsync<T>(string path, CancellationToken cancellation = default)
        {
            async Task<IEnumerable<T>> From(string pageToken)
            {
                var url = pageToken == null ? path : path + (path.Contains('?') ? "&" : "?") + ApiClient.QueryString(new[] { ("page_token", pageToken) });
                var page = (await SendAsync("GET", url, null, null, cancellation)).Body<Page<T>>();
                return string.IsNullOrEmpty(page.NextPageToken) ? page.Data : page.Data.Concat(await From(page.NextPageToken));
            }

            return (await From(null)).ToList();
        }

        // A refused token is tried again once when another editor has replaced the login meanwhile.
        async Task<ApiResponse> SendAsync(
            string method, string path, byte[] content, string contentType, CancellationToken cancellation, RequestOptions extra = null)
        {
            async Task<ApiResponse> Send(Login login, bool retry)
            {
                try
                {
                    return await RequestAsync(method, path, content, contentType, login.AccessToken, cancellation, extra);
                }
                catch (ToabaException error) when (error.Status == 401)
                {
                    return retry && Replaced(login) is { } replaced ? await Send(replaced, false) : throw Refused(login, error);
                }
            }

            return await Send(await FreshAsync(), true);
        }

        Task<ApiResponse> RequestAsync(
            string method, string path, byte[] content, string contentType, string accessToken, CancellationToken cancellation,
            RequestOptions extra = null) =>
            EditorLoop.RunAsync(async () => await api.SendBytesAsync(method, path, content, contentType, accessToken, cancellation, extra));

        // The stored login, renewed first when it expires within a few minutes, one renewal at a time.
        async Task<Login> FreshAsync()
        {
            var stored = Reload() ?? throw new ToabaException(ErrorCodes.Unauthenticated, Ended);
            if (now() + Grace < stored.ExpireTime)
                return stored;

            var refresh = refreshing ??= RefreshAsync(stored);
            try
            {
                return await refresh;
            }
            finally
            {
                if (refreshing == refresh)
                    refreshing = null;
            }
        }

        async Task<Login> RefreshAsync(Login expiring)
        {
            try
            {
                var renewed = expiring.Renewed(await DeviceLogin.RefreshAsync(api, expiring.RefreshToken, CancellationToken.None), now());
                Keep(renewed);
                return renewed;
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.InvalidGrant || error.Status == 401)
            {
                return Replaced(expiring) ?? throw Refused(expiring, error);
            }
        }

        Login Replaced(Login refused) => Reload() is { } stored && stored.RefreshToken != refused.RefreshToken ? stored : null;

        ToabaException Refused(Login refused, ToabaException error)
        {
            if (Reload()?.RefreshToken == refused.RefreshToken)
                Forget();
            return new ToabaException(ErrorCodes.Unauthenticated, Ended, error.Status, requestId: error.RequestId);
        }

        Login Reload() => Set(store.Load<Login>(key));

        void Keep(Login kept)
        {
            store.Save(key, kept);
            Set(kept);
        }

        void Forget()
        {
            store.Forget(key);
            Set(null);
        }

        Login Set(Login login)
        {
            var changed = login?.RefreshToken != Login?.RefreshToken;
            Login = login;
            if (changed)
                Changed?.Invoke();
            return login;
        }

        sealed class CurrentToken
        {
            public Owner Owner { get; set; }
            public LoginOrg Org { get; set; }
        }

        sealed class Owner
        {
            public string Name { get; set; }
            public string Email { get; set; }
        }
    }

    internal sealed class Listed
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }
}
