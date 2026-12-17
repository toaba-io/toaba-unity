using System;

namespace Toaba.Editor
{
    /// <summary>A developer's login to Toaba: its tokens, and the org and person they act for.</summary>
    internal sealed class Login
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public DateTimeOffset ExpireTime { get; set; }
        public LoginOrg Org { get; set; }

        /// <summary>The person's email or name, when Toaba gives one.</summary>
        public string Person { get; set; }

        public static Login From(TokenAnswer tokens, DateTimeOffset now, LoginOrg org, string person) =>
            new Login
            {
                AccessToken = tokens.AccessToken,
                RefreshToken = tokens.RefreshToken,
                ExpireTime = now.AddSeconds(tokens.ExpiresIn),
                Org = org,
                Person = person,
            };

        public Login Renewed(TokenAnswer tokens, DateTimeOffset now) => From(tokens, now, Org, Person);
    }

    internal sealed class LoginOrg
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }
}
