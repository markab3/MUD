using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace MUD.Core.Commands
{
    public class CommandSource
    {
        public Dictionary<string, ICommand> Commands;

        public CommandSource()
        {
            Commands = new Dictionary<string, ICommand>();
        }

        public CommandSource(List<ICommand> commands) {
            Commands = new Dictionary<string, ICommand>();
            if (commands != null) {
                foreach (var currentCommand in commands) {
                    AddCommand(currentCommand);
                }
            }
        }

        public CommandSource(Dictionary<string, ICommand> commands)
        {
            Commands = commands;
        }

        public CommandSource GetSubset(string[] subset)
        {
            if (subset == null || subset.Length == 0) { return new CommandSource(); }
            return new CommandSource(new Dictionary<string, ICommand>(Commands.Where(c => subset.Contains(c.Key))));
        }

        // The keywords of the commands of the category Learned: the words a living can be taught.
        public IEnumerable<string> LearnedKeywords()
        {
            return Commands.Where(c => c.Value.CommandCategory == CommandCategories.Learned).Select(c => c.Key);
        }

        public ICommand GetCommand(string commandKeyword)
        {
            return Commands[commandKeyword];
        }

        public ICommand GetCommandFromInput(string input)
        {
            foreach (var currentPair in Commands)
            {
                if (input.ToLower().StartsWith(currentPair.Key.ToLower() + " ") || input.ToLower() == currentPair.Key.ToLower())
                {
                    return currentPair.Value;
                }
            }
            return null;
        }

        public bool AddCommand(ICommand command)
        {
            var result = true;

            foreach (var currentKeyword in command.CommandKeywords)
            {
                if (Commands.TryAdd(currentKeyword, command)) { result = false; }
            }
            return result;
        }

        public void LoadCommandsFromAssembly(Assembly assemblyToLoad)
        {
            var commandTypes = assemblyToLoad.DefinedTypes.Where(t => t.ImplementedInterfaces.Any(i => i == typeof(ICommand)));
            foreach (TypeInfo currentType in commandTypes)
            {
                // Skip AnonymousCommand, ModuleCommandProxy and WandCommand. None is a command without being instantiated and given its delegates, its module or its wand.
                if (currentType.Name == "AnonymousCommand" || currentType.Name == "ModuleCommandProxy" || currentType.Name == "WandCommand") { continue; }
                ICommand newCommand = (ICommand)Activator.CreateInstance(currentType);
                AddCommand(newCommand);
            }
        }
    }
}