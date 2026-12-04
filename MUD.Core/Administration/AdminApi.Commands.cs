using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Contracts;
using MUD.Core.Commands;
using MUD.Core.Modules;

namespace MUD.Core.Administration
{
    // The command catalogue (specs/COMMAND_CATALOGUE.md). Read-only, creator or admin, no audit. The commands come from ONE place, the
    // supplier the host passes in (the world's AllCommands), so a command a module registers there is listed without a change here. A command
    // names its module (ICommand.Module, empty for core); the module list comes from the supervisor, as in ListBehaviors.
    public sealed partial class AdminApi
    {
        /// <summary>The longest help text sent per command; longer text is cut.</summary>
        public const int MaxCommandHelpLength = 4000;

        public ListCommandsReply ListCommands(TokenRequest request)
        {
            // On the game thread: the command sets belong to the world, and the token is checked inside the same hop.
            return Mutate(request.Token, AdminRole.Creator, actor => BuildCommandCatalogue());
        }

        private ListCommandsReply BuildCommandCatalogue()
        {
            var reply = new ListCommandsReply();
            List<ICommand> commands = _commands().Where(c => c != null).Distinct().ToList();

            reply.Sources.Add(new CommandSourceGroup { Source = "core", Label = "Built into the game", State = BehaviorSourceState.Available });
            var groups = new Dictionary<string, CommandSourceGroup> { ["core"] = reply.Sources[0] };

            IReadOnlyList<ModuleStatus> statuses = _modules == null ? null : _modules.GetStatuses();
            foreach (ModuleStatus status in (statuses ?? new ModuleStatus[0]).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                string source = "module:" + status.Name;
                var group = new CommandSourceGroup { Source = source, Label = Cap(status.Name, 64), State = ModuleSourceState(status) };
                groups[source] = group;
                reply.Sources.Add(group);
            }

            // A command whose module the supervisor does not list is still shown, under that module's name, rather than lost.
            foreach (IGrouping<string, ICommand> orphan in commands.Where(c => !string.IsNullOrEmpty(c.Module) && !groups.ContainsKey("module:" + c.Module)).GroupBy(c => c.Module).OrderBy(g => g.Key, StringComparer.Ordinal).ToList())
            {
                var group = new CommandSourceGroup { Source = "module:" + orphan.Key, Label = Cap(orphan.Key, 64), State = BehaviorSourceState.Unspecified };
                groups[group.Source] = group;
                reply.Sources.Add(group);
            }

            foreach (ICommand command in commands)
            {
                string source = string.IsNullOrEmpty(command.Module) ? "core" : "module:" + command.Module;
                groups[source].Commands.Add(new CommandEntry
                {
                    Category = ToKind(command.CommandCategory),
                    HelpText = Cap(command.HelpText, MaxCommandHelpLength),
                    SourceFile = SourcePaths.IsSafeRelative(command.SourceFile) ? command.SourceFile : string.Empty,
                    Keywords = { (command.CommandKeywords ?? new string[0]).Where(k => !string.IsNullOrEmpty(k)).Select(k => Cap(k, 64)) }
                });
            }
            foreach (CommandSourceGroup group in reply.Sources)
            {
                var sorted = group.Commands.OrderBy(c => c.Keywords.FirstOrDefault() ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Keywords.FirstOrDefault() ?? string.Empty, StringComparer.Ordinal).ToList();
                group.Commands.Clear();
                group.Commands.AddRange(sorted);
            }
            return reply;
        }

        private static CommandCategoryKind ToKind(CommandCategories category)
        {
            switch (category)
            {
                case CommandCategories.Learned: return CommandCategoryKind.Learned;
                case CommandCategories.Creator: return CommandCategoryKind.Creator;
                case CommandCategories.Admin: return CommandCategoryKind.Admin;
                default: return CommandCategoryKind.Default;
            }
        }
    }
}
