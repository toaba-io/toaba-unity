using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Toaba
{
    /// <summary>
    /// Thrown when a call fails, or comes before a sign-in, a load or a clock sync it needs. <see cref="Code"/> says
    /// why. Wrong use throws <see cref="ArgumentException"/> or <see cref="InvalidOperationException"/>, and a
    /// cancelled call <see cref="OperationCanceledException"/>.
    /// </summary>
    public sealed class ToabaException : Exception
    {
        /// <summary>Toaba's error code, such as <c>invalid_code</c>, or one of <see cref="ErrorCodes"/>.</summary>
        public string Code { get; }

        /// <summary>The HTTP status; 0 when the error isn't from a response.</summary>
        public int Status { get; }

        /// <summary>For <c>validation_failed</c>: the messages for each field.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; }

        /// <summary>How long to wait before trying again, when Toaba says so.</summary>
        public TimeSpan? RetryAfter { get; }

        /// <summary>The request's ID, to give to Toaba support; null when the error isn't from a response.</summary>
        public string RequestId { get; }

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
        /// No answer arrived: no connection, a timeout, or another player signed in meanwhile. A function call or purchase
        /// may still have gone through.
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

        /// <summary>The app's plan allows no more new players. Players who already joined can sign in.</summary>
        public const string PlayerLimitReached = "player_limit_reached";

        /// <summary>
        /// The app's key or the bucket's token was refused. See <see cref="ContentService.SetBucketToken"/>.
        /// </summary>
        public const string Unauthenticated = "unauthenticated";

        /// <summary>What the call asked for doesn't exist: content, game data or a player's record.</summary>
        public const string NotFound = "not_found";

        /// <summary>The device doesn't have room for the download.</summary>
        public const string DiskFull = "disk_full";

        /// <summary>A downloaded file doesn't match the manifest, even after downloading it again.</summary>
        public const string HashMismatch = "hash_mismatch";

        /// <summary>A file on the device couldn't be read or written.</summary>
        public const string StorageError = "storage_error";

        /// <summary>
        /// The game data needs a newer version of the game, and the device has none to use. Ask the player to update.
        /// </summary>
        public const string UpdateRequired = "update_required";

        /// <summary>The game data was read before <see cref="GameData.LoadAsync"/> completed.</summary>
        public const string GameDataNotLoaded = "game_data_not_loaded";

        /// <summary>
        /// The function read other game data than the game has. Call <see cref="GameData.UpdateAsync"/>, show the player what
        /// changed, and call again.
        /// </summary>
        public const string GameDataChanged = "game_data_changed";

        /// <summary>
        /// The campaign of an instance the function needs is over. Call <see cref="GameData.UpdateAsync"/> and show what is live.
        /// </summary>
        public const string NotLive = "not_live";

        /// <summary>
        /// This version of the SDK, or the function's of Toaba.Functions, can't read the offer's price. Update the
        /// package.
        /// </summary>
        public const string PriceUnsupported = "price_unsupported";

        /// <summary>The purchase would go over the offer's limit for the player.</summary>
        public const string SoldOut = "sold_out";

        /// <summary>
        /// The price or contents changed. Call <see cref="GameData.UpdateAsync"/> and show the offer again.
        /// </summary>
        public const string OfferChanged = "offer_changed";

        /// <summary>
        /// The player can't buy the offer now. Call <see cref="GameData.UpdateAsync"/> and show what they can.
        /// </summary>
        public const string OfferNotLive = "offer_not_live";

        /// <summary>
        /// The player hasn't paid yet. They still can, on the same page, until they buy the offer again or a day passes.
        /// </summary>
        public const string PaymentPending = "payment_pending";

        /// <summary>The order wasn't paid in time, or the player bought the offer again. They can buy it again.</summary>
        public const string PaymentExpired = "payment_expired";

        /// <summary>Offers for real money aren't sold on the player's channel. Turn on test payments in the dashboard to try one.</summary>
        public const string PaymentUnavailable = "payment_unavailable";

        /// <summary>The player's state was read before <see cref="State.LoadAsync"/> completed.</summary>
        public const string StateNotLoaded = "state_not_loaded";

        /// <summary>The player's mail was read before <see cref="Mailbox.LoadAsync"/> completed.</summary>
        public const string MailboxNotLoaded = "mailbox_not_loaded";

        /// <summary>The call needs a signed-in player, and no player is signed in.</summary>
        public const string NotSignedIn = "not_signed_in";

        /// <summary>The clock was read while <see cref="Clock.IsSynced"/> is false.</summary>
        public const string ClockNotSynced = "clock_not_synced";

        /// <summary>The player has too few of a collectible. Nothing changed.</summary>
        public const string InsufficientQuantity = "insufficient_quantity";

        /// <summary>The player has too many records, or one is too large. Nothing the function did is kept.</summary>
        public const string RecordLimitExceeded = "record_limit_exceeded";

        /// <summary>The function threw an exception. See its log.</summary>
        public const string FunctionFailed = "function_failed";

        /// <summary>No function serves the name called.</summary>
        public const string FunctionNotFound = "function_not_found";

        /// <summary>The function ran longer than it may and was stopped.</summary>
        public const string FunctionTimedOut = "function_timed_out";

        /// <summary>The function stopped while running the call.</summary>
        public const string FunctionInterrupted = "function_interrupted";

        /// <summary>The app's plan has no function calls left. The function didn't run.</summary>
        public const string InvocationLimitReached = "invocation_limit_reached";

        /// <summary>The function couldn't load the game data it read.</summary>
        public const string GameDataUnavailable = "game_data_unavailable";

        internal const string OrderPending = "order_pending";

        // Retried with the same key.
        internal const string IdempotencyKeyInUse = "idempotency_key_in_use";
        internal const string FunctionConflict = "function_conflict";

        // Handled by the editor.
        internal const string Forbidden = "forbidden";
        internal const string NamesClash = "names_clash";
        internal const string BundleTooLarge = "bundle_too_large";
        internal const string TooManyUploads = "too_many_uploads";
        internal const string UploadTimedOut = "upload_timed_out";
        internal const string StorageUnavailable = "storage_unavailable";
        internal const string StorageNotReady = "storage_not_ready";
        internal const string LimitsUnknown = "limits_unknown";

        // Answers of the editor's device login.
        internal const string AuthorizationPending = "authorization_pending";
        internal const string SlowDown = "slow_down";
        internal const string AccessDenied = "access_denied";
        internal const string ExpiredToken = "expired_token";
        internal const string InvalidGrant = "invalid_grant";

        // Handled by the SDK. Those that end the session reach the game as NotSignedIn.
        internal const string InvalidAccessToken = "invalid_access_token";
        internal const string SessionBusy = "session_busy";
        internal const string InvalidRefreshToken = "invalid_refresh_token";
        internal const string RefreshTokenReused = "refresh_token_reused";
        internal const string SessionExpired = "session_expired";
        internal const string EmailConfirmationRequired = "email_confirmation_required";
    }
}
