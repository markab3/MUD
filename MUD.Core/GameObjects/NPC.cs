using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.GameObjects
{
    public class NPC : Living
    {
        // The NPC template this NPC was made from, and that template's version at that moment (specs/NPC_TEMPLATES.md "Spawning").
        // Null when not made from a template. Runtime only for now (a spawned NPC is not stored); nothing reads them yet.
        [BsonElement("templateId")]
        [BsonIgnoreIfNull]
        public string TemplateId { get; set; }

        [BsonElement("templateVersion")]
        [BsonIgnoreIfNull]
        public int? TemplateVersion { get; set; }

        public NPC(World world) : base(world) { }

        // Takes this NPC out of the world: it leaves its room (the room's leave handling, with the message if given), stops being delivered
        // heartbeats, and no longer knows a room. The one removal path for an NPC; whatever later ends a fight or dismisses an NPC goes
        // through here. True when the NPC was in a room. Game thread only.
        public bool RemoveFromWorld(string departureMessage = null)
        {
            Room room = CurrentLocation;
            MUD.Core.Events.EventDispatcher.Current?.Heartbeats.Untrack(this);
            if (_world != null && _world.WoundedNpcs != null) { _world.WoundedNpcs.Untrack(this); }
            CurrentLocation = null;
            CurrentLocationId = null;
            if (room == null) { return false; }
            room.ExitRoom(this, departureMessage);
            return true;
        }
    }
}