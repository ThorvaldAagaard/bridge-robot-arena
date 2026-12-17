using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Abra.Shared;

namespace Abra.MatchControl
{
    /// <summary>
    /// Who may use Match Control. One operator password (CONTROL_PASSWORD), given once on the sign-in page and then
    /// remembered in a signed cookie, or sent by a script as <c>Authorization: Bearer &lt;password&gt;</c>.
    ///
    /// <para>Without a password the page is open to whoever reaches it, which is meant for one's own computer. A
    /// request that came through a reverse proxy is then refused: that is how a page ends up on the internet.</para>
    /// </summary>
    public sealed class Access
    {
        public const string CookieName = "abra_session";
        public const int MinimumLength = 12;
        internal const int AllowedFailures = 5;
        internal static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);
        internal static readonly TimeSpan SessionTime = TimeSpan.FromDays(14);

        private readonly byte[]? _password;   // SHA-256, so a comparison never depends on the length given
        private readonly byte[] _key;
        private readonly ConcurrentDictionary<string, (int Count, DateTime LastUtc)> _failures = new();
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        /// <param name="password">Null or empty = no sign-in.</param>
        /// <param name="sessionSecret">Random bytes kept in the data folder, so a restart signs nobody out.</param>
        public Access(string? password, byte[] sessionSecret)
        {
            password = password?.Trim();
            if (password is { Length: > 0 and < MinimumLength })
                throw new InvalidOperationException($"CONTROL_PASSWORD is too short: use at least {MinimumLength} characters.");
            _password = string.IsNullOrEmpty(password) ? null : Hash(password);
            // The password is part of the key: changing it signs everyone out.
            _key = HMACSHA256.HashData(sessionSecret, _password ?? Array.Empty<byte>());
        }

        public bool Required => _password != null;

        /// <summary>The secret in <paramref name="dataDir"/>/session.key, made on the first start.</summary>
        public static byte[] LoadSecret(string dataDir)
        {
            string file = Path.Combine(dataDir, "session.key");
            if (File.Exists(file) && File.ReadAllBytes(file) is { Length: 32 } kept) return kept;
            byte[] made = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(file, made);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return made;
        }

        private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

        internal bool PasswordIs(string? given)
            => _password != null && given != null && CryptographicOperations.FixedTimeEquals(Hash(given.Trim()), _password);

        internal string NewSession(DateTime utc)
        {
            string until = new DateTimeOffset(utc + SessionTime).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return until + "." + Sign(until);
        }

        internal bool SessionIs(string? cookie, DateTime utc)
        {
            string[] parts = (cookie ?? "").Split('.');
            return parts.Length == 2
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(Sign(parts[0])))
                && long.TryParse(parts[0], out long until) && new DateTimeOffset(utc).ToUnixTimeSeconds() < until;
        }

        private string Sign(string text) => Base64Url.EncodeToString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text)));

        /// <summary>Whether <paramref name="client"/> has guessed wrong too often to be answered now.</summary>
        internal bool IsLocked(string client, DateTime utc)
            => _failures.TryGetValue(client, out var f) && f.Count >= AllowedFailures && utc - f.LastUtc < LockTime;

        internal void Failed(string client, DateTime utc)
        {
            foreach (var old in _failures.Where(f => utc - f.Value.LastUtc >= LockTime).ToList()) _failures.TryRemove(old);
            _failures.AddOrUpdate(client, (1, utc), (_, f) => (f.Count + 1, utc));
        }

        /// <summary>
        /// The password, checked one at a time and with a pause after a wrong one, so however many addresses take
        /// part nobody gets more than a few guesses a second.
        /// </summary>
        internal async Task<bool> TryPasswordAsync(string client, string? given, CancellationToken ct)
        {
            if (IsLocked(client, DateTime.UtcNow)) return false;
            await _oneAtATime.WaitAsync(ct);
            try
            {
                if (PasswordIs(given)) { _failures.TryRemove(client, out _); return true; }
                Failed(client, DateTime.UtcNow);
                await Task.Delay(400, ct);
                return false;
            }
            finally { _oneAtATime.Release(); }
        }

        internal static bool CameThroughProxy(IHeaderDictionary headers)
            => headers.ContainsKey("X-Forwarded-For") || headers.ContainsKey("X-Forwarded-Proto") || headers.ContainsKey("X-Real-IP") || headers.ContainsKey("Forwarded");

        /// <summary>
        /// Whether a request that changes something comes from a page of ours. A browser always names the page it
        /// comes from; a script, which has no cookie to misuse, names none.
        /// </summary>
        internal static bool FromOurPage(string method, string? origin, string host, string? forwardedHost, string? fetchSite)
        {
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return true;
            if (string.IsNullOrEmpty(origin)) return fetchSite is null or "" or "same-origin" or "none";
            return Uri.TryCreate(origin, UriKind.Absolute, out var from)
                && (Same(from, host) || (!string.IsNullOrEmpty(forwardedHost) && Same(from, forwardedHost)));

            static bool Same(Uri from, string host) => from.Authority.Equals(host, StringComparison.OrdinalIgnoreCase)
                || $"{from.Host}:{from.Port}".Equals(host, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The visitor's address: the proxy's word for it when the request comes from a proxy on our own network.</summary>
        private static string ClientOf(HttpContext ctx)
        {
            var remote = ctx.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : IPAddress.None;
            string? forwarded = ctx.Request.Headers["X-Forwarded-For"].ToString() is { Length: > 0 } f ? f.Split(',')[^1].Trim() : null;
            return forwarded != null && (IPAddress.IsLoopback(remote) || EngineDef.IsPrivate(remote.ToString())) ? forwarded : remote.ToString();
        }

        private static bool IsHttps(HttpRequest r)
            => r.IsHttps || r.Headers["X-Forwarded-Proto"].ToString().Split(',')[^1].Trim().Equals("https", StringComparison.OrdinalIgnoreCase);

        /// <summary>In front of everything Match Control serves, its pages included.</summary>
        public async Task HandleAsync(HttpContext ctx, RequestDelegate next)
        {
            var request = ctx.Request;
            var response = ctx.Response;
            string path = request.Path.Value ?? "/";
            if (path == "/health") { await next(ctx); return; }

            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "same-origin";
            if (!FromOurPage(request.Method, request.Headers.Origin, request.Host.Value ?? "", request.Headers["X-Forwarded-Host"], request.Headers["Sec-Fetch-Site"]))
            {
                await Say(response, 403, "This request came from another website.");
                return;
            }

            if (!Required)
            {
                if (CameThroughProxy(request.Headers))
                    await Say(response, 403, "Match Control has no password, so it does not answer through a proxy. Set CONTROL_PASSWORD and start ABRA again.");
                else if (path is "/login" or "/logout") response.Redirect("/");
                else await next(ctx);
                return;
            }

            response.Headers.CacheControl = "no-store";
            string client = ClientOf(ctx);
            if (path == "/login" && HttpMethods.IsPost(request.Method))
            {
                string? given = request.HasFormContentType ? (await request.ReadFormAsync(ctx.RequestAborted))["password"].ToString() : null;
                if (await TryPasswordAsync(client, given, ctx.RequestAborted))
                {
                    response.Cookies.Append(CookieName, NewSession(DateTime.UtcNow), new CookieOptions
                        { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = IsHttps(request), Path = "/", MaxAge = SessionTime });
                    response.Redirect("/");
                }
                else await Page(response, IsLocked(client, DateTime.UtcNow)
                    ? (429, $"Too many wrong passwords. Try again in {LockTime.TotalMinutes:0} minutes.") : (401, "Wrong password."));
                return;
            }
            if (path == "/logout" && HttpMethods.IsPost(request.Method))
            {
                response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
                response.Redirect("/login");
                return;
            }

            string authorization = request.Headers.Authorization.ToString();
            bool signedIn = SessionIs(request.Cookies[CookieName], DateTime.UtcNow)
                || (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && await TryPasswordAsync(client, authorization[7..], ctx.RequestAborted));
            if (path == "/login")
            {
                if (signedIn) response.Redirect("/"); else await Page(response, (200, ""));
            }
            else if (signedIn) await next(ctx);
            else if (HttpMethods.IsGet(request.Method) && !path.StartsWith("/api/", StringComparison.Ordinal)) response.Redirect("/login");
            else await Say(response, 401, "Sign in first.");
        }

        private static Task Say(HttpResponse response, int status, string text)
        {
            response.StatusCode = status;
            response.ContentType = "text/plain; charset=utf-8";
            return response.WriteAsync(text);
        }

        private static Task Page(HttpResponse response, (int Status, string Message) answer)
        {
            response.StatusCode = answer.Status;
            response.ContentType = "text/html; charset=utf-8";
            return response.WriteAsync($$"""
                <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Sign in · ABRA Match Control</title>
                <style>
                  body{font:16px/1.5 system-ui,sans-serif;margin:0;min-height:100vh;display:grid;place-items:center;background:#0f2a1d;color:#eef5f0}
                  form{width:min(320px,86vw);display:grid;gap:12px} h1{font-size:22px;margin:0} p{margin:0} .wrong{color:#ffb4a8}
                  input,button{font:inherit;padding:10px;border-radius:6px;border:1px solid #5d8570;box-sizing:border-box;width:100%}
                  button{background:#e8c15a;color:#1c1c1c;border:0;font-weight:600;cursor:pointer} footer{font-size:12px;opacity:.75}
                </style></head><body><form method="post" action="/login">
                <h1>ABRA Match Control</h1>
                <p class="wrong" role="alert">{{answer.Message}}</p>
                <label for="p">Password</label>
                <input id="p" name="password" type="password" autocomplete="current-password" required autofocus>
                <button>Sign in</button>
                <footer>{{WebUtility.HtmlEncode(AbraInfo.Title)}}</footer>
                </form></body></html>
                """);
        }
    }
}
