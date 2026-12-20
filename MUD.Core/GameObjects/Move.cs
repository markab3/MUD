using System.Collections.Generic;
using System.Linq;
using MUD.Core.Events;

namespace MUD.Core.GameObjects
{
    // One living moving from its room to another: the Before chain, the re-validation, the commit and the After
    // notifications. Created by Living.MoveToRoom and run once.
    //
    // One entity.move event covers leaving and entering (D4). When the mover, the room being left or the room being
    // entered carries a living.exit or living.enter entry (D54), the move is a Before chain: the mover is parked,
    // every handler is waited for, any Deny vetoes, and the first Deny to arrive gives the message (D6, D7, D15). If
    // all allow, the move is re-validated (still online, still in the room it left, exit still present) and then
    // committed, followed by After notifications. With no entries anywhere the move happens at once, as before.
    public sealed class Move
    {
        internal const string NoLongerPossibleMessage = "Things changed while you waited, so you did not do that.";

        // How a mover's own entries are matched (D54): the mover is a party under BOTH hooks, because it both leaves one
        // room and enters another. The room being left is consulted under living.exit and the room being entered under
        // living.enter. The event stays one entity.move (D4); a Deny from any of them vetoes the whole move (D6).
        private static readonly string[] MoverHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingExit, MUD.Core.Behaviors.BehaviorHooks.LivingEnter };
        private static readonly string[] ExitHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingExit };
        private static readonly string[] EnterHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingEnter };

        private readonly Living _mover;
        private readonly Room _fromRoom;
        private readonly Room _toRoom;
        private readonly string _exitMessage;
        private readonly string _entranceMessage;
        private readonly string _reason;
        private readonly string _viaExitName;
        private readonly EventDispatcher _dispatcher;

        public Move(Living mover, Room toRoom, string exitMessage, string entranceMessage, string reason, string viaExitName)
        {
            _mover = mover;
            _fromRoom = mover.CurrentLocation;
            _toRoom = toRoom;
            _exitMessage = exitMessage;
            _entranceMessage = entranceMessage;
            _reason = reason;
            _viaExitName = viaExitName;
            _dispatcher = mover.World == null ? null : mover.World.Events;
        }

        public void Run()
        {
            bool hooked = _dispatcher != null
                && (EventDispatcher.HasEntry(_mover, MUD.Core.Behaviors.BehaviorHooks.LivingExit)
                    || EventDispatcher.HasEntry(_mover, MUD.Core.Behaviors.BehaviorHooks.LivingEnter)
                    || EventDispatcher.HasEntry(_fromRoom, MUD.Core.Behaviors.BehaviorHooks.LivingExit)
                    || EventDispatcher.HasEntry(_toRoom, MUD.Core.Behaviors.BehaviorHooks.LivingEnter));

            if (!hooked)
            {
                Commit();
                Announce(false);
                return;
            }

            _mover.Parking.Run(onComplete => _dispatcher.BeginBefore(EventNames.EntityMove, Parties(), Payload(), false, onComplete), outcome =>
            {
                switch (outcome.Result)
                {
                    case BeforeResult.Allowed:
                        if (!StillCanMove()) { _mover.ReceiveMessage(NoLongerPossibleMessage); return; }
                        Commit();
                        Announce(true);
                        break;
                    case BeforeResult.Denied:
                        _mover.ReceiveMessage(string.IsNullOrEmpty(outcome.Message) ? "Something stops you." : outcome.Message);
                        break;
                    case BeforeResult.Cancelled:
                        _mover.ReceiveMessage("You stop.");
                        break;
                    default:
                        _mover.ReceiveMessage("Something stops you.");
                        break;
                }
            });
        }

        // The re-validation step before commit (D15, D62): the world may have changed while the chain waited.
        private bool StillCanMove()
        {
            var player = _mover as Player;
            if (player != null && player.ConnectionStatus == PlayerConnectionStatuses.Offline) { return false; }
            if (!ReferenceEquals(_mover.CurrentLocation, _fromRoom)) { return false; }
            if (_viaExitName != null)
            {
                if (_fromRoom == null || _fromRoom.Exits == null) { return false; }
                if (!_fromRoom.AllExits.Any(e => e != null && string.Equals(e.Name, _viaExitName, System.StringComparison.OrdinalIgnoreCase) && e.DestinationId == _toRoom.Id)) { return false; }
            }
            return true;
        }

        private void Commit()
        {
            _mover.Reveal(); // moving ends hiding, before the others hear the leave message (specs/STEALTH.md)
            _mover.InterruptCasting("you moved");
            if (_fromRoom != null)
            {
                _fromRoom.ExitRoom(_mover, _exitMessage);
            }

            _mover.CurrentLocation = _toRoom;
            _mover.CurrentLocationId = _toRoom.Id;

            _toRoom.EnterRoom(_mover, _entranceMessage);
            _mover.ReceiveMessage(_toRoom.Examine(_mover));
        }

        private List<EventParty> Parties()
        {
            var parties = new List<EventParty>(3) { new EventParty("mover", _mover, MoverHooks) };
            if (_fromRoom != null) { parties.Add(new EventParty("from", _fromRoom, ExitHooks)); }
            parties.Add(new EventParty("to", _toRoom, EnterHooks));
            return parties;
        }

        private Dictionary<string, object> Payload()
        {
            return new Dictionary<string, object>
            {
                { "from", _fromRoom == null ? null : _fromRoom.Id },
                { "to", _toRoom.Id },
                { "via_exit", _viaExitName },
                { "reason", _reason }
            };
        }

        // The After phase: notifications to the mover and both rooms. Nothing is built unless a party carries an entry or
        // an observer is listening.
        private void Announce(bool hooked)
        {
            if (_dispatcher == null) { return; }
            if (!hooked && !_dispatcher.WantsChangeEvents) { return; }
            _dispatcher.EmitAfter(EventNames.EntityMove, Parties(), Payload());
        }
    }
}
