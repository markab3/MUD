using System.Collections.Generic;
using System.Threading.Tasks;
using MUD.Contracts;

namespace MUD.Modules.Sdk
{
    /// <summary>
    /// One command a module provides (MODULES 5.4): its keywords, its help text, its category, how it reads a typed line and what it does with it.
    /// A module implements it once per command, in its own file under the module project's Commands folder, and registers the instance with
    /// ModuleDefinition.Command(ModuleCommand), the way a ModuleBehavior is registered. At start (and again after a hand-over) the SDK declares
    /// the commands to core, which keeps a proxy for each in its command set. A typed line for the command then arrives as a delivery with the
    /// command's name, and the answer is a BehaviorResult: handled with a message and emitted events, exactly as for a command.entered behavior.
    /// Only the category Learned exists: a living can use the command only when its known commands list names it.
    /// The command runs one delivery at a time (D62).
    /// </summary>
    public abstract class ModuleCommand
    {
        /// <summary>The words that select the command. The first is its name.</summary>
        public abstract IReadOnlyList<string> Keywords { get; }

        public abstract string HelpText { get; }

        public virtual CommandCategory Category { get { return CommandCategory.Learned; } }

        /// <summary>Reads the typed line. Null means the line is not this command's (for example the verb with more words): core is told it was not taken.</summary>
        public abstract string[] ParseCommand(string line);

        /// <summary>Runs the command for the actor named by the delivery's actor party. Answer AllowAndHandled with a message and emitted events.</summary>
        public abstract Task<BehaviorResult> DoCommandAsync(BehaviorCall call, string[] arguments, ModuleContext context);

        /// <summary>The name core knows the command by: its first keyword, in lower case.</summary>
        public string Name { get { return Keywords[0].ToLowerInvariant(); } }

        internal CommandDecl ToDeclaration()
        {
            var declaration = new CommandDecl { HelpText = HelpText ?? string.Empty, Category = Category };
            declaration.Keywords.AddRange(Keywords);
            return declaration;
        }
    }
}
