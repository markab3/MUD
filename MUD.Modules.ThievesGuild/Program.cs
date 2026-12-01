using System.Threading.Tasks;
using MUD.Modules.Sdk;

namespace MUD.Modules.ThievesGuild
{
    public static class Program
    {
        // Core starts this program from modules/thievesguild/thievesguild (D67). `--describe` prints the description and exits.
        public static Task<int> Main(string[] args)
        {
            return ModuleRunner.RunProcessAsync(ThievesGuildModule.Define(), args);
        }
    }
}
