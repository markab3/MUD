using System;

namespace MUD.Core.Startup
{
    /// <summary>One named step of the world's start-up (see WorldStartup). Running it runs its action exactly as the action was written; errors are the action's own business.</summary>
    public sealed class StartupStep
    {
        private readonly Action _action;

        public StartupStep(string name, Action action)
        {
            Name = name;
            _action = action;
        }

        public string Name { get; }

        public void Run()
        {
            _action();
        }
    }
}
