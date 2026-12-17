using System.Net;

namespace Abra.MatchControl
{
    /// <summary>
    /// Where an owner's logs zip goes when it is too large to mail (RequestMail.cs): the anonymous FTP server
    /// the robot developers already collect from, in a folder named for the engine -- <c>/Brill/RoboBridge/</c>
    /// is the folder its developer already empties. LOGS_FTP_URL moves the root; empty = off.
    ///
    /// </summary>
    public sealed class FtpLogDrop
    {
        private readonly string? _root;
        // file -> URL already uploaded: a mail that failed to send is composed again next tick, without a second upload.
        private readonly Dictionary<string, string> _done = new();
        private readonly object _gate = new();

        public FtpLogDrop()
        {
            string? env = Environment.GetEnvironmentVariable("LOGS_FTP_URL");
            string root = env?.Trim() ?? "";
            _root = root.Length == 0 ? null : root.TrimEnd('/') + "/";
        }

        /// <summary>The download URL once the server holds the whole file; null with the reason otherwise.</summary>
        public async Task<(string? Url, string? Why)> UploadAsync(string engine, string fileName, byte[] content, CancellationToken ct)
        {
            if (_root == null) return (null, "no FTP server is configured (LOGS_FTP_URL)");
            lock (_gate)
                if (_done.TryGetValue(fileName, out var known)) return (known, null);
            string dir = _root + Uri.EscapeDataString(engine) + "/";
            string url = dir + Uri.EscapeDataString(fileName);
            try
            {
#pragma warning disable SYSLIB0014 // FtpWebRequest: obsolete for new protocols, but the plain anonymous FTP this server speaks needs nothing more
                try { using var _ = await Send(dir, WebRequestMethods.Ftp.MakeDirectory, null, ct).ConfigureAwait(false); }
                catch (WebException) { /* it exists already */ }
                using (await Send(url + ".part", WebRequestMethods.Ftp.UploadFile, content, ct).ConfigureAwait(false)) { }
                using (await Send(url + ".part", WebRequestMethods.Ftp.Rename, null, ct, fileName).ConfigureAwait(false)) { }
                long size;
                using (var r = await Send(url, WebRequestMethods.Ftp.GetFileSize, null, ct).ConfigureAwait(false)) size = r.ContentLength;
#pragma warning restore SYSLIB0014
                if (size != content.Length) return (null, $"the server holds {size} of {content.Length} bytes");
                lock (_gate) _done[fileName] = url;
                return (url, null);
            }
            catch (Exception ex) when (ex is WebException or IOException)
            {
                return (null, ex.Message);
            }
        }

#pragma warning disable SYSLIB0014
        private static async Task<FtpWebResponse> Send(string url, string method, byte[]? body, CancellationToken ct, string? renameTo = null)
        {
            var req = (FtpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Credentials = new NetworkCredential("anonymous", "brill@");
            req.UseBinary = true;
            req.UsePassive = true;
            req.Timeout = (int)TimeSpan.FromMinutes(10).TotalMilliseconds;
            if (renameTo != null) req.RenameTo = renameTo;
            using var reg = ct.Register(req.Abort);
            if (body != null)
            {
                req.ContentLength = body.Length;
                await using var s = await req.GetRequestStreamAsync().ConfigureAwait(false);
                await s.WriteAsync(body, ct).ConfigureAwait(false);
            }
            return (FtpWebResponse)await req.GetResponseAsync().ConfigureAwait(false);
        }
#pragma warning restore SYSLIB0014
    }
}
