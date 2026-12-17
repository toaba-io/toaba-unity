using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Toaba.Editor;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>A Toaba server, and logins to it kept in memory.</summary>
    internal sealed class LoginFixture : IDisposable
    {
        public static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

        public readonly TestServer Server = new TestServer();
        public readonly MemoryStore Store = new MemoryStore();
        public readonly List<TimeSpan> Waits = new List<TimeSpan>();

        public EditorLogin NewLogin() => new EditorLogin(Server.Url, Store, Instant.Wait(Waits), () => Now);

        public Login Kept => new SavedValues(Store).Load<Login>(EditorLogin.StoreKey(Server.Url));

        public void Keep(string name, double minutesLeft) => new SavedValues(Store).Save(EditorLogin.StoreKey(Server.Url), Saved(name, minutesLeft));

        public static Login Saved(string name, double minutesLeft) => new Login
        {
            AccessToken = "toaba_oat_" + name,
            RefreshToken = "toaba_ort_" + name,
            ExpireTime = Now.AddMinutes(minutesLeft),
            Org = new LoginOrg { Id = "org_1", Name = "Acme" },
            Person = "dev@toaba.io",
        };

        public static string Tokens(string name) =>
            $"{{\"access_token\":\"toaba_oat_{name}\",\"token_type\":\"Bearer\",\"expires_in\":3600,\"refresh_token\":\"toaba_ort_{name}\"}}";

        public static NameValueCollection Form(TestServer.Request request) => ApiClient.ParseQuery("?" + request.Body);

        public void Dispose() => Server.Dispose();
    }
}
