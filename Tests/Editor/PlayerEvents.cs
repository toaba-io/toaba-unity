using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Toaba.Tests
{
    internal static class PlayerEvents
    {
        /// <summary>Completes at the player's next session change.</summary>
        public static Task NextChange(PlayersService players)
        {
            var changed = new TaskCompletionSource<bool>();
            players.SessionChanged += () => changed.TrySetResult(true);
            return changed.Task;
        }

        /// <summary>Counts the session changes from now on.</summary>
        public static Func<int> Changes(PlayersService players)
        {
            var count = 0;
            players.SessionChanged += () => count++;
            return () => count;
        }

        /// <summary>The reasons of the sign-outs from now on.</summary>
        public static List<SignOutReason> SignOuts(PlayersService players)
        {
            var reasons = new List<SignOutReason>();
            players.SignedOut += reasons.Add;
            return reasons;
        }

        /// <summary>Counts the sign-ins from now on.</summary>
        public static Func<int> SignIns(PlayersService players)
        {
            var count = 0;
            players.SignedIn += () => count++;
            return () => count;
        }
    }
}
