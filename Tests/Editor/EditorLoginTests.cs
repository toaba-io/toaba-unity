using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Editor;
using Toaba.Http;

namespace Toaba.Tests
{
    public class EditorLoginTests
    {
        const string AppsPath = "/v1/iam/orgs/org_1/apps";

        const string Device = "{\"device_code\":\"dc_1\",\"user_code\":\"BCDF-GHJK\",\"verification_uri\":\"https://app.toaba.io/device\","
                              + "\"verification_uri_complete\":\"https://app.toaba.io/device?user_code=BCDF-GHJK\",\"expires_in\":900,\"interval\":5}";

        const string Current = "{\"data\":{\"id\":\"tok_1\",\"source\":\"device\",\"owner\":{\"id\":\"usr_1\",\"type\":\"human\",\"name\":\"Dev\","
                               + "\"email\":\"dev@toaba.io\"},\"org\":{\"id\":\"org_1\",\"name\":\"Acme\"}}}";

        const string NoApps = "{\"data\":[]}";

        LoginFixture fixture;
        TestServer server;

        [SetUp]
        public void SetUp()
        {
            fixture = new LoginFixture();
            server = fixture.Server;
        }

        [TearDown]
        public void TearDown() => fixture.Dispose();

        static TestServer.Response Answer(string body, int status = 200) => TestServer.Response.Text(status, body);

        [Test]
        public async Task A_sign_in_polls_while_pending_slows_down_when_asked_and_keeps_the_approved_login()
        {
            server.Answer(200, Device);
            server.Answer(400, "{\"error\":\"authorization_pending\"}");
            server.Answer(400, "{\"error\":\"slow_down\"}");
            server.Answer(400, "{\"error\":\"authorization_pending\"}");
            server.Answer(200, LoginFixture.Tokens("new"));
            server.Answer(200, Current);
            var login = fixture.NewLogin();

            var device = await login.StartSignInAsync(CancellationToken.None);
            await login.WaitForSignInAsync(device, CancellationToken.None);

            Assert.That((device.UserCode, device.Page, device.ExpireTime),
                Is.EqualTo(("BCDF-GHJK", "https://app.toaba.io/device?user_code=BCDF-GHJK", LoginFixture.Now.AddMinutes(15))));
            Assert.That(fixture.Waits.Select(wait => wait.TotalSeconds), Is.EqualTo(new[] { 5.0, 5, 10, 10 }));
            var requests = server.Requests;
            Assert.That(requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
            {
                ("POST", "/oauth/authorize_device"),
                ("POST", "/oauth/token"),
                ("POST", "/oauth/token"),
                ("POST", "/oauth/token"),
                ("POST", "/oauth/token"),
                ("GET", "/v1/iam/access_tokens/current"),
            }));
            Assert.That(requests[0].Body, Is.EqualTo("client_id=toaba-unity"));
            Assert.That(requests.Skip(1).Take(4).Select(LoginFixture.Form).Select(form => (form["grant_type"], form["device_code"], form["client_id"])),
                Is.All.EqualTo(("urn:ietf:params:oauth:grant-type:device_code", "dc_1", "toaba-unity")));
            Assert.That(requests.Take(5).Select(request => request.Headers["Content-Type"]), Is.All.EqualTo("application/x-www-form-urlencoded"));
            Assert.That(requests[5].Headers["Authorization"], Is.EqualTo("Bearer toaba_oat_new"));
            Assert.That(requests.Select(request => request.Headers.ContainsKey("apikey")), Is.All.False);

            var kept = fixture.Kept;
            Assert.That((kept.AccessToken, kept.RefreshToken, kept.ExpireTime, kept.Org.Id, kept.Org.Name, kept.Person),
                Is.EqualTo(("toaba_oat_new", "toaba_ort_new", LoginFixture.Now.AddHours(1), "org_1", "Acme", "dev@toaba.io")));
            Assert.That(login.Login.AccessToken, Is.EqualTo("toaba_oat_new"));
        }

        [Test]
        public async Task The_approval_page_is_the_plain_one_when_Toaba_gives_no_page_with_the_code()
        {
            server.Answer(200, Device.Replace("verification_uri_complete", "unknown"));

            var device = await fixture.NewLogin().StartSignInAsync(CancellationToken.None);

            Assert.That(device.Page, Is.EqualTo("https://app.toaba.io/device"));
        }

        [Test]
        public async Task Waiting_for_approval_needs_no_frames()
        {
            server.Answer(200, Device.Replace("\"interval\":5", "\"interval\":1"));
            server.Answer(400, "{\"error\":\"authorization_pending\"}");
            server.Answer(200, LoginFixture.Tokens("new"));
            server.Answer(200, Current);
            var login = new EditorLogin(server.Url, fixture.Store);

            var device = await login.StartSignInAsync(CancellationToken.None);
            Assert.That(await Expect.Done(login.WaitForSignInAsync(device, CancellationToken.None)), Is.True);

            Assert.That(login.Login.AccessToken, Is.EqualTo("toaba_oat_new"));
        }

        [Test]
        public async Task A_denied_or_expired_sign_in_says_so_and_keeps_no_login()
        {
            var cases = new[]
            {
                ("access_denied", "The sign-in was denied."),
                ("expired_token", "The code expired before it was approved. Sign in again."),
            };
            foreach (var (code, message) in cases)
            {
                server.Answer(200, Device);
                server.Answer(400, "{\"error\":\"authorization_pending\"}");
                server.Answer(400, $"{{\"error\":\"{code}\"}}");
                var login = fixture.NewLogin();
                var device = await login.StartSignInAsync(CancellationToken.None);

                var error = await Expect.Throws<ToabaException>(async () => await login.WaitForSignInAsync(device, CancellationToken.None));

                Assert.That((error.Code, error.Message), Is.EqualTo((code, message)));
                Assert.That((login.Login, fixture.Kept), Is.EqualTo(((Login)null, (Login)null)));
            }
        }

        [Test]
        public async Task A_token_with_time_left_is_used_as_it_is()
        {
            fixture.Keep("old", 6);
            server.Answer(200, NoApps);

            await fixture.NewLogin().ListAsync<Listed>(AppsPath);

            Assert.That(server.Requests.Select(request => (request.Path, request.Headers["Authorization"])), Is.EqualTo(new[]
            {
                (AppsPath, "Bearer toaba_oat_old"),
            }));
        }

        [Test]
        public async Task A_token_about_to_expire_is_renewed_once_for_calls_at_the_same_time_and_kept()
        {
            fixture.Keep("old", 4);
            server.Respond = request => request.Path == "/oauth/token"
                ? Answer(LoginFixture.Tokens("new"))
                : Answer("{\"data\":[{\"id\":\"app_1\",\"name\":\"Game\"}],\"next_page_token\":\"\"}");
            var login = fixture.NewLogin();

            var lists = await Task.WhenAll(login.ListAsync<Listed>(AppsPath), login.ListAsync<Listed>(AppsPath));
            await login.ListAsync<Listed>(AppsPath);

            Assert.That(lists.SelectMany(apps => apps).Select(app => (app.Id, app.Name)), Is.All.EqualTo(("app_1", "Game")));
            var requests = server.Requests;
            Assert.That(
                requests.Where(request => request.Path == "/oauth/token").Select(LoginFixture.Form)
                    .Select(form => (form["grant_type"], form["refresh_token"], form["client_id"])),
                Is.EqualTo(new[] { ("refresh_token", "toaba_ort_old", "toaba-unity") }));
            Assert.That(requests.Where(request => request.Path == AppsPath).Select(request => request.Headers["Authorization"]),
                Is.EqualTo(Enumerable.Repeat("Bearer toaba_oat_new", 3)));
            var kept = fixture.Kept;
            Assert.That((kept.AccessToken, kept.RefreshToken, kept.ExpireTime, kept.Org.Name),
                Is.EqualTo(("toaba_oat_new", "toaba_ort_new", LoginFixture.Now.AddHours(1), "Acme")));
        }

        [Test]
        public async Task A_refused_refresh_signs_out_and_says_to_sign_in_again()
        {
            fixture.Keep("old", -5);
            server.Answer(400, "{\"error\":\"invalid_grant\"}", ("x-request-id", "req_1"));
            var login = fixture.NewLogin();
            var changes = 0;
            login.Changed += () => changes++;

            var error = await Expect.Throws<ToabaException>(async () => await login.ListAsync<Listed>(AppsPath));

            Assert.That((error.Code, error.Message, error.Status, error.RequestId),
                Is.EqualTo((ErrorCodes.Unauthenticated, EditorLogin.Ended, 400, "req_1")));
            Assert.That(EditorLogin.Ended, Is.EqualTo("Your Toaba login has ended. Sign in again in the Toaba window."));
            Assert.That((login.Login, fixture.Kept, changes), Is.EqualTo(((Login)null, (Login)null, 1)));
            Assert.That(server.Requests.Select(request => request.Path), Is.EqualTo(new[] { "/oauth/token" }));
        }

        [Test]
        public async Task An_editor_uses_the_login_another_editor_renewed()
        {
            fixture.Keep("old", 4);
            var first = fixture.NewLogin();
            var second = fixture.NewLogin();
            server.Respond = request => request.Path == "/oauth/token" ? Answer(LoginFixture.Tokens("new")) : Answer(NoApps);

            await first.ListAsync<Listed>(AppsPath);
            await second.ListAsync<Listed>(AppsPath);

            Assert.That(server.Requests.Select(request => (request.Path, request.Headers.GetValueOrDefault("Authorization"))), Is.EqualTo(new[]
            {
                ("/oauth/token", (string)null),
                (AppsPath, "Bearer toaba_oat_new"),
                (AppsPath, "Bearer toaba_oat_new"),
            }));
            Assert.That(second.Login.AccessToken, Is.EqualTo("toaba_oat_new"));
        }

        [Test]
        public async Task A_refresh_another_editor_made_meanwhile_is_used_and_the_login_kept()
        {
            fixture.Keep("old", 4);
            server.Respond = request =>
            {
                if (request.Path != "/oauth/token")
                    return Answer(NoApps);
                fixture.Keep("other", 60);
                return Answer("{\"error\":\"invalid_grant\"}", 400);
            };
            var login = fixture.NewLogin();

            await login.ListAsync<Listed>(AppsPath);

            Assert.That(server.Requests.Last().Headers["Authorization"], Is.EqualTo("Bearer toaba_oat_other"));
            Assert.That((login.Login.AccessToken, fixture.Kept.AccessToken), Is.EqualTo(("toaba_oat_other", "toaba_oat_other")));
        }

        [Test]
        public async Task A_refused_token_is_tried_again_with_a_login_another_editor_kept_meanwhile()
        {
            fixture.Keep("old", 60);
            server.Respond = request =>
            {
                if (request.Headers["Authorization"] == "Bearer toaba_oat_new")
                    return Answer(NoApps);
                fixture.Keep("new", 60);
                return Answer("{\"error\":\"unauthenticated\"}", 401);
            };
            var login = fixture.NewLogin();

            await login.ListAsync<Listed>(AppsPath);

            Assert.That(server.Requests.Select(request => request.Headers["Authorization"]),
                Is.EqualTo(new[] { "Bearer toaba_oat_old", "Bearer toaba_oat_new" }));
            Assert.That(fixture.Kept.AccessToken, Is.EqualTo("toaba_oat_new"));
        }

        [Test]
        public async Task A_refused_token_signs_out_when_the_store_still_holds_it()
        {
            fixture.Keep("old", 60);
            server.Answer(401, "{\"error\":\"unauthenticated\"}", ("x-request-id", "req_2"));
            var login = fixture.NewLogin();

            var error = await Expect.Throws<ToabaException>(async () => await login.ListAsync<Listed>(AppsPath));

            Assert.That((error.Code, error.Message, error.Status, error.RequestId),
                Is.EqualTo((ErrorCodes.Unauthenticated, EditorLogin.Ended, 401, "req_2")));
            Assert.That((login.Login, fixture.Kept), Is.EqualTo(((Login)null, (Login)null)));
        }

        [Test]
        public async Task A_list_reads_every_page()
        {
            fixture.Keep("old", 60);
            server.Answer(200, "{\"data\":[{\"id\":\"main\"},{\"id\":\"beta\"}],\"next_page_token\":\"page 2\"}");
            server.Answer(200, "{\"data\":[{\"id\":\"qa\"}],\"next_page_token\":\"\"}");

            var channels = await fixture.NewLogin().ListAsync<Listed>("/v1/game_data/apps/app_1/channels");

            Assert.That(channels.Select(channel => channel.Id), Is.EqualTo(new[] { "main", "beta", "qa" }));
            Assert.That(server.Requests.Select(request => ApiClient.ParseQuery(request.Target)["page_token"]),
                Is.EqualTo(new[] { null, "page 2" }));
        }

        [Test]
        public async Task Signing_out_ends_the_login_on_Toaba_and_forgets_it()
        {
            fixture.Keep("old", 60);
            server.Answer(200, "");
            var login = fixture.NewLogin();

            await login.SignOutAsync();

            var revoke = server.Requests.Single();
            var form = LoginFixture.Form(revoke);
            Assert.That((revoke.Method, revoke.Path, form["token"], form["client_id"]),
                Is.EqualTo(("POST", "/oauth/revoke", "toaba_ort_old", "toaba-unity")));
            Assert.That((login.Login, fixture.Kept), Is.EqualTo(((Login)null, (Login)null)));
        }

        [Test]
        public void Logins_are_kept_per_URL_under_keys_that_are_safe_file_names()
        {
            var local = new SavedValues(fixture.Store);
            local.Save(EditorLogin.StoreKey("http://localhost:9080"), LoginFixture.Saved("local", 60));
            local.Save(EditorLogin.StoreKey("https://manage.toaba.io"), LoginFixture.Saved("production", 60));

            Assert.That(new EditorLogin("http://localhost:9080/", fixture.Store).Login.AccessToken, Is.EqualTo("toaba_oat_local"));
            Assert.That(new EditorLogin("https://manage.toaba.io", fixture.Store).Login.AccessToken, Is.EqualTo("toaba_oat_production"));
            Assert.That(new EditorLogin(server.Url, fixture.Store).Login, Is.Null);
            Assert.That(fixture.Store.Values.Keys, Has.Count.EqualTo(2));
            Assert.That(fixture.Store.Values.Keys.SelectMany(key => key).Intersect(System.IO.Path.GetInvalidFileNameChars().Concat(new[] { ':', '/', '\\' })),
                Is.Empty);
        }
    }
}
