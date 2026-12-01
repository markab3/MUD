using System.Threading.Tasks;
using MUD.Modules.Sdk;

namespace MUD.Modules.ThievesGuild
{
    /// <summary>
    /// The thieves guild module (specs/MODULE_THIEVESGUILD.md): one command, hide, for members of the guild.
    /// This class is the wiring: the module name, the one capability it requests, and the registration of its one behavior (Behaviors/).
    ///
    /// Behavior type (a creator attaches it to a player; having it is what makes the player a guild member):
    ///   ThievesGuildHide   Behaviors/ThievesGuildHideBehavior.cs   hook command.entered. The line hide hides the actor.
    ///
    /// Capabilities requested: emit:living.conceal. The module has no state and no timers. It is flavor only: when it is down
    /// or the grant is missing, no line is handled and core answers as if the module were not there (D60, fail open).
    /// </summary>
    public sealed class ThievesGuildModule
    {
        public const string ModuleName = "thievesguild";
        public const string HideType = ThievesGuildHideBehavior.TypeName;
        public const string ConcealCapability = ThievesGuildHideBehavior.ConcealCapability;

        public static ModuleDefinition Define()
        {
            return ModuleDefinition.Create(ModuleName, "1.0.0")
                .Request(ConcealCapability)
                .Behavior(new ThievesGuildHideBehavior())
                .Start(OnStartAsync);
        }

        private static Task OnStartAsync(ModuleContext context)
        {
            if (!context.IsGranted(ConcealCapability))
            {
                context.Log("The thievesguild module needs '" + ConcealCapability + "' in module-grants.yaml; without it the hide command is not handled.");
            }
            return Task.CompletedTask;
        }
    }
}
