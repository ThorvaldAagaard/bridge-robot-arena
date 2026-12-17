namespace Abra.Pbn
{
    public static class PbnTagId
    {
        public const string Event = "Event";
        public const string Site = "Site";
        public const string Date = "Date";
        public const string Round = "Round";
        public const string Board = "Board";
        public const string West = "West";
        public const string North = "North";
        public const string East = "East";
        public const string South = "South";
        public const string Dealer = "Dealer";
        public const string Vulnerable = "Vulnerable";
        public const string Deal = "Deal";
        public const string Scoring = "Scoring";
        public const string Declarer = "Declarer";
        public const string Contract = "Contract";
        public const string Result = "Result";
        public const string Auction = "Auction";
        public const string Play = "Play";
        public const string HomeTeam = "HomeTeam";
        public const string VisitTeam = "VisitTeam";
        public const string EventDate = "EventDate";
        public const string EventSponsor = "EventSponsor";
        public const string Section = "Section";
        public const string Stage = "Stage";
        public const string Room = "Room";
        public const string Table = "Table";
        public const string Competition = "Competition";
        public const string Note = "Note";
        public const string Mode = "Mode";
        public const string System = "System";
        public const string ConventionCard = "ConventionCard";

        // Par information written by deal generators (BBA, Deal, Dealer). Descriptive
        // metadata -- the engine never reads it, but it must survive the PBN round-trip,
        // and Brill.Auditor reports how often the final contract reaches par.
        public const string OptimumScore = "OptimumScore";
        public const string ParContract = "ParContract";
    }
}
