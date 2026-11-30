using System;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Modules.Sdk;

namespace MUD.Modules.Hello
{
    /// <summary>
    /// The trivial module (card P4-5): it shows every part of the SDK and has no game meaning beyond that.
    /// This class is the wiring: the module name, the capabilities, the registration of its one behavior (Behaviors/HelloGreeterBehavior.cs),
    /// and the module's own start and timer.
    ///
    ///   Behavior type  HelloGreeter, hook living.enter, attached to a room (or a player) by a builder.
    ///   Before phase   always Allow (a greeter never stops a move).
    ///   After phase    greets the mover by name with a message and counts the move.
    ///   State          the count is kept in the module state document "moves" ({ "count": n }) and read again in OnStart,
    ///                  so it survives a restart of the module (D12, D13).
    ///   Timer          a repeating "hello-tick" timer re-reports the count to the module log every minute (D74: recreated on every start).
    ///
    /// The card suggested a greeting on login. Core fires no event when a player logs in (World.AddPlayer enters the room directly,
    /// without an entity.move), and adding one is not part of this card, so the greeting goes with the move into a room that has the entry.
    ///
    /// Capabilities requested (the owner grants them in module-grants.yaml): emit:message.send, state, timer.schedule.
    /// The module still works with a partial grant: a refused message or state write is logged and skipped.
    /// </summary>
    public sealed class HelloModule
    {
        public const string ModuleName = "hello";
        public const string BehaviorType = HelloGreeterBehavior.TypeName;
        public const string StateKey = HelloGreeterBehavior.StateKey;
        public const string TimerId = "hello-tick";

        private readonly TimeSpan _reportInterval;
        private readonly MoveCount _moves = new MoveCount();

        public HelloModule(TimeSpan? reportInterval = null)
        {
            _reportInterval = reportInterval ?? TimeSpan.FromMinutes(1);
        }

        /// <summary>The moves counted since the state document began (restored in OnStart).</summary>
        public long Moves { get { return _moves.Value; } }

        public static ModuleDefinition Define(HelloModule instance = null)
        {
            HelloModule module = instance ?? new HelloModule();
            return ModuleDefinition.Create(ModuleName, "1.0.0")
                .Request("emit:message.send", "state", "timer.schedule")
                .Behavior(new HelloGreeterBehavior(module._moves))
                .Start(module.OnStartAsync)
                .Timer(module.OnTimerAsync);
        }

        private async Task OnStartAsync(ModuleContext context)
        {
            if (context.IsGranted("state"))
            {
                Struct document = await context.GetStateAsync(StateKey);
                _moves.Restore((long)Payloads.GetNumber(document, "count", 0));
                context.Log("Restored " + Moves + " counted moves.");
            }
            if (context.IsGranted("timer.schedule"))
            {
                await context.ScheduleTimerAsync(TimerId, _reportInterval);
            }
        }

        private async Task OnTimerAsync(TimerFired fired, ModuleContext context)
        {
            context.Log("Hello has counted " + Moves + " moves.");
            if (context.IsGranted("timer.schedule")) { await context.ScheduleTimerAsync(TimerId, _reportInterval); }
        }
    }
}
