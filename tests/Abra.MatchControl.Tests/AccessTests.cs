using Microsoft.AspNetCore.Http;

namespace Abra.MatchControl.Tests
{
    /// <summary>Who may use Match Control (Access.cs).</summary>
    public class AccessTests
    {
        private const string Password = "correct horse battery";
        private static readonly byte[] Secret = new byte[32];
        private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static async Task<(int Status, bool Passed, HttpResponse Response)> Ask(Access access, string path, Action<HttpRequest>? with = null, string method = "GET")
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = method;
            ctx.Request.Path = path;
            ctx.Request.Host = new HostString("control.example.org");
            ctx.Response.Body = new MemoryStream();
            with?.Invoke(ctx.Request);
            bool passed = false;
            await access.HandleAsync(ctx, _ => { passed = true; return Task.CompletedTask; });
            return (ctx.Response.StatusCode, passed, ctx.Response);
        }

        [Fact]
        public async Task Without_signing_in_nothing_is_served()
        {
            var access = new Access(Password, Secret);
            Assert.Equal((401, false), await Short(access, "/api/matches"));
            Assert.Equal((401, false), await Short(access, "/api/matches", "POST"));
            Assert.Equal((302, false), await Short(access, "/"));
            Assert.Equal((302, false), await Short(access, "/engines.html"));
            Assert.True((await Ask(access, "/health")).Passed);

            static async Task<(int, bool)> Short(Access a, string path, string method = "GET")
            {
                var r = await Ask(a, path, null, method);
                return (r.Status, r.Passed);
            }
        }

        [Fact]
        public async Task A_session_or_the_password_as_a_bearer_token_lets_one_in()
        {
            var access = new Access(Password, Secret);
            string session = access.NewSession(DateTime.UtcNow);
            Assert.True((await Ask(access, "/api/matches", r => r.Headers.Cookie = $"{Access.CookieName}={session}")).Passed);
            Assert.True((await Ask(access, "/api/matches", r => r.Headers.Authorization = "Bearer " + Password)).Passed);
            Assert.False((await Ask(access, "/api/matches", r => r.Headers.Authorization = "Bearer wrong password")).Passed);
        }

        [Fact]
        public void A_session_ends_cannot_be_altered_and_does_not_survive_a_new_password()
        {
            var access = new Access(Password, Secret);
            string session = access.NewSession(Now);
            Assert.True(access.SessionIs(session, Now.AddDays(13)));
            Assert.False(access.SessionIs(session, Now.AddDays(15)));
            Assert.False(access.SessionIs("9" + session, Now));
            Assert.False(access.SessionIs("9999999999.", Now));
            Assert.False(access.SessionIs(null, Now));
            Assert.False(new Access("another long password", Secret).SessionIs(session, Now));
        }

        [Fact]
        public async Task Five_wrong_passwords_lock_that_visitor_out_for_a_while()
        {
            var access = new Access(Password, Secret);
            for (int i = 0; i < Access.AllowedFailures; i++) Assert.False(await access.TryPasswordAsync("1.2.3.4", "guess", default));
            Assert.False(await access.TryPasswordAsync("1.2.3.4", Password, default));
            Assert.True(await access.TryPasswordAsync("5.6.7.8", Password, default));
            Assert.False(access.IsLocked("1.2.3.4", DateTime.UtcNow + Access.LockTime));
        }

        [Fact]
        public async Task Without_a_password_it_answers_directly_but_not_through_a_proxy()
        {
            var access = new Access("", Secret);
            Assert.True((await Ask(access, "/api/matches")).Passed);
            Assert.Equal(403, (await Ask(access, "/", r => r.Headers["X-Forwarded-For"] = "203.0.113.9")).Status);
            Assert.Throws<InvalidOperationException>(() => new Access("short", Secret));
        }

        [Theory]
        [InlineData("GET", "https://evil.example", true)]
        [InlineData("POST", "https://evil.example", false)]
        [InlineData("POST", "null", false)]
        [InlineData("POST", "https://control.example.org", true)]
        [InlineData("DELETE", "https://control.example.org.evil.example", false)]
        [InlineData("POST", null, true)]   // a script
        public void Another_website_cannot_give_commands(string method, string? origin, bool allowed)
            => Assert.Equal(allowed, Access.FromOurPage(method, origin, "control.example.org", null, null));
    }
}
