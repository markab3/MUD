using MUD.Core.Commands;
using MUD.Core.GameObjects;

namespace MUD.Core.Modules
{
    /// <summary>
    /// A command a module declared (MODULES 5.4), as core's command set sees it. It is an ordinary ICommand in World.AllCommands, so command resolution,
    /// `commands`, `help` and the learned-command matching treat it like any command of its category. It holds no connection: DoCommand asks the dispatcher
    /// to find the module by name at that moment, so a hand-over is followed without a gap and a module that is down answers "That command is unavailable
    /// right now." The proxy stays registered whatever happens to the module.
    /// </summary>
    public sealed class ModuleCommandProxy : ICommand
    {
        private readonly ModuleDispatcher _dispatcher;

        public ModuleCommandProxy(ModuleDispatcher dispatcher, string module, string[] keywords, string helpText)
        {
            _dispatcher = dispatcher;
            Module = module;
            CommandKeywords = keywords;
            HelpText = helpText;
        }

        /// <summary>The module that declared the command.</summary>
        public string Module { get; }

        /// <summary>The first keyword: the name a delivery carries in its command field.</summary>
        public string Name { get { return CommandKeywords[0]; } }

        public string[] CommandKeywords { get; }

        public CommandCategories CommandCategory { get { return CommandCategories.Learned; } }

        /// <summary>Replaced when the module declares the command again.</summary>
        public string HelpText { get; set; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { input ?? string.Empty };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            _dispatcher.RunCommand(this, commandIssuer, (string)commandArgs[0]);
        }
    }
}
