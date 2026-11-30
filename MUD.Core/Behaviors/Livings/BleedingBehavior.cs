using System.Collections.Generic;
using MUD.Core.Behaviors.Catalogue;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Core.Behaviors;

namespace MUD.Core.Behaviors.Livings
{
    // The code behind the heartbeat entry (status, Bleeding): the first real behavior resolved through the in-process
    // (Module, Type) dictionary. It acts on livings only; an entry on anything else does nothing.
    public sealed class BleedingBehavior : IEventHandler
    {
        // The catalogue entry of this behavior; SourceFile is this file, captured at build time (MUD.Contracts.SourcePaths).
        public static BehaviorInfo Info()
        {
            return new BehaviorInfo
            {
                Module = BleedingStatus.Module,
                Type = BleedingStatus.Type,
                Title = "Bleeding",
                Summary = "Counts down a living's bleeding and ends it.",
                Description = "Each heartbeat the living is told that it keeps bleeding and the remaining duration of the component status.bleeding goes down by one. "
                    + "When it reaches zero the component and this entry are removed and the living is told that the flow of blood stops.\n"
                    + "The game attaches this entry itself when a living starts bleeding, together with the component. It has no settings.",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = BehaviorHooks.Heartbeat, Required = true, Note = "Counts the duration down once per heartbeat." } },
                AppliesTo = new List<string> { BehaviorKinds.Living },
                Config = new List<BehaviorConfigField>(),
                ExampleJson = "{}",
                Notes = "Reads and writes the component status.bleeding (field duration). An entry added by hand without that component removes itself on the next heartbeat.",
                SourceFile = MUD.Contracts.SourcePaths.Capture(),
            };
        }

        public void Handle(EventDelivery delivery)
        {
            var living = delivery.Party.Entity as Living;
            if (living != null) { BleedingStatus.OnHeartbeat(living); }
        }
    }
}
