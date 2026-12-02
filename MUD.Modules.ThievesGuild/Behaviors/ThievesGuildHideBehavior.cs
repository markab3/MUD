using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.ThievesGuild
{
    /// <summary>
    /// ThievesGuildHide, hook command.entered, attached to a player (or NPC). Membership is two things: the living's guild is "Thieves Guild"
    /// (core sends it in the actor's snapshot as components.guild, compared ignoring case) and the living carries this entry, which is how core
    /// delivers the typed line to the module at all. An actor whose guild is anything else, or missing, is answered Allow, not handled.
    /// Config { "verb": "hide" }. A line that is exactly the verb is taken (handled flag, D63): the actor is told they slip into the shadows and
    /// living.conceal is emitted for the actor named by the event. Any other line, including the verb with more words, is answered Allow, not handled.
    /// Concealing is idempotent in core, so a living that is already hidden gets the same answer. The module keeps no state and does not reveal:
    /// core ends hiding when the living moves or talks (specs/STEALTH.md).
    /// </summary>
    internal sealed class ThievesGuildHideBehavior : ModuleBehavior
    {
        public const string TypeName = "ThievesGuildHide";
        public const string ConcealCapability = "emit:living.conceal";
        public const string DefaultVerb = "hide";
        public const string HiddenMessage = "You slip into the shadows.";
        public const string GuildName = "Thieves Guild";

        public ThievesGuildHideBehavior() : base() { }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "command.entered" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Thieves guild hide", "Lets a guild member hide with the command hide.")
                    .Describe("A member of the Thieves Guild (a player whose guild is \"Thieves Guild\" and who carries this entry). When a member types the verb (default: hide) alone, they go into the hidden state: "
                        + "others in the room no longer see them. Any other line, including the verb with more words, is passed on as if the module were not there.")
                    .Hook("command.entered", required: true, note: "Takes only the line that is exactly the verb.")
                    .AppliesTo("living")
                    .Text("verb", "The word that hides the member.", defaultValue: DefaultVerb)
                    .Example("{\"verb\":\"hide\"}")
                    .WithNotes("Membership is two steps: set the player's guild to Thieves Guild (website, player edit page) and add this entry with the creator behavior command. "
                        + "Without the guild the entry does nothing; without the entry the line never reaches the module. "
                        + "Core reveals the hidden player when they move or talk; the module does not. Typing hide while hidden does the same again.");
            }
        }

        public override Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            if (!call.IsBefore || !context.IsGranted(ConcealCapability)) { return Task.FromResult(BehaviorResult.Allow()); }

            string verb = (Payloads.GetText(call.Config, "verb") ?? DefaultVerb).Trim();
            string[] words = (Payloads.GetText(call.Payload, "line") ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 1 || !string.Equals(words[0], verb, StringComparison.OrdinalIgnoreCase)) { return Task.FromResult(BehaviorResult.Allow()); }

            PartySnapshot actor = call.Party("actor");
            if (actor == null || !string.Equals(Payloads.GetText(actor.Components, "guild"), GuildName, StringComparison.OrdinalIgnoreCase)) { return Task.FromResult(BehaviorResult.Allow()); }

            return Task.FromResult(BehaviorResult.AllowAndHandled(HiddenMessage).WithEmitted(ModuleEvents.ConcealLiving(actor.EntityId)));
        }
    }
}
