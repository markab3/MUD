using System.Linq;
using MUD.Core.Startup;
using Xunit;

namespace MUD.Tests
{
    public class WorldStartupTests
    {
        [Fact]
        public void Steps_are_named_and_in_the_order_they_run_at_start_up()
        {
            var startup = new WorldStartup(null, () => null, null, () => null);

            Assert.Equal(
                new[] { "PrepareDefaultArea", "ImportContent", "PreparePlayerAccounts", "IndexStoredHeartbeatEntries" },
                startup.Steps.Select(s => s.Name).ToArray());
        }
    }
}
