using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Desert
{
    /// <summary>
    /// DesertStormExposure, hook living.enter, After phase, attached to rooms. Config { "blind_s": 30 }. A living who arrives in the storm's room is scoured:
    /// a message, the component desert.sand_blind { until, storm_id } on the living, and a timer (set here, handled by DesertModule) that removes the component again.
    /// The scoured livings are kept in the state document "blind" { "&lt;living id&gt;": until } (see DesertState).
    /// </summary>
    internal sealed class DesertStormExposureBehavior : ModuleBehavior
    {
        public const string TypeName = "DesertStormExposure";
        public const string SandBlindComponent = "desert.sand_blind";

        private readonly DesertState _state;
        private readonly DesertSettings _settings;

        public DesertStormExposureBehavior(DesertState state, DesertSettings settings) : base()
        {
            _state = state;
            _settings = settings;
        }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "living.enter" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Desert storm exposure", "Scours a living who walks into the room while the storm is there.")
                    .Describe("When a living arrives in a room that holds the storm it is told that stinging sand scours its face, gets the component desert.sand_blind "
                        + "and loses it again after the blind time.")
                    .Hook("living.enter", required: true, note: "Checked after the move into the room.")
                    .AppliesTo("room")
                    .Integer("blind_s", "Seconds the living stays sand-blinded. Default: the module setting blindSeconds.", defaultValue: 30, min: 1, max: 3600)
                    .Example("{\"blind_s\":30}")
                    .WithNotes("Nothing happens in a room without a storm. Flavor only: when the module is down nobody is scoured.");
            }
        }

        // A living arrives in a room carrying the entry (D54). After phase only; the Before phase has nothing to say.
        public override async Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            if (call.IsBefore || !context.IsGranted("state") || !context.IsGranted("timer.schedule")) { return BehaviorResult.Allow(); }

            PartySnapshot mover = call.Party("mover");
            PartySnapshot destination = call.Party("to");
            if (mover == null || destination == null) { return BehaviorResult.Allow(); }

            Storm storm = _state.Storms.Values.FirstOrDefault(each => each.Room == destination.EntityId);
            if (storm == null) { return BehaviorResult.Allow(); }

            int blindSeconds = (int)Payloads.GetNumber(call.Config, "blind_s", _settings.BlindSeconds);
            long until = _state.Now + Math.Max(1, blindSeconds) * 1000L;
            long previous;
            bool had = _state.Blind.TryGetValue(mover.EntityId, out previous);
            _state.Blind[mover.EntityId] = until;
            if (!await _state.SaveBlindAsync(context))
            {
                if (had) { _state.Blind[mover.EntityId] = previous; } else { _state.Blind.Remove(mover.EntityId); }
                return BehaviorResult.Allow();
            }

            await DesertState.ScheduleAsync(context, DesertState.BlindTimerId(mover.EntityId), until, Payloads.Map(("living", mover.EntityId)));
            return BehaviorResult.Allow().WithEmitted(
                ModuleEvents.Message(mover.EntityId, "Stinging sand scours your face.", ModuleEvents.Combat),
                ModuleEvents.SetComponent(mover.EntityId, SandBlindComponent, Payloads.Map(("until", until), ("storm_id", storm.Id))));
        }
    }
}
