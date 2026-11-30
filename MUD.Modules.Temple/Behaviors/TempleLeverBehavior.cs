using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Temple
{
    /// <summary>
    /// TempleLeverRoom, hook command.entered, on the room that holds the lever (D14: Features are inert, so the lever is room level).
    /// Config { "verb": "pull", "noun": "lever", "group": "main", "traps": ["temple.corridor_2", ...], "rearm_after_s": 600 }.
    /// A line that is not "verb noun" is answered Allow, not handled, and core goes on as if the module were not there.
    /// "verb noun" is taken (handled flag, D63): the first pull disarms every trap named in Config.traps; later pulls before the rearm get
    /// "The lever will not budge." A pulled lever is in the state document "levers", its traps in "traps" (see TempleState); the component
    /// temple.lever { pulled } shows it on the lever room. Two players pulling together race as for the trap (D62): the second finds it pulled.
    /// </summary>
    internal sealed class TempleLeverBehavior : ModuleBehavior
    {
        public const string TypeName = "TempleLeverRoom";
        public const string RefusedMessage = "The lever will not budge.";
        public const string PulledMessage = "You haul the lever. Somewhere deep in the stone, gears grind.";

        private readonly TempleState _state;

        public TempleLeverBehavior(TempleState state) : base()
        {
            _state = state;
        }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "command.entered" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Temple lever", "A lever in the room that disarms a list of traps until they rearm.")
                    .Describe("A player who types the verb and noun (default: pull lever) in this room disarms every trap room named in the list. "
                        + "Later pulls before the rearm are answered that the lever will not budge. Any other line is passed on as if the module were not there.")
                    .Hook("command.entered", required: true, note: "Takes only the line verb noun.")
                    .AppliesTo("room")
                    .Text("verb", "The word that pulls the lever.", defaultValue: "pull")
                    .Text("noun", "The name of the lever, typed after the verb.", defaultValue: "lever")
                    .Text("group", "Name of the group, shown in the component temple.lever.", defaultValue: "")
                    .TextList("traps", "Keys of the trap rooms the lever disarms.")
                    .Integer("rearm_after_s", "Seconds until the lever and the traps are ready again.", defaultValue: 600, min: 1, max: 604800)
                    .Example("{\"verb\":\"pull\",\"noun\":\"lever\",\"group\":\"main\",\"traps\":[\"temple.corridor_2\"],\"rearm_after_s\":600}")
                    .WithNotes("The lever is room level, so attach it to the room that holds it. The traps keep their own rearm time if it is later.");
            }
        }

        // A typed line offered to the room's lever (D63). Only "verb noun" is taken; any other line is not handled and goes on.
        public override async Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            if (!call.IsBefore || !context.IsGranted("state") || !context.IsGranted("timer.schedule")) { return BehaviorResult.Allow(); }

            string verb = (Payloads.GetText(call.Config, "verb") ?? "pull").Trim();
            string noun = (Payloads.GetText(call.Config, "noun") ?? "lever").Trim();
            string[] words = (Payloads.GetText(call.Payload, "line") ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 2 || !string.Equals(words[0], verb, StringComparison.OrdinalIgnoreCase) || !string.Equals(words[1], noun, StringComparison.OrdinalIgnoreCase))
            {
                return BehaviorResult.Allow();
            }

            PartySnapshot actor = call.Party("actor");
            PartySnapshot room = call.Party("room");
            if (actor == null || room == null) { return BehaviorResult.Allow(); }

            // The race (D62): the second puller finds the lever already pulled.
            if (_state.Levers.ContainsKey(room.EntityId))
            {
                return BehaviorResult.AllowAndHandled().WithEmitted(ModuleEvents.Message(actor.EntityId, RefusedMessage, ModuleEvents.System));
            }

            string group = Payloads.GetText(call.Config, "group") ?? string.Empty;
            int rearmSeconds = (int)Payloads.GetNumber(call.Config, "rearm_after_s", _state.DefaultRearmSeconds);
            long rearmAt = _state.Now + Math.Max(1, rearmSeconds) * 1000L;
            List<string> trapRooms = TextList(call.Config, "traps");

            var previousTraps = new Dictionary<string, Spent>(_state.Traps, StringComparer.Ordinal);
            _state.Levers[room.EntityId] = new Spent { Group = group, RearmAt = rearmAt };
            foreach (string trapRoom in trapRooms)
            {
                Spent existing;
                long later = _state.Traps.TryGetValue(trapRoom, out existing) ? Math.Max(existing.RearmAt, rearmAt) : rearmAt;
                _state.Traps[trapRoom] = new Spent { Group = group, RearmAt = later };
            }

            if (!await TempleState.SaveAsync(context, TempleState.LeversKey, _state.Levers) || !await TempleState.SaveAsync(context, TempleState.TrapsKey, _state.Traps))
            {
                _state.Levers.Remove(room.EntityId);
                _state.Traps.Clear();
                foreach (KeyValuePair<string, Spent> entry in previousTraps) { _state.Traps[entry.Key] = entry.Value; }
                return BehaviorResult.Allow();
            }

            await TempleState.ScheduleAsync(context, TempleState.LeverTimerPrefix + room.EntityId, rearmAt, room.EntityId);
            var emitted = new List<EventRecord>
            {
                ModuleEvents.SetComponent(room.EntityId, TempleState.LeverComponent, TempleState.LeverData(true)),
                ModuleEvents.Message(actor.EntityId, PulledMessage, ModuleEvents.System),
                ModuleEvents.Message(room.EntityId, NameOf(actor) + " pulls a lever. Gears grind in the walls.", ModuleEvents.Room)
            };
            foreach (string trapRoom in trapRooms)
            {
                await TempleState.ScheduleAsync(context, TempleState.TrapTimerPrefix + trapRoom, _state.Traps[trapRoom].RearmAt, trapRoom);
                emitted.Add(ModuleEvents.SetComponent(trapRoom, TempleState.TrapComponent, TempleState.TrapData(false, group)));
            }
            context.Log("Lever at " + room.EntityId + " pulled by " + actor.EntityId + "; " + trapRooms.Count + " trap(s) disarmed for " + rearmSeconds + " s.");
            return BehaviorResult.AllowAndHandled().WithEmitted(emitted.ToArray());
        }

        private static string NameOf(PartySnapshot party)
        {
            string name = party.Components == null ? null : Payloads.GetText(party.Components, "shortDescription");
            return string.IsNullOrEmpty(name) ? "Someone" : name;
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
