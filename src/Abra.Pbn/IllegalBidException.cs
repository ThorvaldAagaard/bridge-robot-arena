namespace Abra.Pbn
{
    // Custom exception for illegal bids
    public class IllegalBidException : Exception
    {
        public IllegalBidException(string message) : base(message) { }
        public IllegalBidException(string message, Exception innerException) : base(message, innerException) { }
    }
}
