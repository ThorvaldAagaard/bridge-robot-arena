namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The PBN mailed after a match numbers the boards 1, 2, ... as the live page does; the file on disk keeps
    /// the deal generator's numbers (90100585 ...), which are what reproduce a deal.
    /// </summary>
    public class MailedPbnTests
    {
        private const string Pbn =
            "% PBN 2.1\r\n% EXPORT\r\n% Written by Abra.SeatMatch.\r\n\r\n" +
            "[Board \"90100585\"]\r\n[Room \"Open\"]\r\n[Dealer \"N\"]\r\n[Vulnerable \"EW\"]\r\n\r\n" +
            "[Board \"90100585\"]\r\n[Room \"Closed\"]\r\n[Dealer \"N\"]\r\n[Vulnerable \"EW\"]\r\n\r\n" +
            "[Board \"90100586\"]\r\n[Room \"Open\"]\r\n[Dealer \"E\"]\r\n[Vulnerable \"All\"]\r\n\r\n" +
            "[Board \"90100586\"]\r\n[Room \"Closed\"]\r\n[Dealer \"E\"]\r\n[Vulnerable \"All\"]\r\n";

        [Fact]
        public void GeneratedDeals_AreNumberedFromOne_BothRoomsAlike()
        {
            string mailed = RequestMailer.RenumberBoards(Pbn);
            Assert.Equal(2, mailed.Split("[Board \"1\"]").Length - 1);
            Assert.Equal(2, mailed.Split("[Board \"2\"]").Length - 1);
            Assert.DoesNotContain("[Board \"9010058", mailed);
        }

        [Fact]
        public void DealerAndVulnerability_StayTheDeals()
        {
            string mailed = RequestMailer.RenumberBoards(Pbn);
            Assert.Contains("[Board \"1\"]\r\n[Room \"Open\"]\r\n[Dealer \"N\"]\r\n[Vulnerable \"EW\"]", mailed);
        }

        [Fact]
        public void HeaderNamesTheDealNumbers_AfterTheLeadingComments()
        {
            string mailed = RequestMailer.RenumberBoards(Pbn);
            Assert.StartsWith("% PBN 2.1\r\n% EXPORT\r\n% Written by Abra.SeatMatch.\r\n% Boards numbered 1-2 as on the live page; board n is deal 90100585 + n - 1 (90100585-90100586).\r\n", mailed);
        }

        [Fact]
        public void NonConsecutiveDeals_ListEveryPair()
        {
            string mailed = RequestMailer.RenumberBoards(Pbn.Replace("90100586", "90100700"));
            Assert.Contains("deals: 1=90100585 2=90100700.", mailed);
        }

        [Fact]
        public void AlreadyNumberedFromOne_IsLeftAlone()
        {
            string pbn = Pbn.Replace("90100585", "1").Replace("90100586", "2");
            Assert.Equal(pbn, RequestMailer.RenumberBoards(pbn));
        }
    }
}
