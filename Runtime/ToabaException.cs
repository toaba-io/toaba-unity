using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Toaba
{
    /// <summary>
    /// Thrown when a call fails or comes before what it needs: a signed-in player, loaded data or a
    /// synced clock. A cancelled call throws OperationCanceledException. A call the code makes wrongly,
    /// such as with a bad argument or while another sign-in runs, throws ArgumentException or
    /// InvalidOperationException.
    /// </summary>
    public sealed class ToabaException : Exception
    {
        /// <summary>Toaba's error code, such as <c>invalid_code</c>, or one of <see cref="ErrorCodes"/>.</summary>
        public string Code { get; }

        /// <summary>The HTTP status, or 0 when no response arrived.</summary>
        public int Status { get; }

        /// <summary>For <c>validation_failed</c>: the messages for each field.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; }

        /// <summary>How long Toaba asks to wait before trying again, when it says; null otherwise.</summary>
        public TimeSpan? RetryAfter { get; }

        /// <summary>The ID Toaba gave the request, for support; null when no answer arrived.</summary>
        public string RequestId { get; }

        /// <summary>The error's JSON body, or null.</summary>
        internal JObject Body { get; }

        internal ToabaException(
            string code,
            string message,
            int status = 0,
            IReadOnlyDictionary<string, IReadOnlyList<string>> fieldErrors = null,
            TimeSpan? retryAfter = null,
            string requestId = null,
            JObject body = null)
            : base(message)
        {
            Code = code;
            Status = status;
            FieldErrors = fieldErrors ?? new Dictionary<string, IReadOnlyList<string>>();
            RetryAfter = retryAfter;
            RequestId = requestId;
            Body = body;
        }
    }

    public static class ErrorCodes
    {
        /// <summary>
        /// No response arrived: no connection, a timeout, or an aborted request. A function call
        /// throws it after asking for about two minutes without an answer, or when the signed-in
        /// player changed; the call stays kept for that player, and its function runs once at most.
        /// </summary>
        public const string NetworkError = "network_error";

        /// <summary>A response the SDK couldn't read, or one without an error code.</summary>
        public const string UnexpectedResponse = "unexpected_response";

        public const string RateLimited = "rate_limited";
        public const string ValidationFailed = "validation_failed";

        /// <summary>The email code is wrong, expired or used. The player can try again.</summary>
        public const string InvalidCode = "invalid_code";

        /// <summary>A code was sent recently. <see cref="ToabaException.RetryAfter"/> says when to resend.</summary>
        public const string EmailCooldown = "email_cooldown";

        /// <summary>The email belongs to another player. Toaba never merges players.</summary>
        public const string EmailExists = "email_exists";

        public const string UsernameTaken = "username_taken";

        /// <summary>The Google or Apple account already belongs to another player.</summary>
        public const string IdentityAlreadyExists = "identity_already_exists";

        /// <summary>The player's only way to sign in can't be removed.</summary>
        public const string LastIdentity = "last_identity";

        /// <summary>The ID token was refused. Get a fresh one, with a new nonce, and try again.</summary>
        public const string InvalidIdToken = "invalid_id_token";

        /// <summary>
        /// The app's plan takes no new players until its cycle ends or the plan changes. Players who already
        /// joined sign in as before.
        /// </summary>
        public const string PlayerLimitReached = "player_limit_reached";

        /// <summary>
        /// The app's key was refused, or a private bucket was read without a valid token of it:
        /// see <see cref="ContentService.SetBucketToken"/>.
        /// </summary>
        public const string Unauthenticated = "unauthenticated";

        /// <summary>
        /// The content's environment, bucket, tag or file doesn't exist, the player's channel serves
        /// no game data yet, or a function found no record of the player's with the key it looked for.
        /// Nothing that function call did is kept.
        /// </summary>
        public const string NotFound = "not_found";

        /// <summary>The device doesn't have room for the download.</summary>
        public const string DiskFull = "disk_full";

        /// <summary>A downloaded file doesn't match the manifest, even after downloading it again.</summary>
        public const string HashMismatch = "hash_mismatch";

        /// <summary>A file on the device couldn't be read or written.</summary>
        public const string StorageError = "storage_error";

        /// <summary>
        /// The device has no game data yet, and the deploy needs a newer build of the game than
        /// this one. Ask the player to update the game.
        /// </summary>
        public const string UpdateRequired = "update_required";

        /// <summary>The game data was read before <see cref="GameData.LoadAsync"/> completed.</summary>
        public const string GameDataNotLoaded = "game_data_not_loaded";

        /// <summary>
        /// The function needs the game data it read, and the game loaded other game data. Call
        /// <see cref="GameData.UpdateAsync"/>, show the player what changed, and call again.
        /// </summary>
        public const string GameDataChanged = "game_data_changed";

        /// <summary>
        /// The function needs an instance to be live, and its campaign ended. Call
        /// <see cref="GameData.UpdateAsync"/> and show the player what's live now.
        /// </summary>
        public const string NotLive = "not_live";

        /// <summary>
        /// An offer's price is newer than this version of the SDK reads, or than the one of Toaba.Functions
        /// the function was deployed with. Update the package.
        /// </summary>
        public const string PriceUnsupported = "price_unsupported";

        /// <summary>The offer's limit doesn't allow as many as the player wanted to buy.</summary>
        public const string SoldOut = "sold_out";

        /// <summary>
        /// The offer's price or contents aren't the ones the game shows. Call <see cref="GameData.UpdateAsync"/>
        /// and show the offer again.
        /// </summary>
        public const string OfferChanged = "offer_changed";

        /// <summary>The offer isn't sold to the player now. Call <see cref="GameData.UpdateAsync"/> and show what is.</summary>
        public const string OfferNotLive = "offer_not_live";

        /// <summary>The player's state was read before <see cref="State.LoadAsync"/> completed.</summary>
        public const string StateNotLoaded = "state_not_loaded";

        /// <summary>The call needs a signed-in player, and no player is signed in.</summary>
        public const string NotSignedIn = "not_signed_in";

        /// <summary>
        /// The clock was read while <see cref="Clock.IsSynced"/> is false: before its first sync,
        /// or after a resume found the device clock moved.
        /// </summary>
        public const string ClockNotSynced = "clock_not_synced";

        /// <summary>
        /// The player has too few of a collectible, for what a function removed or an offer costs. Nothing the
        /// call did is kept.
        /// </summary>
        public const string InsufficientQuantity = "insufficient_quantity";

        /// <summary>
        /// The function would put a record, or the player's records, over a limit. Nothing the call did
        /// is kept, and it fails until the player has fewer or smaller records.
        /// </summary>
        public const string RecordLimitExceeded = "record_limit_exceeded";

        /// <summary>The function threw an exception. Its log has it.</summary>
        public const string FunctionFailed = "function_failed";

        /// <summary>No function serves the name called.</summary>
        public const string FunctionNotFound = "function_not_found";

        /// <summary>The function ran longer than it may and was stopped.</summary>
        public const string FunctionTimedOut = "function_timed_out";

        /// <summary>The function stopped while running the call.</summary>
        public const string FunctionInterrupted = "function_interrupted";

        /// <summary>
        /// The app's plan has no function calls left until its cycle ends or the plan changes. The function
        /// didn't run.
        /// </summary>
        public const string InvocationLimitReached = "invocation_limit_reached";

        /// <summary>The function couldn't load the game data it read.</summary>
        public const string GameDataUnavailable = "game_data_unavailable";

        internal const string OrderPending = "order_pending";

        // Asked again by Toaba.Functions with the same key.
        internal const string IdempotencyKeyInUse = "idempotency_key_in_use";
        internal const string FunctionConflict = "function_conflict";

        // Explained by the editor's code generators, functions deploy and content publish.
        internal const string Forbidden = "forbidden";
        internal const string NamesClash = "names_clash";
        internal const string BundleTooLarge = "bundle_too_large";
        internal const string TooManyUploads = "too_many_uploads";
        internal const string UploadTimedOut = "upload_timed_out";
        internal const string StorageUnavailable = "storage_unavailable";
        internal const string StorageNotReady = "storage_not_ready";
        internal const string LimitsUnknown = "limits_unknown";

        // The device login's answers, which the editor acts on.
        internal const string AuthorizationPending = "authorization_pending";
        internal const string SlowDown = "slow_down";
        internal const string AccessDenied = "access_denied";
        internal const string ExpiredToken = "expired_token";
        internal const string InvalidGrant = "invalid_grant";

        // Answers the SDK acts on. The ones that end the session reach the game as NotSignedIn.
        internal const string InvalidAccessToken = "invalid_access_token";
        internal const string SessionBusy = "session_busy";
        internal const string InvalidRefreshToken = "invalid_refresh_token";
        internal const string RefreshTokenReused = "refresh_token_reused";
        internal const string SessionExpired = "session_expired";
        internal const string EmailConfirmationRequired = "email_confirmation_required";
    }
}
