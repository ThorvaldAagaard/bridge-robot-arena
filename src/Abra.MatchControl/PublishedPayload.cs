namespace Abra.MatchControl
{
    /// <summary>
    /// The last payload a publisher sent successfully, so an unchanged one is not sent again. The engine list is
    /// built every 30 s (the sync loops' tick) but changes a few times a week. Now it goes out at start-up and
    /// then only when it changed. A failed send is not recorded, so the next tick tries again. Thread-safe.
    /// </summary>
    public sealed class PublishedPayload
    {
        private readonly object _gate = new();
        private string? _last;

        /// <summary>Whether <paramref name="payload"/> is the one last sent successfully.</summary>
        public bool IsUnchanged(string payload)
        {
            lock (_gate) return payload == _last;
        }

        /// <summary>Record <paramref name="payload"/> as sent; call only after the send succeeded.</summary>
        public void Sent(string payload)
        {
            lock (_gate) _last = payload;
        }
    }
}
