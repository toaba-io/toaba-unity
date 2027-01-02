using System;
using System.Collections.Generic;
using System.Linq;

namespace Toaba
{
    /// <summary>A player's mail as Toaba has it, with the changes it hasn't answered yet on top.</summary>
    internal sealed class MailboxSnapshot
    {
        readonly Mail[] stored;
        readonly MailChange[] unanswered;

        /// <summary>Newest first.</summary>
        public IReadOnlyList<Mail> All { get; }

        public int UnreadCount { get; }

        public DateTimeOffset? NextExpiry { get; }

        public MailboxSnapshot(IEnumerable<Mail> mails) : this(mails, Array.Empty<MailChange>())
        {
        }

        MailboxSnapshot(IEnumerable<Mail> stored, IEnumerable<MailChange> unanswered)
        {
            this.stored = stored.ToArray();
            this.unanswered = unanswered.ToArray();
            var results = new Dictionary<string, Mail>();
            foreach (var change in this.unanswered)
                results[change.Id] = change.Result;
            All = Array.AsReadOnly(this.stored
                .Select(mail => results.TryGetValue(mail.Id, out var result) ? result : mail)
                .Where(mail => mail != null)
                .ToArray());
            UnreadCount = All.Count(mail => !mail.IsRead);
            NextExpiry = this.stored.Min(mail => (DateTimeOffset?)mail.ExpireTime);
        }

        public Mail Find(string id) => All.FirstOrDefault(mail => mail.Id == id);

        /// <summary>The unread mail an earlier snapshot didn't have, oldest first.</summary>
        public IEnumerable<Mail> NewSince(MailboxSnapshot earlier) =>
            All.Where(mail => !mail.IsRead && earlier.stored.All(held => held.Id != mail.Id)).Reverse();

        /// <summary>With the mail Toaba has now.</summary>
        public MailboxSnapshot With(IEnumerable<Mail> mails)
        {
            var held = stored.ToLookup(mail => mail.Id);
            return new MailboxSnapshot(
                mails.Select(mail => held[mail.Id].FirstOrDefault(same => same.IsRead == mail.IsRead) ?? mail), unanswered);
        }

        public MailboxSnapshot At(DateTimeOffset now) =>
            NextExpiry <= now ? new MailboxSnapshot(stored.Where(mail => mail.ExpireTime > now), unanswered) : this;

        public MailboxSnapshot Asked(MailChange change) => new MailboxSnapshot(stored, unanswered.Append(change));

        /// <summary>Keeps what the change left of the mail; null for nothing.</summary>
        public MailboxSnapshot Answered(MailChange change, Mail left) => new MailboxSnapshot(
            stored.Select(mail => mail.Id == change.Id ? left : mail).Where(mail => mail != null), Without(change));

        public MailboxSnapshot Failed(MailChange change) => new MailboxSnapshot(stored, Without(change));

        IEnumerable<MailChange> Without(MailChange change) => unanswered.Where(other => other != change);
    }

    /// <summary>A change the game asked for, and the mail after it; null when deleted.</summary>
    internal sealed class MailChange
    {
        public string Id { get; }

        public Mail Result { get; }

        public MailChange(string id, Mail result)
        {
            Id = id;
            Result = result;
        }
    }
}
