using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Temple
{
    /// <summary>
    /// DesertTempleTrap, hook living.enter, Before phase, on the trapped room.
    /// Config { "pit_room": "temple.pit", "group": "main", "actor_msg": "The floor gives way!", "room_msg": "vanishes through the floor!", "rearm_after_s": 600 }.
    /// An armed trap answers Deny with actor_msg and emits a redirect (D6): a new entity.move of the walker to the pit room (reason "trap"),
    /// the component temple.trap { armed: false, group, fired_by } on the room, and a message to the room being left.
    ///
    /// The two-player race (G6, D62): a module is one process and the SDK hands it one delivery at a time. The trap marks itself spent in memory
    /// BEFORE the first await, so the second player who entered at the same moment finds it spent, is answered Allow and walks in safely.
    /// No core-side precondition is involved. A spent trap is in the state document "traps" (see TempleState) until its rearm timer fires.
    /// </summary>
    internal sealed class TempleTrapBehavior : ModuleBehavior
    {
        public const string TypeName = "DesertTempleTrap";
        public const string Reason = "trap";
        public const string DefaultActorMessage = "The floor gives way!";
        public const string DefaultRoomMessage = "vanishes through the floor!";

        private readonly TempleState _state;

        public TempleTrapBehavior(TempleState state) : base()
        {
            _state = state;
        }

        public override string Type { get { return TypeName; } }

        public override IReadOnlyList<string> Hooks { get { return new[] { "living.enter" }; } }

        public override BehaviorMetadata Metadata
        {
            get
            {
                return BehaviorMetadata.For("Temple trap", "A trapped room that drops a walker into a pit until it rearms.")
                    .Describe("An armed trap stops the walker who enters, tells them the floor gives way, and moves them to the pit room. "
                        + "The trap then stays spent until it rearms. A lever (TempleLeverRoom) of the same group can disarm it.")
                    .Hook("living.enter", required: true, note: "Checked before the move into the room (it can deny it).")
                    .AppliesTo("room")
                    .Text("pit_room", "The key of the room the walker falls to. Must not be this room.", required: true)
                    .Text("group", "Name of the trap group, shown in the component temple.trap.", defaultValue: "")
                    .Text("actor_msg", "Shown to the walker.", defaultValue: "The floor gives way!")
                    .Text("room_msg", "Told to the room being left, after the walker's name.", defaultValue: "vanishes through the floor!")
                    .Integer("rearm_after_s", "Seconds until the trap is armed again.", defaultValue: 600, min: 1, max: 604800)
                    .Example("{\"pit_room\":\"temple.pit\",\"group\":\"main\",\"actor_msg\":\"The floor gives way!\",\"room_msg\":\"vanishes through the floor!\",\"rearm_after_s\":600}")
                    .WithNotes("Without a usable pit_room the trap does nothing. Flavor only: when the module is down nothing is blocked.");
            }
        }

        // Before a living enters a room that carries the entry (D54). Deny plus a new entity.move is the redirect of D6.
        public override async Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context)
        {
            if (!call.IsBefore || !context.IsGranted("state") || !context.IsGranted("timer.schedule")) { return BehaviorResult.Allow(); }

            PartySnapshot mover = call.Party("mover");
            PartySnapshot room = call.Party("to");
            if (mover == null || room == null) { return BehaviorResult.Allow(); }
            if (Payloads.GetText(call.Payload, "reason") == Reason) { return BehaviorResult.Allow(); } // never trap the fall itself

            string pitRoom = Payloads.GetText(call.Config, "pit_room");
            if (string.IsNullOrEmpty(pitRoom) || pitRoom == room.EntityId)
            {
                context.Log("The trap at " + room.EntityId + " has no usable pit_room in its config; it does nothing.");
                return BehaviorResult.Allow();
            }

            // The race (G6, D62): spent in memory before the first await, so the second walker sees the first one's result.
            if (_state.Traps.ContainsKey(room.EntityId)) { return BehaviorResult.Allow(); }
            string group = Payloads.GetText(call.Config, "group") ?? string.Empty;
            int rearmSeconds = (int)Payloads.GetNumber(call.Config, "rearm_after_s", _state.DefaultRearmSeconds);
            long rearmAt = _state.Now + Math.Max(1, rearmSeconds) * 1000L;
            _state.Traps[room.EntityId] = new Spent { Group = group, RearmAt = rearmAt };

            if (!await TempleState.SaveAsync(context, TempleState.TrapsKey, _state.Traps))
            {
                _state.Traps.Remove(room.EntityId); // not saved: the trap does not spring (fail open)
                return BehaviorResult.Allow();
            }
            await TempleState.ScheduleAsync(context, TempleState.TrapTimerPrefix + room.EntityId, rearmAt, room.EntityId);

            PartySnapshot from = call.Party("from");
            string fromRoom = from != null ? from.EntityId : Payloads.GetText(call.Payload, "from");
            string roomMessage = Payloads.GetText(call.Config, "room_msg") ?? DefaultRoomMessage;
            var emitted = new List<EventRecord>();
            if (!string.IsNullOrEmpty(fromRoom)) { emitted.Add(ModuleEvents.Message(fromRoom, NameOf(mover) + " " + roomMessage, ModuleEvents.Room)); }
            emitted.Add(ModuleEvents.SetComponent(room.EntityId, TempleState.TrapComponent, TempleState.TrapData(false, group, mover.EntityId)));
            emitted.Add(ModuleEvents.MoveEntity(mover.EntityId, pitRoom, Reason));
            context.Log("Trap at " + room.EntityId + " sprung by " + mover.EntityId + "; rearms in " + rearmSeconds + " s.");
            return BehaviorResult.Deny(Payloads.GetText(call.Config, "actor_msg") ?? DefaultActorMessage).WithEmitted(emitted.ToArray());
        }

        private static string NameOf(PartySnapshot party)
        {
            string name = party.Components == null ? null : Payloads.GetText(party.Components, "shortDescription");
            return string.IsNullOrEmpty(name) ? "Someone" : name;
        }
    }
}
