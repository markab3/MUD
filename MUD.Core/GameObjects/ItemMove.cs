using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core.Events;

namespace MUD.Core.GameObjects
{
    // Items moving between a living's room and its inventory for get and drop (event item.move, hooks item.take and
    // item.drop, D3, D54). GetCommand and DropCommand each create one and run it with their own commit.
    //
    // commit does the move and returns the objects it really moved. When the living, an item or the room carries an entry
    // for the hook, each item runs its own Before chain (all waited for together, any Deny keeps that item where it is),
    // the living is parked meanwhile, and commit only gets the items that were allowed and are still worth moving;
    // otherwise commit runs at once with every item, as before.
    public sealed class ItemMove
    {
        private readonly Living _actor;
        private readonly Room _room;
        private readonly string _hook;
        private readonly string _reason;
        private readonly IList<InventoryItem> _items;
        private readonly Func<IList<InventoryItem>, IList<GameObject>> _commit;
        private readonly EventDispatcher _dispatcher;

        public ItemMove(Living actor, string hook, string reason, IList<InventoryItem> items, Func<IList<InventoryItem>, IList<GameObject>> commit)
        {
            _actor = actor;
            _room = actor.CurrentLocation;
            _hook = hook;
            _reason = reason;
            _items = items;
            _commit = commit;
            _dispatcher = actor.World == null ? null : actor.World.Events;
        }

        public void Run()
        {
            bool hooked = _dispatcher != null && (EventDispatcher.HasEntry(_actor, _hook) || EventDispatcher.HasEntry(_room, _hook));
            for (int index = 0; _dispatcher != null && !hooked && index < _items.Count; index++)
            {
                hooked = EventDispatcher.HasEntry(_items[index], _hook);
            }

            if (!hooked)
            {
                IList<GameObject> movedNow = _commit(_items);
                Announce(false, movedNow);
                return;
            }

            var allowed = new List<InventoryItem>();
            var denials = new List<string>();
            int remaining = _items.Count;
            bool cancelled = false;
            Action finish = () =>
            {
                if (cancelled) { _actor.ReceiveMessage("You stop."); return; }
                var player = _actor as Player;
                if ((player != null && player.ConnectionStatus == PlayerConnectionStatuses.Offline) || !ReferenceEquals(_actor.CurrentLocation, _room))
                {
                    _actor.ReceiveMessage(Move.NoLongerPossibleMessage);
                    return;
                }
                foreach (string denial in denials) { _actor.ReceiveMessage(denial); }
                if (allowed.Count == 0) { return; }
                IList<GameObject> moved = _commit(allowed);
                Announce(true, moved);
            };

            foreach (InventoryItem item in _items.ToList())
            {
                InventoryItem current = item;
                _actor.Parking.Run(onComplete => _dispatcher.BeginBefore(EventNames.ItemMove, Parties(current), Payload(current), false, onComplete), outcome =>
                {
                    if (outcome.Result == BeforeResult.Allowed) { allowed.Add(current); }
                    else if (outcome.Result == BeforeResult.Cancelled) { cancelled = true; }
                    else { denials.Add(string.IsNullOrEmpty(outcome.Message) ? "You can't " + _reason + " " + current.ShortDescription + "." : outcome.Message); }
                    if (--remaining == 0) { finish(); }
                });
            }
        }

        private List<EventParty> Parties(GameObject item)
        {
            return new List<EventParty>(3)
            {
                new EventParty("item", item, new[] { _hook }),
                new EventParty("actor", _actor, new[] { _hook }),
                new EventParty("room", _room, new[] { _hook })
            };
        }

        private Dictionary<string, object> Payload(GameObject item)
        {
            return new Dictionary<string, object> { { "reason", _reason }, { "actor", _actor.Id }, { "item", item.Id }, { "room", _room.Id } };
        }

        private void Announce(bool hooked, IList<GameObject> moved)
        {
            if (_dispatcher == null || moved == null || moved.Count == 0) { return; }
            if (!hooked && !_dispatcher.WantsChangeEvents) { return; }
            foreach (GameObject item in moved)
            {
                _dispatcher.EmitAfter(EventNames.ItemMove, Parties(item), Payload(item));
            }
        }
    }
}
