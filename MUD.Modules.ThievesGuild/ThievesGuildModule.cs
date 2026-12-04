using System.Threading.Tasks;
using MUD.Modules.Sdk;

namespace MUD.Modules.ThievesGuild
{
    /// <summary>
    /// The thieves guild module (specs/MODULE_THIEVESGUILD.md): one command, hide, of the category Learned.
    /// This class is the wiring: the module name, the one capability it requests, and the registration of its one command (Commands/).
    ///
    ///   hide   Commands/HideCommand.cs   The line hide puts the actor in the hidden state. A living can use it once it has been taught the word.
    ///
    /// Capabilities requested: emit:living.conceal. The module has no state and no timers and provides no behavior types.
    /// </summary>
    public sealed class ThievesGuildModule
    {
        public const string ModuleName = "thievesguild";
        public const string ConcealCapability = HideCommand.ConcealCapability;

        public static ModuleDefinition Define()
        {
            return ModuleDefinition.Create(ModuleName, "1.0.0")
                .Request(ConcealCapability)
                .Command(new HideCommand())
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
