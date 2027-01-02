using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>Why <see cref="PlayersService.SignedOut"/> was raised.</summary>
    public enum SignOutReason
    {
        /// <summary>The game signed the player out.</summary>
        Requested,

        /// <summary>
        /// Toaba ended the session, such as when it expired or was revoked, or another copy of the game on this device
        /// signed in a different player.
        /// </summary>
        SessionEnded,
    }

    /// <summary>Where <see cref="PlayersService.SignOutAsync"/> signs the player out.</summary>
    public enum SignOutScope
    {
        /// <summary>On this device. Always succeeds.</summary>
        ThisDevice,

        /// <summary>On every device, this one included.</summary>
        Everywhere,

        /// <summary>On every other device; this one stays signed in.</summary>
        OtherDevices,
    }

    /// <summary>The player of one Toaba app. Most games use <see cref="Players"/>.</summary>
    public sealed partial class PlayersService
    {
        internal const string MainChannel = "main";
        internal const string RefreshPath = "/v1/auth/sessions/refresh";
        const int RefreshMarginSeconds = 300;
        const int RefreshAgeSeconds = 300;
        static readonly Regex ProfileName = new Regex("^[a-z0-9_-]{1,30}$");

        readonly ApiClient api;
        readonly SavedValues savedValues;
        readonly IBrowser browser;
        readonly Task<Exception> startUp;
        Session session;
        EmailVerification pendingEmail;
        bool exchanging;

        /// <summary>Raised when a player signs in, but not when a saved session is restored at startup.</summary>
        public event Action SignedIn;

        /// <summary>Raised when the game signs the player out, or the SDK learns that Toaba ended the session.</summary>
        public event Action<SignOutReason> SignedOut;

        /// <summary>Raised when the session is replaced or ended, which can change <see cref="Channel"/>.</summary>
        internal event Action SessionChanged;

        /// <summary>Whether a player is signed in. A session saved on an earlier launch counts from startup.</summary>
        public bool IsSignedIn => session != null;

        /// <summary>The signed-in player's ID; null when signed out.</summary>
        public string PlayerId => session?.PlayerId;

        /// <summary>The profile in use. See <see cref="SwitchProfile"/>.</summary>
        public string Profile { get; private set; }

        /// <summary>
        /// The emailed code the player hasn't entered yet, also after a restart; null for none. Show the code screen
        /// when it is set.
        /// </summary>
        public EmailVerification PendingEmail =>
            pendingEmail != null && !(pendingEmail.ExpireTime <= DateTimeOffset.UtcNow) ? pendingEmail : null;

        internal string Channel => session?.Channel ?? MainChannel;

        internal Task StartedUp => startUp;

        string PendingKey => Profile + ".email";

        internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        internal PlayersService(ApiClient api, SavedValues savedValues, IBrowser browser = null, AppLifecycle lifecycle = null)
        {
            this.api = api;
            this.savedValues = savedValues;
            this.browser = browser ?? Browser.ForPlatform();
            UseProfile("default");
            startUp = StartUpAsync();
            if (lifecycle != null)
                lifecycle.Resumed += RefreshIfAged;
        }

        async Task<Exception> StartUpAsync()
        {
            var restored = session;
            var failure = await BrowserReturnAsync();
            if (restored != null && session == restored)
                await api.WaitAtMostAsync(RefreshInBackground(restored), TimeSpan.FromSeconds(3));
            return failure;
        }

        /// <summary>
        /// Await it at startup, before reading <see cref="IsSignedIn"/>. It waits up to 3 seconds to refresh a saved session;
        /// <see cref="SignedOut"/> is raised if Toaba ended it. On WebGL it also finishes a browser sign-in, and throws
        /// when that failed.
        /// </summary>
        public async Awaitable ReadyAsync()
        {
            var failure = await startUp;
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>
        /// Switches to another saved player on this device, such as a second one for testing. The current player stays
        /// saved. At startup, await <see cref="ReadyAsync"/> first.
        /// </summary>
        /// <exception cref="ArgumentException">A profile is 1 to 30 lowercase letters, digits, '-' or '_'.</exception>
        /// <exception cref="InvalidOperationException">A sign-in is running.</exception>
        public void SwitchProfile(string profile)
        {
            if (!ProfileName.IsMatch(profile ?? ""))
                throw new ArgumentException("A profile is 1 to 30 lowercase letters, digits, '-' or '_'.", nameof(profile));
            if (exchanging)
                throw SignInRunning();
            UseProfile(profile);
            Events.Raise(SessionChanged);
            RefreshIfAged();
        }

        void UseProfile(string profile)
        {
            Profile = profile;
            session = savedValues.Load<Session>(Profile);
            var flow = savedValues.Load<PendingCode>(PendingKey);
            pendingEmail = flow == null ? null : new EmailVerification(this, flow.Email, flow);
        }

        /// <summary>Signs in as a new guest player.</summary>
        /// <exception cref="InvalidOperationException">A player is already signed in.</exception>
        public async Awaitable SignInAnonymouslyAsync(CancellationToken cancellation = default) =>
            await SignInAsync(null, new { Anonymous = true }, cancellation);

        /// <summary>
        /// Emails a code that signs the player in, and registers a new address. To keep a guest's progress, use
        /// <see cref="AddEmailAsync"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">A player is already signed in.</exception>
        public Awaitable<EmailVerification> SignInWithEmailAsync(string email, CancellationToken cancellation = default) =>
            SignInAsync(email, new { Email = email }, cancellation);

        /// <summary>
        /// Signs in with an ID token from Google's or Apple's SDK, and the <see cref="Toaba.Nonce.Raw"/> of its nonce.
        /// An unverified email also needs a code. To keep a guest's progress, use <see cref="LinkIdTokenAsync"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">A player is already signed in.</exception>
        public Awaitable<EmailVerification> SignInWithIdTokenAsync(
            string provider, string idToken, string nonce = null, CancellationToken cancellation = default) =>
            SignInAsync(null, new { Provider = provider, IdToken = idToken, Nonce = nonce }, cancellation);

        /// <summary>
        /// Adds an email to the signed-in player, who keeps their ID and progress. Toaba emails a code to confirm it.
        /// </summary>
        /// <exception cref="ToabaException"><c>not_signed_in</c>: no player is signed in.</exception>
        public Awaitable<EmailVerification> AddEmailAsync(string email, CancellationToken cancellation = default) =>
            LinkAsync(email, new { Provider = Provider.Email, Email = email }, cancellation);

        /// <summary>Adds a Google or Apple account to the signed-in player, who keeps their ID and progress.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.</exception>
        public Awaitable<EmailVerification> LinkIdTokenAsync(
            string provider, string idToken, string nonce = null, CancellationToken cancellation = default) =>
            LinkAsync(null, new { Provider = provider, IdToken = idToken, Nonce = nonce }, cancellation);

        /// <summary>The player's ways to sign in, oldest first.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.</exception>
        public async Awaitable<Identity[]> GetIdentitiesAsync(CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync("GET", "/v1/auth/players/me/identities", null, cancellation)).Data<Identity[]>();

        /// <summary>Removes a way to sign in.</summary>
        /// <exception cref="ToabaException">
        /// <c>last_identity</c>: it is the player's only one.
        /// <c>not_signed_in</c>: no player is signed in.
        /// </exception>
        public async Awaitable UnlinkAsync(Identity identity, CancellationToken cancellation = default) =>
            await SendAuthorizedAsync(
                "DELETE", $"/v1/auth/players/me/identities/{Uri.EscapeDataString(identity.Id)}", null, cancellation);

        /// <summary>
        /// The player's access token, for your own servers. Refreshed first when it expires within 5 minutes.
        /// </summary>
        /// <exception cref="ToabaException"><c>not_signed_in</c>: no player is signed in.</exception>
        public async Awaitable<string> GetAccessTokenAsync() => (await FreshSessionAsync()).AccessToken;

        /// <summary>The signed-in player's account, read from Toaba.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.</exception>
        public async Awaitable<Player> GetPlayerAsync(CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync("GET", "/v1/auth/players/me", null, cancellation)).Data<Player>();

        /// <summary>Sets the username shared by the player's apps; null clears it.</summary>
        /// <exception cref="ToabaException">
        /// <c>username_taken</c>: another player has it.
        /// <c>not_signed_in</c>: no player is signed in.
        /// </exception>
        public async Awaitable<Player> SetUsernameAsync(string username, CancellationToken cancellation = default) =>
            (await SendAuthorizedAsync(
                "PATCH", "/v1/auth/players/me", new UsernameChange { Username = username }, cancellation)).Data<Player>();

        /// <summary>Deletes the player's account in this app and signs them out.</summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.</exception>
        public async Awaitable DeleteAccountAsync(CancellationToken cancellation = default)
        {
            await SendAuthorizedAsync("DELETE", "/v1/auth/players/me", null, cancellation);
            ForgetAndClear(SignOutReason.Requested);
        }

        /// <summary>Signs the player out. On this device it succeeds even offline.</summary>
        /// <exception cref="ToabaException"><c>network_error</c> for the other scopes, when Toaba can't be reached.</exception>
        public async Awaitable SignOutAsync(SignOutScope scope = SignOutScope.ThisDevice, CancellationToken cancellation = default)
        {
            await startUp;
            if (session == null)
                return;
            if (scope != SignOutScope.ThisDevice)
            {
                await SendAuthorizedAsync(
                    "POST", "/v1/auth/players/me/sessions/revoke",
                    new { KeepCurrent = scope == SignOutScope.OtherDevices }, cancellation);
                if (scope == SignOutScope.Everywhere)
                    ForgetAndClear(SignOutReason.Requested);
                return;
            }
            var accessToken = session.AccessToken;
            ForgetAndClear(SignOutReason.Requested);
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
            await startUp;
            await ExchangeAsync(
                $"/v1/auth/flows/{Uri.EscapeDataString(flow.Id)}/verify", new { Code = code }, flow.Linking, cancellation);
            if (pendingEmail == verification)
                ForgetPending();
        }

        // Refreshes the token before it expires, and once more after a 401.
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
                // Another call may have refreshed already, and using the old token again would end the session.
                var next = session?.PlayerId != used.PlayerId ? throw NoPlayer() : session != used ? session : await RefreshAsync(used);
                return await api.SendAsync(method, path, body, next.AccessToken, cancellation, extra: extra);
            }
        }

        /// <summary>Reads every page of a list. Leaves out parameters with an empty value.</summary>
        internal async Task<List<T>> ListAsync<T>(string path, params (string Name, string Value)[] query)
        {
            var rows = new List<T>();
            var token = "";
            do
            {
                var sent = query.Append(("page_token", token)).Where(parameter => parameter.Item2 != "");
                var page = (await SendAuthorizedAsync(
                    "GET", $"{path}?{ApiClient.QueryString(sent)}", null, CancellationToken.None)).Body<Page<T>>();
                rows.AddRange(page.Data);
                token = page.NextPageToken ?? "";
            } while (token != "");
            return rows;
        }

        internal async Awaitable<string> SignedInPlayerAsync()
        {
            await startUp;
            return session?.PlayerId ?? throw NoPlayer();
        }

        internal async Awaitable<Session> FreshSessionAsync()
        {
            await startUp;
            var current = session ?? throw NoPlayer();
            return ExpiresSoon(current) ? await RefreshAsync(current) : current;
        }

        internal async Task<string> ChannelAsync()
        {
            await startUp;
            if (session is { } current && ExpiresSoon(current))
                try
                {
                    await RefreshAsync(current);
                }
                catch (ToabaException)
                {
                }
            return Channel;
        }

        async Awaitable<EmailVerification> SignInAsync(string email, object body, CancellationToken cancellation)
        {
            await startUp;
            var response = await ExchangeAsync("/v1/auth/sessions", body, linking: false, cancellation);
            return Verification(email, CodeIn(response), linking: false);
        }

        async Awaitable<EmailVerification> LinkAsync(string email, object body, CancellationToken cancellation)
        {
            var response = await SendAuthorizedAsync("POST", "/v1/auth/players/me/identities", body, cancellation);
            var flow = CodeIn(response);
            if (flow == null)
                SaveAndUse(response.Data<Session>());
            return Verification(email, flow, linking: true);
        }

        void EnsureSignedOut()
        {
            if (session != null)
                throw new InvalidOperationException(
                    "A player is already signed in. Sign out first, or use a Link or Add method to keep a guest's progress.");
        }

        // A 201 answer is the session, a 202 a code to enter first.
        // Callers await start-up themselves: start-up calls this to finish a browser sign-in.
        async Awaitable<ApiResponse> ExchangeAsync(string path, object body, bool linking, CancellationToken cancellation)
        {
            if (exchanging)
                throw SignInRunning();
            if (linking && session == null)
                throw NoPlayer();
            if (!linking)
                EnsureSignedOut();
            exchanging = true;
            try
            {
                var response = await api.SendAsync("POST", path, body, cancellation: cancellation);
                if (response.Status == 201)
                {
                    SaveAndUse(response.Data<Session>());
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

        static ToabaException NoPlayer() => new ToabaException(ErrorCodes.NotSignedIn, "No player is signed in.");

        static InvalidOperationException SignInRunning() => new InvalidOperationException("Wait for the sign-in to finish.");

        static PendingCode CodeIn(ApiResponse response) => response.Status == 202 ? response.Data<PendingCode>() : null;

        // Saved, so the code screen survives a restart.
        EmailVerification Verification(string email, PendingCode flow, bool linking)
        {
            if (flow == null)
                return new EmailVerification(this, email, null);
            flow.Email = email;
            flow.Linking = linking;
            savedValues.Save(PendingKey, flow);
            return pendingEmail = new EmailVerification(this, email, flow);
        }

        void ForgetPending()
        {
            pendingEmail = null;
            savedValues.Forget(PendingKey);
        }

        static bool ExpiresSoon(Session session) => session.ExpiresAt - Now <= RefreshMarginSeconds;

        static bool Aged(Session session) => Now - (session.ExpiresAt - session.AccessTokenTtlSeconds) >= RefreshAgeSeconds;

        void RefreshIfAged()
        {
            if (session is { } current && Aged(current))
                RefreshInBackground(current);
        }

        /// <summary>Asks Toaba in the background whether the session still holds, and signs the player out if not.</summary>
        internal void CheckSession()
        {
            if (session is { } current)
                RefreshInBackground(current);
        }

        Task<Session> RefreshInBackground(Session current)
        {
            var refresh = RefreshAsync(current);
            SharedTask.RunInBackground(() => refresh);
            return refresh;
        }

        // Toaba ends a session whose refresh token is used twice, so callers share one refresh that can't be cancelled.
        Task<Session> RefreshAsync(Session current) => current.Refreshing ??= RefreshOnceAsync(current);

        // Another copy of the game on this device may have refreshed the saved session or signed in another player.
        async Task<Session> RefreshOnceAsync(Session current)
        {
            var profile = Profile;
            try
            {
                var saved = savedValues.Load<Session>(profile) ?? current;
                if (saved.PlayerId != current.PlayerId)
                {
                    if (session == current)
                        Clear(SignOutReason.SessionEnded);
                    throw new ToabaException(ErrorCodes.NotSignedIn, "Another copy of the game signed a different player in on this device.");
                }
                Session refreshed;
                try
                {
                    refreshed = await SendRefreshAsync(saved.RefreshToken);
                }
                catch (ToabaException error) when (error.Code is ErrorCodes.InvalidRefreshToken
                                                   or ErrorCodes.RefreshTokenReused or ErrorCodes.SessionExpired)
                {
                    if (session == current)
                        ForgetAndClear(SignOutReason.SessionEnded);
                    throw new ToabaException(ErrorCodes.NotSignedIn, "Toaba ended the session.", error.Status, requestId: error.RequestId);
                }
                var kept = savedValues.Load<Session>(profile);
                if (kept?.RefreshToken == saved.RefreshToken || kept == null && session == current)
                    savedValues.Save(profile, refreshed);
                if (session == current)
                    Use(refreshed);
                return refreshed;
            }
            finally
            {
                current.Refreshing = null;
            }
        }

        async Task<Session> SendRefreshAsync(string refreshToken)
        {
            var body = new { RefreshToken = refreshToken };
            try
            {
                return Stamped(await api.SendAsync<Session>("POST", RefreshPath, body));
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.SessionBusy)
            {
                await api.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
                return Stamped(await api.SendAsync<Session>("POST", RefreshPath, body));
            }
        }

        static Session Stamped(Session next)
        {
            next.ExpiresAt = Now + next.AccessTokenTtlSeconds;
            return next;
        }

        void SaveAndUse(Session next)
        {
            var stamped = Stamped(next);
            savedValues.Save(Profile, stamped);
            Use(stamped);
        }

        void Use(Session next)
        {
            session = next;
            Events.Raise(SessionChanged);
        }

        void ForgetAndClear(SignOutReason reason)
        {
            savedValues.Forget(Profile);
            ForgetPending();
            Clear(reason);
        }

        void Clear(SignOutReason reason)
        {
            session = null;
            Events.Raise(SessionChanged);
            Events.Raise(SignedOut, reason);
        }
    }
}
