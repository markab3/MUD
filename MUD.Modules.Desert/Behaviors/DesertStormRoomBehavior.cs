using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Desert
{
    /// <summary>
    /// DesertStormRoom, hook heartbeat, attached to the exterior desert rooms a storm may drift through. Config { "next": ["room id", ...], "step_s": 10 }.
    /// When the storm is in this room and its step is due, the storm moves to the next room of the list. The list is authored adjacency: the module
    /// cannot see exits. A heartbeat on a room without the storm does nothing (D56). The module spawns the storms itself (see DesertModule).
    /// </summary>
    internal sealed class DesertStormRoomBehavior : ModuleBehavior
    {
        public const string TypeName = "DesertStormRoom";

        private readonly DesertState _state;
        private readonly DesertSettings _settings;

        public DesertStormRoomBehavior(DesertState state, DesertSettings settings) : base()
        {
            _state = state;
            _settings = settings;
        }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "heartbeat" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Desert storm room", "Moves a sandstorm on from this room to the next room of a list.")
                    .Describe("Attach it to the exterior desert rooms a storm may drift through. When the storm is in this room and its step is due, "
                        + "the storm moves to the next room of the list. The list is authored adjacency: the module cannot see exits.\nThe module spawns the storms itself; this entry only lets one pass through the room.")
                    .Hook("heartbeat", required: true, note: "Checks whether the storm in this room is due to move.")
                    .AppliesTo("room")
                    .TextList("next", "Room keys the storm moves to, in order (adjacent rooms).")
                    .Integer("step_s", "Seconds the storm stays before it moves on. Default: the module setting stepSeconds.", defaultValue: 10, min: 1, max: 3600)
                    .Example("{\"next\":[\"desert.dune_4\",\"desert.dune_5\"],\"step_s\":10}")
                    .WithNotes("Without a next list the storm stays in the room. Works together with DesertStormExposure on the same rooms.");
            }
        }

        // Heartbeat on a room that carries the entry (D56). Moves the storm on when its step is due; a room without the storm does nothing.
        public override async Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            PartySnapshot self = call.Party("self");
            if (self == null || _state.Storms.Count == 0 || !context.IsGranted("state")) { return BehaviorResult.Allow(); }

            Storm storm = _state.Storms.Values.FirstOrDefault(each => each.Room == self.EntityId);
            long now = _state.Now;
            if (storm == null || now < storm.StepAt) { return BehaviorResult.Allow(); }

            int stepSeconds = (int)Payloads.GetNumber(call.Config, "step_s", _settings.StepSeconds);
            List<string> next = TextList(call.Config, "next");
            string previousRoom = storm.Room;
            int previousSteps = storm.Steps;
            long previousStepAt = storm.StepAt;

            storm.Steps++;
            storm.StepAt = now + Math.Max(1, stepSeconds) * 1000L;
            if (next.Count > 0) { storm.Room = next[(storm.Steps - 1) % next.Count]; }
            bool moved = storm.Room != previousRoom;

            if (storm.Steps >= _settings.MaxSteps)
            {
                // The storm has drifted as far as it may: it ends here and now; its end timer later finds nothing to do.
                _state.Storms.Remove(storm.Id);
                if (!await _state.SaveStormsAsync(context)) { _state.Storms[storm.Id] = storm; storm.Room = previousRoom; storm.Steps = previousSteps; storm.StepAt = previousStepAt; return BehaviorResult.Allow(); }
                Storm ended = new Storm { Id = storm.Id, Room = previousRoom };
                await ended.RemoveVisibleAsync(context);
                await context.SendMessageAsync(previousRoom, "The sandstorm dies away.", ModuleEvents.Room);
                return BehaviorResult.Allow();
            }

            if (!await _state.SaveStormsAsync(context))
            {
                storm.Room = previousRoom; storm.Steps = previousSteps; storm.StepAt = previousStepAt;
                return BehaviorResult.Allow();
            }

            var emitted = new List<EventRecord>();
            if (moved)
            {
                emitted.Add(ModuleEvents.RemoveComponent(previousRoom, Storm.Component));
                emitted.Add(ModuleEvents.RemoveFeature(previousRoom, Storm.FeatureText));
                emitted.Add(ModuleEvents.Message(previousRoom, "The storm moves on.", ModuleEvents.Room));
                emitted.AddRange(storm.VisibleEvents());
                emitted.Add(ModuleEvents.Message(storm.Room, "A sandstorm rolls in.", ModuleEvents.Room));
            }
            else
            {
                emitted.Add(ModuleEvents.SetComponent(storm.Room, Storm.Component, storm.ComponentData()));
            }
            return BehaviorResult.Allow().WithEmitted(emitted.ToArray());
        }

        private static List<string> TextList(Struct map, string key)
        {
            var result = new List<string>();
            Value value;
            if (map != null && map.Fields.TryGetValue(key, out value) && value.KindCase == Value.KindOneofCase.ListValue)
            {
                foreach (Value item in value.ListValue.Values)
                {
                    if (item.KindCase == Value.KindOneofCase.StringValue && item.StringValue.Length > 0) { result.Add(item.StringValue); }
                }
            }
            return result;
        }
    }
}
