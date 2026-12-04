using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.ThievesGuild
{
    /// <summary>
    /// hide, a command of the category Learned (MODULES 5.4). A living can use it only when "hide" is in its known commands (taught by the teach
    /// command); the module checks nothing about the actor, and the guild string on the living gates nothing. A line that is exactly the verb (any
    /// case) is taken: the actor is told they slip into the shadows and living.conceal is emitted for the actor named by the delivery. Any other line,
    /// including the verb with more words, is not taken. Concealing is idempotent in core, so a living that is already hidden gets the same answer.
    /// The module keeps no state and does not reveal: core ends hiding when the living moves or talks (specs/STEALTH.md).
    /// </summary>
    internal sealed class HideCommand : ModuleCommand
    {
        public const string Verb = "hide";
        public const string ConcealCapability = "emit:living.conceal";
        public const string HiddenMessage = "You slip into the shadows.";

        public override IReadOnlyList<string> Keywords { get { return new[] { Verb }; } }

        public override string HelpText
        {
            get { return "Slip into the shadows. Others in the room no longer see you until you move or speak.\r\n \r\nSyntax: hide"; }
        }

        public override string[] ParseCommand(string line)
        {
            string[] words = (line ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 1 || !string.Equals(words[0], Verb, StringComparison.OrdinalIgnoreCase)) { return null; }
            return new string[0];
        }

        public override Task<BehaviorResult> DoCommandAsync(BehaviorCall call, string[] arguments, ModuleContext context)
        {
            PartySnapshot actor = call.Party("actor");
            if (actor == null || !context.IsGranted(ConcealCapability)) { return Task.FromResult(BehaviorResult.Allow()); }

            return Task.FromResult(BehaviorResult.AllowAndHandled(HiddenMessage).WithEmitted(ModuleEvents.ConcealLiving(actor.EntityId)));
        }
    }
}
