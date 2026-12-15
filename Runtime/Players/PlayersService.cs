using System;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    public enum SignOutReason
    {
        /// <summary>The game signed the player out.</summary>
        Requested,

        /// <summary>Toaba ended the session, for example because it expired or was revoked.</summary>
        SessionEnded,
    }

    public enum SignOutScope
    {
        ThisDevice,
        Everywhere,
        OtherDevices,
    }

    /// <summary>The player of one Toaba app. Most games use <see cref="Players"/>.</summary>
    public sealed partial class PlayersService
    {
        internal const string MainChannel = "main";
        const int RefreshMarginSeconds = 300;
        const int RenewalAgeSeconds = 300;
        static readonly Regex ProfileName = new Regex("^[a-z0-9_-]{1,30}$");

        readonly ApiClient api;
        readonly ISecureStore store;
        readonly IBrowser browser;
        readonly Task<Exception> ready;
        Session session;
        EmailVerification pendingEmail;
        bool exchanging;

        /// <summary>Raised when the player signs in, not when a saved session is restored.</summary>
        public event Action SignedIn;

        /// <summary>
        /// Raised when the game signs the player out, and when the SDK learns Toaba ended the session:
        /// on a call, at launch, on return to the foreground or on a profile switch.
        /// </summary>
        public event Action<SignOutReason> SignedOut;

        /// <summary>Raised when the session is replaced or ended, which can change <see cref="Channel"/>.</summary>
        internal event Action SessionChanged;

        /// <summary>True from startup when a session was saved on an earlier launch.</summary>
        public bool IsSignedIn => session != null;

        public string PlayerId => session?.PlayerId;

        /// <summary>The channel in the access token's attributes; main when signed out or the token names none.</summary>
        internal string Channel => session?.Channel ?? MainChannel;

        /// <summary>Which saved player on this device is in use. See <see cref="SwitchProfile"/>.</summary>
        public string Profile { get; private set; } = "default";

        /// <summary>
        /// The emailed code still waiting to be entered, even after a restart, or null. Show the
        /// code screen again when it's set.
        /// </summary>
        public EmailVerification PendingEmail =>
            pendingEmail != null && !(pendingEmail.ExpireTime <= DateTimeOffset.UtcNow) ? pendingEmail : null;

        string PendingKey => Profile + ".email";

        static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        internal PlayersService(ApiClient api, ISecureStore store, IBrowser browser = null, AppLifecycle lifecycle = null)
        {
            this.api = api;
            this.store = store;
            this.browser = browser ?? Browser.ForPlatform();
            Restore();
            ready = StartUpAsync();
            if (lifecycle != null)
                lifecycle.Resumed += RenewIfAged;
        }

        /// <summary>
        /// Renews a saved session, waiting up to 3 seconds, and on WebGL finishes a browser sign-in
        /// the page returned from, throwing its failure. Await it before reading <see cref="IsSignedIn"/>
        /// at startup. When Toaba ended the saved session, <see cref="SignedOut"/> is raised, during it or later.
        /// </summary>
        public async Awaitable ReadyAsync()
        {
            var failure = await ready;
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }

        internal Task Ready => ready;

        /// <summary>
        /// Switches to another saved player on this device, such as a second player for testing,
        /// and restores and renews its session if it has one. The current player stays saved under its profile.
        /// At startup, await <see cref="ReadyAsync"/> first.
        /// </summary>
        public void SwitchProfile(string profile)
        {
            if (!ProfileName.IsMatch(profile ?? ""))
                throw new ArgumentException("A profile is 1 to 30 lowercase letters, digits, '-' or '_'.", nameof(profile));
            if (exchanging)
                throw new InvalidOperationException("Wait for the sign-in to finish.");
            Profile = profile;
            Restore();
            Events.Raise(SessionChanged);
            RenewIfAged();
        }

        /// <summary>
        /// Signs in as a new guest player. Throws InvalidOperationException when a player is
        /// signed in, because the guest's progress would be lost.
        /// </summary>
        public async Awaitable SignInAnonymouslyAsync(CancellationToken cancellation = default) =>
            await SignInAsync(null, new { Anonymous = true }, cancellation);

        /// <summary>
        /// Emails the player a code that signs them in, registering them if the address is new.
        /// To keep a guest's progress, use <see cref="AddEmailAsync"/> instead.
        /// </summary>
        public Awaitable<EmailVerification> SignInWithEmailAsync(string email, CancellationToken cancellation = default) =>
            SignInAsync(email, new { Email = email }, cancellation);

        /// <summary>
        /// Signs in with an ID token from Google's or Apple's own SDK, and the raw value of the
        /// <see cref="Toaba.Nonce"/> given to it. A code is needed only when the provider's email isn't verified.
        /// To keep a guest's progress, use <see cref="LinkIdTokenAsync"/> instead.
        /// </summary>
        public Awaitable<EmailVerification> SignInWithIdTokenAsync(
            string provider, string idToken, string nonce = null, CancellationToken cancellation = default) =>
            SignInAsync(null, new { Provider = provider, IdToken = idToken, Nonce = nonce }, cancellation);

        /// <summary>
        /// Gives the signed-in guest an email address, emailing a code to confirm it. The player
        /// keeps their ID and progress.
        /// </summary>
        public Awaitable<EmailVerification> AddEmailAsync(string email, CancellationToken cancellation = default) =>
            LinkAsync(email, new { Provider = Provider.Email, Email = email }, cancellation);

        /// <summary>Adds a Google or Apple account to the signed-in player, who keeps their ID and progress.</summary>
        public Awaitable<EmailVerification> LinkIdTokenAsync(
            string provider, string idToken, string nonce = null, CancellationToken cancellation = default) =>
            LinkAsync(null, new { Provider = provider, IdToken = idToken, Nonce = nonce }, cancellation);

        /// <summary>The player's ways to sign in, oldest first.</summary>
        public async Awaitable<Identity[]> GetIdentitiesAsync(CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync("GET", "/v1/auth/players/me/identities", null, cancellation)).Data<Identity[]>();

        /// <summary>
        /// Removes a way to sign in. The last one can't be removed: that throws ToabaException
        /// with <see cref="ErrorCodes.LastIdentity"/>.
        /// </summary>
        public async Awaitable UnlinkAsync(Identity identity, CancellationToken cancellation = default) =>
            await SendAuthorizedAsync(
                "DELETE", $"/v1/auth/players/me/identities/{Uri.EscapeDataString(identity.Id)}", null, cancellation);

        /// <summary>
        /// The player's access token, for your own servers. It's refreshed first when it expires
        /// within 5 minutes.
        /// </summary>
        public async Awaitable<string> GetAccessTokenAsync() => (await FreshSessionAsync()).AccessToken;

        public async Awaitable<Player> GetPlayerAsync(CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync("GET", "/v1/auth/players/me", null, cancellation)).Data<Player>();

        /// <summary>
        /// Sets the username shared by the player's apps, or clears it with null. A name in use
        /// throws ToabaException with <see cref="ErrorCodes.UsernameTaken"/>.
        /// </summary>
        public async Awaitable<Player> SetUsernameAsync(string username, CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync(
                "PATCH", "/v1/auth/players/me", new UsernameChange { Username = username }, cancellation)).Data<Player>();

        /// <summary>Deletes the player's account in this app and signs them out.</summary>
        public async Awaitable DeleteAccountAsync(CancellationToken cancellation = default)
        {
            await SendAuthorizedAsync("DELETE", "/v1/auth/players/me", null, cancellation);
            End(SignOutReason.Requested);
        }

        /// <summary>
        /// Signs the player out. On this device it always succeeds, even when Toaba can't be
        /// reached. Everywhere and on other devices, it throws when Toaba can't be reached.
        /// </summary>
        public async Awaitable SignOutAsync(SignOutScope scope = SignOutScope.ThisDevice, CancellationToken cancellation = default)
        {
            await ready;
            if (session == null)
                return;
            if (scope != SignOutScope.ThisDevice)
            {
                await SendAuthorizedAsync(
                    "POST", "/v1/auth/players/me/sessions/revoke",
                    new { KeepCurrent = scope == SignOutScope.OtherDevices }, cancellation);
                if (scope == SignOutScope.Everywhere)
                    End(SignOutReason.Requested);
                return;
            }
            var accessToken = session.AccessToken;
            End(SignOutReason.Requested);
            try
            {
                await api.SendAsync(
                    "DELETE", "/v1/auth/sessions/current", accessToken: accessToken, cancellation: cancellation);
            }
            catch (ToabaException)
            {
            }
        }

        internal async Awaitable VerifyAsync(EmailVerification verification, string code, CancellationToken cancellation)
        {
            var flow = verification.Pending ?? throw new InvalidOperationException("No code is needed for this email.");
            await ready;
            await ExchangeAsync(
                $"/v1/auth/flows/{Uri.EscapeDataString(flow.Id)}/verify", new { Code = code }, flow.Linking, cancellation);
            if (pendingEmail == verification)
                ForgetPending();
        }

        void EnsureSignedOut()
        {
            if (session != null)
                throw new InvalidOperationException(
                    "A player is already signed in. Sign out first, or use a Link or Add method to keep a guest's progress.");
        }

        // Trades a credential for tokens: a 201 answer is the session, a 202 a code to enter first.
        // Callers wait for start-up, which uses this to finish a browser sign-in.
        // Signing in needs no player and raises SignedIn; linking keeps the signed-in player.
        async Awaitable<ApiResponse> ExchangeAsync(string path, object body, bool linking, CancellationToken cancellation)
        {
            if (exchanging)
                throw new InvalidOperationException("Wait for the sign-in to finish.");
            if (linking && session == null)
                throw new InvalidOperationException("No player is signed in.");
            if (!linking)
                EnsureSignedOut();
            exchanging = true;
            try
            {
                var response = await api.SendAsync("POST", path, body, cancellation: cancellation);
                if (response.Status == 201)
                {
                    Adopt(response.Data<Session>());
                    if (!linking)
                        Events.Raise(SignedIn);
                }
                return response;
            }
            finally
            {
                exchanging = false;
            }
        }

        async Awaitable<EmailVerification> SignInAsync(string email, object body, CancellationToken cancellation)
        {
            await ready;
            var response = await ExchangeAsync("/v1/auth/sessions", body, linking: false, cancellation);
            return Verification(email, CodeIn(response), linking: false);
        }

        // Adds a way to sign in: a 201 answer is the new session, a 202 a code to enter first.
        async Awaitable<EmailVerification> LinkAsync(string email, object body, CancellationToken cancellation)
        {
            var response = await SendAuthorizedAsync("POST", "/v1/auth/players/me/identities", body, cancellation);
            var flow = CodeIn(response);
            if (flow == null)
                Adopt(response.Data<Session>());
            return Verification(email, flow, linking: true);
        }

        static PendingCode CodeIn(ApiResponse response) => response.Status == 202 ? response.Data<PendingCode>() : null;

        // A flow means a code was emailed: keep it so the code screen survives a restart.
        EmailVerification Verification(string email, PendingCode flow, bool linking)
        {
            if (flow == null)
                return new EmailVerification(this, email, null);
            flow.Email = email;
            flow.Linking = linking;
            Save(PendingKey, flow);
            return pendingEmail = new EmailVerification(this, email, flow);
        }

        // Sends with the player's access token, refreshed first when needed and once more after a 401.
        internal async Awaitable<ApiResponse> SendAuthorizedAsync(
            string method, string path, object body, CancellationToken cancellation, RequestOptions extra = null)
        {
            var used = await FreshSessionAsync();
            try
            {
                return await api.SendAsync(method, path, body, used.AccessToken, cancellation, extra: extra);
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.InvalidAccessToken)
            {
                // Another call may have refreshed meanwhile; refreshing from the old token would end the session.
                var next = session != null && session != used ? session : await Refresh(used);
                return await api.SendAsync(method, path, body, next.AccessToken, cancellation, extra: extra);
            }
        }

        internal async Awaitable<string> SignedInPlayerAsync()
        {
            await ready;
            return session?.PlayerId ?? throw new InvalidOperationException("No player is signed in.");
        }

        async Task<Exception> StartUpAsync()
        {
            var restored = session;
            var failure = await BrowserReturnAsync();
            if (restored != null && session == restored)
            {
                async Task Waited() => await api.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None);

                await Task.WhenAny(RenewInBackground(restored), Waited());
            }
            return failure;
        }

        internal async Awaitable<Session> FreshSessionAsync()
        {
            await ready;
            var current = session ?? throw new InvalidOperationException("No player is signed in.");
            return Fresh(current) ? current : await Refresh(current);
        }

        static bool Fresh(Session session) => session.ExpiresAt - Now > RefreshMarginSeconds;

        static bool Aged(Session session) => Now - (session.ExpiresAt - session.AccessTokenTtlSeconds) >= RenewalAgeSeconds;

        void RenewIfAged()
        {
            if (session is { } current && Aged(current))
                RenewInBackground(current);
        }

        Task<Session> RenewInBackground(Session current)
        {
            var renewal = Refresh(current);
            SharedTask.RunInBackground(() => renewal);
            return renewal;
        }

        // Shared by concurrent callers, because Toaba ends a session whose refresh token is used
        // twice. Not cancellable: a refresh cut short could leave only the rotated-out token.
        Task<Session> Refresh(Session current) => current.Refreshing ??= RefreshAsync(current);

        // The saved session is the one to refresh, or the one in memory when none is saved: another
        // copy of the game on this device may have refreshed it, or signed another player in.
        async Task<Session> RefreshAsync(Session current)
        {
            var profile = Profile;
            var saved = Load<Session>(profile) ?? current;
            if (saved.PlayerId != current.PlayerId)
            {
                if (session == current)
                    SignOutInMemory(SignOutReason.SessionEnded);
                throw new ToabaException(ErrorCodes.SessionExpired, "Another copy of the game signed a different player in on this device.");
            }
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        var refreshed = Stamped(await api.SendAsync<Session>(
                            "POST", "/v1/auth/sessions/refresh", new { saved.RefreshToken }));
                        var kept = Load<Session>(profile);
                        if (kept?.RefreshToken == saved.RefreshToken || (kept == null && session == current))
                            Save(profile, refreshed);
                        if (session == current)
                            Use(refreshed);
                        return refreshed;
                    }
                    catch (ToabaException error) when (error.Code == ErrorCodes.SessionBusy && attempt == 1)
                    {
                        await api.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
                    }
                    catch (ToabaException error) when (error.Code is ErrorCodes.InvalidRefreshToken
                                                       or ErrorCodes.RefreshTokenReused or ErrorCodes.SessionExpired)
                    {
                        if (session == current)
                            End(SignOutReason.SessionEnded);
                        throw;
                    }
                }
            }
            finally
            {
                current.Refreshing = null;
            }
        }

        void Adopt(Session next)
        {
            Save(Profile, Stamped(next));
            Use(next);
        }

        static Session Stamped(Session next)
        {
            next.ExpiresAt = Now + next.AccessTokenTtlSeconds;
            return next;
        }

        void Use(Session next)
        {
            next.Channel = ChannelOf(next.AccessToken);
            session = next;
            Events.Raise(SessionChanged);
        }

        void End(SignOutReason reason)
        {
            Forget(Profile);
            ForgetPending();
            SignOutInMemory(reason);
        }

        void SignOutInMemory(SignOutReason reason)
        {
            session = null;
            Events.Raise(SessionChanged);
            Events.Raise(SignedOut, reason);
        }

        internal static string ChannelOf(string accessToken)
        {
            var parts = accessToken?.Split('.');
            if (parts?.Length != 3)
                return MainChannel;
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            try
            {
                var claims = Json.TryParseObject(Encoding.UTF8.GetString(
                    Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='))));
                var channel = ApiClient.Text((claims?["attributes"] as JObject)?["channel"]);
                return string.IsNullOrEmpty(channel) ? MainChannel : channel;
            }
            catch (FormatException)
            {
                return MainChannel;
            }
        }

        void ForgetPending()
        {
            pendingEmail = null;
            Forget(PendingKey);
        }

        void Restore()
        {
            session = Load<Session>(Profile);
            if (session != null)
                session.Channel = ChannelOf(session.AccessToken);
            var flow = Load<PendingCode>(PendingKey);
            pendingEmail = flow == null ? null : new EmailVerification(this, flow.Email, flow);
        }

        internal T Load<T>(string key) where T : class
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

        internal void Save(string key, object value) => UseStore("save", () => store.Write(key, Json.Serialize(value)));

        void Forget(string key) => UseStore("delete", () => store.Delete(key));

        // A failing store mustn't fail the call: the session still works until the game quits.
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
