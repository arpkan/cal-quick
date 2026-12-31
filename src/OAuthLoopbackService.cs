using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CalQuick
{
    public sealed class OAuthAuthException : InvalidOperationException
    {
        public OAuthAuthException(string message) : base(message) { }
    }

    public sealed class OAuthLoopbackService
    {
        private readonly HttpClient _http;

        public OAuthLoopbackService(HttpClient http)
        {
            _http = http;
        }

        public async Task<OAuthTokenRecord> AuthenticatePkceAsync(
            string authEndpoint,
            string tokenEndpoint,
            string clientId,
            string? clientSecret,
            string scope,
            CancellationToken ct,
            string loopbackHost = "localhost",
            bool includeGoogleOfflineParams = false,
            string? requiredScope = null,
            string? requiredScopeMissingMessage = null)
        {
            int port = GetAvailableLoopbackPort();
            string host = string.IsNullOrWhiteSpace(loopbackHost) ? "localhost" : loopbackHost.Trim();
            string redirectUri = $"http://{host}:{port}/";
            string codeVerifier = CreatePkceVerifier();
            string codeChallenge = CreatePkceChallengeS256(codeVerifier);
            string stateToken = CreateRandomUrlSafe(16);

            using var listener = new HttpListener();
            listener.Prefixes.Add(redirectUri);
            listener.Start();

            string authUrl =
                $"{authEndpoint}?client_id={Uri.EscapeDataString(clientId)}" +
                $"&response_type=code" +
                $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                $"&scope={Uri.EscapeDataString(scope)}" +
                $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
                $"&code_challenge_method=S256" +
                $"&state={Uri.EscapeDataString(stateToken)}" +
                (includeGoogleOfflineParams
                    ? "&access_type=offline&prompt=select_account%20consent"
                    : "&prompt=select_account");

            Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

            string? authCode = null;
            string? error = null;
            bool ok = false;
            bool scopeMissing = false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

            try
            {
                while (true)
                {
                    var contextTask = listener.GetContextAsync();
                    var completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeoutCts.Token));
                    if (completed != contextTask)
                        throw new OperationCanceledException("Sign-in timed out.");

                    var ctx = await contextTask;
                    string path = ctx.Request.Url?.AbsolutePath ?? "/";

                    // Ignore stray browser requests (e.g. /favicon.ico) instead of aborting sign-in
                    if (!string.Equals(path, "/", StringComparison.Ordinal))
                    {
                        ctx.Response.StatusCode = (int)HttpStatusCode.NotFound;
                        ctx.Response.Close();
                        continue;
                    }

                    string? returnedState = ctx.Request.QueryString["state"];
                    error = ctx.Request.QueryString["error"];
                    authCode = ctx.Request.QueryString["code"];

                    ok = string.IsNullOrEmpty(error) && !string.IsNullOrEmpty(authCode) && returnedState == stateToken;
                    if (ok && IsRequiredScopeMissing(ctx.Request.QueryString["scope"], requiredScope))
                    {
                        // The user signed in but left the permission box empty, so the connection would be useless
                        ok = false;
                        scopeMissing = true;
                        error = requiredScopeMissingMessage ?? "A required permission was not granted.";
                    }
                    string html = ok
                        ? "<!DOCTYPE html><html><body style='font-family:Segoe UI,sans-serif;background:#111520;color:#eef1f7;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;'><div style='text-align:center;padding:28px 36px;border-radius:14px;background:#191d28;border:1px solid #2e374b;'><h2 style='color:#60cdff;margin:0 0 8px;'>Connected to CalQuick</h2><p style='margin:0;color:#9aa3b5;'>You can close this browser tab and return to CalQuick.</p></div></body></html>"
                        : $"<!DOCTYPE html><html><body style='font-family:Segoe UI,sans-serif;background:#111520;color:#eef1f7;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;'><div style='text-align:center;padding:28px 36px;border-radius:14px;background:#191d28;border:1px solid #f87171;'><h2 style='color:#f87171;margin:0 0 8px;'>{(scopeMissing ? "Calendar Access Missing" : "Sign-in Cancelled")}</h2><p style='margin:0;color:#9aa3b5;'>{WebUtility.HtmlEncode(error ?? "Authorization failed.")}</p></div></body></html>";

                    byte[] buf = Encoding.UTF8.GetBytes(html);
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.ContentLength64 = buf.Length;
                    await ctx.Response.OutputStream.WriteAsync(buf, 0, buf.Length, ct);
                    ctx.Response.Close();
                    break;
                }
            }
            finally
            {
                try { listener.Stop(); } catch { }
            }

            if (scopeMissing)
                throw new OAuthAuthException(error!);
            if (!ok || string.IsNullOrEmpty(authCode))
                throw new OAuthAuthException($"OAuth sign-in failed: {error ?? "invalid state"}");

            var form = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "authorization_code",
                ["code"] = authCode,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier
            };
            if (!string.IsNullOrWhiteSpace(clientSecret))
                form["client_secret"] = clientSecret.Trim();

            return await ExchangeTokenAsync(tokenEndpoint, form, existingRefreshToken: null, ct);
        }

        /// <summary>
        /// True when the provider lists the granted scopes and the required one is not among them.
        /// Providers that send no list are trusted, because they grant all scopes or none.
        /// </summary>
        internal static bool IsRequiredScopeMissing(string? grantedScopes, string? requiredScope) =>
            !string.IsNullOrWhiteSpace(requiredScope)
            && !string.IsNullOrWhiteSpace(grantedScopes)
            && Array.IndexOf(grantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries), requiredScope) < 0;

        public async Task<OAuthTokenRecord> RefreshTokenAsync(
            string tokenEndpoint,
            string clientId,
            string? clientSecret,
            string refreshToken,
            string? scope,
            CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken
            };
            if (!string.IsNullOrWhiteSpace(clientSecret))
                form["client_secret"] = clientSecret.Trim();
            if (!string.IsNullOrWhiteSpace(scope))
                form["scope"] = scope;

            return await ExchangeTokenAsync(tokenEndpoint, form, refreshToken, ct);
        }

        private async Task<OAuthTokenRecord> ExchangeTokenAsync(
            string tokenEndpoint,
            Dictionary<string, string> form,
            string? existingRefreshToken,
            CancellationToken ct)
        {
            using var content = new FormUrlEncodedContent(form);
            using var resp = await _http.PostAsync(tokenEndpoint, content, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                if (code == 400 || code == 401 || code == 403 ||
                    body.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("invalid_client", StringComparison.OrdinalIgnoreCase))
                {
                    throw new OAuthAuthException($"Token exchange failed ({code}).");
                }
                throw new HttpRequestException($"Token exchange failed ({code}).", null, resp.StatusCode);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string access = root.GetProperty("access_token").GetString() ?? string.Empty;
            string refresh = root.TryGetProperty("refresh_token", out var rt) && !string.IsNullOrWhiteSpace(rt.GetString())
                ? rt.GetString()!
                : (existingRefreshToken ?? string.Empty);
            int expiresIn = root.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;

            return new OAuthTokenRecord
            {
                AccessToken = access,
                RefreshToken = refresh,
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn))
            };
        }

        private static int GetAvailableLoopbackPort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                l.Start();
                return ((IPEndPoint)l.LocalEndpoint).Port;
            }
            finally
            {
                try { l.Stop(); } catch { }
            }
        }

        private static string CreatePkceVerifier() => CreateRandomUrlSafe(32);

        private static string CreatePkceChallengeS256(string verifier)
        {
            byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
            return Base64UrlEncode(hash);
        }

        private static string CreateRandomUrlSafe(int byteCount)
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(byteCount);
            return Base64UrlEncode(bytes);
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
        }
    }
}
