using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Hello
{
    /// <summary>
    /// HelloGreeter, hook living.enter, attached to a room (or a player) by a builder. Config { "greeting": "Hello" }.
    /// Before phase: always Allow (a greeter never stops a move). After phase: greets the mover by name with a message and counts the move.
    /// The count is the state of this behavior: it is kept in the module state document "moves" ({ "count": n }) and read again by the module's
    /// OnStart, so it survives a restart of the module (D12, D13). The module reads and restores it through MoveCount.
    /// </summary>
    internal sealed class HelloGreeterBehavior : ModuleBehavior
    {
        public const string TypeName = "HelloGreeter";
        public const string StateKey = "moves";

        private readonly MoveCount _moves;

        public HelloGreeterBehavior(MoveCount moves) : base()
        {
            _moves = moves;
        }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "living.enter" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Hello greeter", "Greets whoever enters the room and counts the moves.")
                    .Describe("A demonstration behavior: it never stops a move. After a living has entered it greets them by name and counts the move. "
                        + "The count survives a restart of the module.")
                    .Hook("living.enter", required: true, note: "Greets after the move into the room.")
                    .AppliesTo("room", "living")
                    .Text("greeting", "The word that starts the greeting.", defaultValue: "Hello")
                    .Example("{\"greeting\":\"Hello\"}")
                    .WithNotes("Only a demonstration of the module SDK.");
            }
        }

        public override async Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            if (call.IsBefore) { return BehaviorResult.Allow(); }

            PartySnapshot mover = call.Party("mover");
            if (mover == null) { return BehaviorResult.Allow(); }

            long count = _moves.Increment();

            string greeting = Payloads.GetText(call.Config, "greeting") ?? "Hello";
            string name = Payloads.GetText(mover.Components, "shortDescription") ?? "traveller";
            if (context.IsGranted("emit:message.send"))
            {
                await context.SendMessageAsync(mover.EntityId, greeting + ", " + name + ". That is move " + count + " I have seen.", ModuleEvents.System);
            }
            if (context.IsGranted("state"))
            {
                try { await context.SetStateAsync(StateKey, Payloads.Map(("count", count))); }
                catch (ModuleCallException ex) { context.Log("The move count was not saved: " + ex.Message); }
            }
            return BehaviorResult.Allow();
        }
    }

    /// <summary>The moves HelloGreeter has counted since the state document began. Shared by the behavior (counts) and the module (restores, reports).</summary>
    internal sealed class MoveCount
    {
        private long _value;

        public long Value { get { return Interlocked.Read(ref _value); } }

        public long Increment() { return Interlocked.Increment(ref _value); }

        public void Restore(long value) { _value = value; }
    }
}
