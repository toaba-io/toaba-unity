using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;

namespace Toaba.Editor
{
    /// <summary>Toaba's OAuth endpoints for the editor: the device login (RFC 8628), refresh and revocation.</summary>
    internal static class DeviceLogin
    {
        const string ClientId = "toaba-unity";
        const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";
        static readonly TimeSpan SlowDown = TimeSpan.FromSeconds(5);

        public static async Task<DeviceAuthorization> StartAsync(ApiClient api, DateTimeOffset now, CancellationToken cancellation)
        {
            var device = (await PostAsync(api, "/oauth/authorize_device", new[] { ("client_id", ClientId) }, cancellation))
                .Body<DeviceAuthorization>();
            device.ExpireTime = now.AddSeconds(device.ExpiresIn);
            return device;
        }

        /// <summary>Polls as often as Toaba allows until the person approves the login, denies it, or the code expires.</summary>
        public static async Task<TokenAnswer> WaitForApprovalAsync(ApiClient api, DeviceAuthorization device, CancellationToken cancellation)
        {
            var interval = TimeSpan.FromSeconds(device.Interval > 0 ? device.Interval : 5);
            while (true)
            {
                await api.WaitAsync(interval, cancellation);
                try
                {
                    return await TokenAsync(api, new[] { ("grant_type", DeviceGrant), ("device_code", device.DeviceCode) }, cancellation);
                }
                catch (ToabaException error) when (error.Code == ErrorCodes.AuthorizationPending)
                {
                }
                catch (ToabaException error) when (error.Code == ErrorCodes.SlowDown)
                {
                    interval += SlowDown;
                }
                catch (ToabaException error) when (error.Code == ErrorCodes.AccessDenied)
                {
                    throw new ToabaException(error.Code, "The sign-in was denied.", error.Status, requestId: error.RequestId);
                }
                catch (ToabaException error) when (error.Code == ErrorCodes.ExpiredToken)
                {
                    throw new ToabaException(
                        error.Code, "The code expired before it was approved. Sign in again.", error.Status, requestId: error.RequestId);
                }
            }
        }

        public static Task<TokenAnswer> RefreshAsync(ApiClient api, string refreshToken, CancellationToken cancellation) =>
            TokenAsync(api, new[] { ("grant_type", "refresh_token"), ("refresh_token", refreshToken) }, cancellation);

        /// <summary>Ends the login on Toaba. Toaba answers the same for a login that has already ended.</summary>
        public static Task RevokeAsync(ApiClient api, string refreshToken, CancellationToken cancellation) =>
            PostAsync(api, "/oauth/revoke", new[] { ("client_id", ClientId), ("token", refreshToken) }, cancellation);

        static async Task<TokenAnswer> TokenAsync(ApiClient api, (string Name, string Value)[] grant, CancellationToken cancellation)
        {
            var answer = (await PostAsync(api, "/oauth/token", grant.Append(("client_id", ClientId)), cancellation)).Body<TokenAnswer>();
            return string.IsNullOrEmpty(answer?.AccessToken) || string.IsNullOrEmpty(answer.RefreshToken)
                ? throw new ToabaException(ErrorCodes.UnexpectedResponse, "Toaba's answer to the sign-in has no tokens.")
                : answer;
        }

        static Task<ApiResponse> PostAsync(
            ApiClient api, string path, IEnumerable<(string Name, string Value)> form, CancellationToken cancellation) =>
            EditorLoop.RunAsync(async () => await api.PostFormAsync(path, form, cancellation));
    }

    internal sealed class DeviceAuthorization
    {
        public string DeviceCode { get; set; }
        public string UserCode { get; set; }
        public string VerificationUri { get; set; }
        public string VerificationUriComplete { get; set; }
        public int ExpiresIn { get; set; }
        public int Interval { get; set; }
        public DateTimeOffset ExpireTime { get; set; }

        /// <summary>The approval page, with the code filled in when Toaba gives that page.</summary>
        public string Page => string.IsNullOrEmpty(VerificationUriComplete) ? VerificationUri : VerificationUriComplete;
    }

    internal sealed class TokenAnswer
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public int ExpiresIn { get; set; }
    }
}
