using System;

namespace Toaba
{
    /// <summary>
    /// A whole number kept for each player: <see cref="Number"/> is the counter's number, and
    /// <see cref="Subject"/> the number of the instance it is kept for, 0 on a player singleton.
    /// </summary>
    public readonly struct PlayerCounter : IEquatable<PlayerCounter>
    {
        public PlayerCounter(long number, long subject)
        {
            Number = number;
            Subject = subject;
        }

        public long Number { get; }
        public long Subject { get; }

        public bool Equals(PlayerCounter other) => Number == other.Number && Subject == other.Subject;
        public override bool Equals(object other) => other is PlayerCounter counter && Equals(counter);
        public override int GetHashCode() => HashCode.Combine(Number, Subject);
        public static bool operator ==(PlayerCounter left, PlayerCounter right) => left.Equals(right);
        public static bool operator !=(PlayerCounter left, PlayerCounter right) => !left.Equals(right);
    }
}
