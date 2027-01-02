using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The mail Toaba holds for the signed-in player, such as news and gifts, kept in memory. Load it once after
    /// sign-in, and it stays up to date. When another player signs in, theirs is loaded. Before
    /// <see cref="LoadAsync"/> completes, reads throw <c>mailbox_not_loaded</c>.
    /// </summary>
    public static class Mailbox
    {
        static MailboxService Service => ToabaClient.Shared.Mailbox;

        /// <inheritdoc cref="MailboxService.LoadAsync"/>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether the player's mail is loaded.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>The player's mail, newest first. Unchanged mail stays the same instance.</summary>
        public static IReadOnlyList<Mail> All => Service.Snapshot.All;

        /// <summary>How many mails the player hasn't read.</summary>
        public static int UnreadCount => Service.Snapshot.UnreadCount;

        /// <summary>
        /// Raised when the mail is loaded, changes or is cleared, and when one expires. Check <see cref="IsLoaded"/> before
        /// reading in a handler.
        /// </summary>
        public static event Action Changed
        {
            add => Service.Changed += value;
            remove => Service.Changed -= value;
        }

        /// <summary>
        /// Raised for each unread mail that arrives after the mail was loaded, oldest first, once <see cref="All"/> has it.
        /// </summary>
        public static event Action<Mail> Arrived
        {
            add => Service.Arrived += value;
            remove => Service.Arrived -= value;
        }

        /// <inheritdoc cref="MailboxService.MarkReadAsync"/>
        public static Awaitable MarkReadAsync(Mail mail, CancellationToken cancellation = default) =>
            Service.MarkReadAsync(mail, cancellation);

        /// <inheritdoc cref="MailboxService.DeleteAsync"/>
        public static Awaitable DeleteAsync(Mail mail, CancellationToken cancellation = default) =>
            Service.DeleteAsync(mail, cancellation);
    }
}
