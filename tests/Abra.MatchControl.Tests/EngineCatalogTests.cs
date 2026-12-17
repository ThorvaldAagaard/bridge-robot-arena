using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>engines.json validation (EngineCatalog.Load).</summary>
    public class EngineCatalogTests
    {
        /// <summary>
        /// A line without "kind" is refused. It used to default to "ben", so QPlus, WBridge5 and the other
        /// Seat Robot API engines were seated as BEN, and one with no "system" either would have been read
        /// with BEN-21GF.
        /// </summary>
        [Fact]
        public void An_engine_without_a_kind_is_refused()
            => Assert.Contains("'QPlus' has no kind",
                LoadError("""[ { "name": "QPlus", "system": "QPlus", "url": "http://h:18681" } ]"""));

        /// <summary>seatapi is any Seat Robot API server: with no system, Brill would read its calls as Brill's.</summary>
        [Fact]
        public void A_seatapi_engine_without_a_system_is_refused()
            => Assert.Contains("'QPlus' has kind 'seatapi' and no system",
                LoadError("""[ { "name": "QPlus", "kind": "seatapi", "url": "http://h:18681" } ]"""));


        private static string LoadError(string json)
        {
            string dir = Path.Combine(Path.GetTempPath(), "mc-catalog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "engines.json"), json);
                return Assert.Throws<InvalidOperationException>(() => EngineCatalog.Load(dir)).Message;
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
