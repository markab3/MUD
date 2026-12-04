using System;
using System.Linq;
using System.Reflection;
using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    public interface ICommand
    {
        string[] CommandKeywords { get; }

        CommandCategories CommandCategory { get; }

        string HelpText { get; }

        // The file that declares the command, relative to the repository root (MUD.Contracts.SourcePaths.Capture()). Empty when the command does not say.
        string SourceFile { get => string.Empty; }

        // The module that provides the command; empty for a command built into core. The commands page groups by it.
        string Module { get => string.Empty; }

        object[] ParseCommand(Living commandIssuer, string input);

        void DoCommand(Living commandIssuer, object[] commandArgs);
    }
}