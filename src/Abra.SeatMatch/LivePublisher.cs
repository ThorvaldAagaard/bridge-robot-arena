using System.Text;
using System.Threading.Channels;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Posts the live viewer's state to a <c>Abra.LiveHost</c> (<c>--publish &lt;url&gt;</c>), the
    /// always-on process that serves the PUBLIC page. The host outlives the match -- it keeps the
    /// final card up, says "interrupted" when the posts stop, and shows an idle page between
    /// matches -- which this process, ending with the match, cannot.
    ///
    /// <para><b>Whole states, newest wins.</b> One slot: a state still waiting when the next one
    /// arrives is replaced, so a slow or absent host can never back up into the match. The host
    /// slims what it forwards to each viewer; on localhost the full state costs nothing.</para>
    ///
    /// <para><b>A heartbeat.</b> With nothing new for <see cref="HeartbeatSeconds"/>, the last state
    /// is posted again. That is how the host tells a long think from a dead match: it calls a match
    /// interrupted only when the posts stop altogether.</para>
    /// </summary>
    internal sealed class LivePublisher : IDisposable
    {
        public const int HeartbeatSeconds = 10;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

        private readonly Channel<string> _states = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private string? _last;
        private bool _failing;

        /// <summary>The host's <c>/publish</c> endpoint.</summary>
        public Uri Endpoint { get; }

        /// <summary>
        /// Whether a state may be posted now (<c>--on-air-file</c>); null = always. Checked before every post, the
        /// heartbeat's too, so a match off air never reaches the host -- not even its opening state.
        /// </summary>
        private readonly Func<bool>? _onAir;

        /// <param name="hostUrl">The host's base URL, e.g. <c>http://localhost:8099/</c>.</param>
        /// <param name="onAir">Posts only while this says true; null = always.</param>
        public LivePublisher(string hostUrl, Func<bool>? onAir = null)
        {
            _onAir = onAir;
            if (!Uri.TryCreate(hostUrl.EndsWith('/') ? hostUrl : hostUrl + "/", UriKind.Absolute, out var root)
                || (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException($"--publish: '{hostUrl}' is not an http:// URL.");
            Endpoint = new Uri(root, "publish");
            _loop = Task.Run(LoopAsync);
        }

        public void Offer(string state) => _states.Writer.TryWrite(state);

        private async Task LoopAsync()
        {
            while (true)
            {
                string? state;
                using (var tick = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    tick.CancelAfter(TimeSpan.FromSeconds(HeartbeatSeconds));
                    try { state = await _states.Reader.ReadAsync(tick.Token).ConfigureAwait(false); }
                    catch (ChannelClosedException) { return; }               // disposed, and nothing left to send
                    catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { state = _last; } // heartbeat
                    catch (OperationCanceledException) { return; }
                }
                if (state == null) continue;
                _last = state;
                if (_onAir != null && !_onAir()) continue;   // off air: kept, sent once the match is on air again
                await PostAsync(state).ConfigureAwait(false);
            }
        }

        private async Task PostAsync(string state)
        {
            try
            {
                using var content = new StringContent(state, Encoding.UTF8, "application/json");
                using var response = await Http.PostAsync(Endpoint, content, _stop.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (_failing)
                {
                    _failing = false;
                    Console.WriteLine($"  Live host at {Endpoint} is receiving the match again.");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Said once, not on every state: the match goes on whether or not anyone watches.
                if (_failing || _stop.IsCancellationRequested) return;
                _failing = true;
                Console.WriteLine($"  Live host at {Endpoint} is not answering ({ex.Message}); the match goes on, and posting resumes when it does.");
            }
        }

        /// <summary>Sends what is still waiting -- normally the final state -- then stops.</summary>
        public void Dispose()
        {
            _states.Writer.TryComplete();
            if (!_loop.Wait(TimeSpan.FromSeconds(5))) _stop.Cancel();
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _stop.Cancel();
        }
    }
}
