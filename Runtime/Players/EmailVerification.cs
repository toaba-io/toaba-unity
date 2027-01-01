using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>
    /// The result of a sign-in or an added account. When <see cref="NeedsCode"/>, ask the player for the code Toaba
    /// emailed and call <see cref="VerifyAsync"/>.
    /// </summary>
    public sealed class EmailVerification
    {
        readonly PlayersService players;
        internal readonly PendingCode Pending;

        /// <summary>Where the code went; null for a Google or Apple account's email.</summary>
        public string Email { get; }

        /// <summary>Whether the player must enter a code. False when the sign-in is complete.</summary>
        public bool NeedsCode => Pending != null;

        /// <summary>When the code stops working, when known.</summary>
        public DateTimeOffset? ExpireTime => Pending?.ExpireTime;

        internal EmailVerification(PlayersService players, string email, PendingCode pending)
        {
            this.players = players;
            Email = email;
            Pending = pending;
        }

        /// <summary>Completes the sign-in with the code the player entered.</summary>
        /// <exception cref="InvalidOperationException">No code is needed.</exception>
        /// <exception cref="ToabaException">
        /// <c>invalid_code</c>: the code is wrong or expired; let the player try again. <c>not_signed_in</c>: the code adds
        /// an email, and no player is signed in.
        /// </exception>
        public Awaitable VerifyAsync(string code, CancellationToken cancellation = default) =>
            players.VerifyAsync(this, code, cancellation);
    }

    [Preserve]
    internal sealed class PendingCode
    {
        public string Id;
        public DateTimeOffset? ExpireTime;
        public string Email;

        /// <summary>Whether it adds an email to the signed-in player.</summary>
        public bool Linking;
    }
}
