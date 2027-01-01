using System;

namespace Toaba
{
    /// <summary>
    /// Names a counter kept for each player. <see cref="Subject"/> is the number of the instance it belongs to, 0 on a
    /// player singleton. <see cref="State.Counter"/> gives its value.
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
