using MUD.Core;
using MUD.Core.Commands;
using Xunit;

namespace MUD.Tests
{
    [Collection("World construction")]
    public class PromoteCommandParseTests
    {
        private static PromoteCommand Command()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            return new PromoteCommand(world);
        }

        [Theory]
        [InlineData("promote bob to creator")]
        [InlineData("Promote bob to creator")]
        [InlineData("PROMOTE Bob TO Creator")]
        public void ParseCommand_IgnoresCase_AndLowercasesNameAndRank(string input)
        {
            object[] args = Command().ParseCommand(null, input);
            Assert.NotNull(args);
            Assert.Equal("bob", args[0]);
            Assert.Equal("creator", args[1]);
        }
    }
}
