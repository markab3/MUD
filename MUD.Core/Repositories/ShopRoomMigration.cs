using System;
using MongoDB.Bson;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/SHOPS.md, specs/ROOM_FILES.md section 4a).
    /// A shop used to be an optional part of a room, stored as the field "shop" (percents, starting stock, stock, stocked). A shop is now a kind of room, the class
    /// ShopRoom, and its fields are stored on the room itself. This step rewrites every stored room that has the field "shop": a shop document becomes a ShopRoom
    /// (the fields move up to the room, the field "shop" is gone, the class name is written), and a room whose "shop" is null (a shop that was taken away) is
    /// written back as it is without the field, a plain room. Idempotent: a rewritten document has no "shop" left, so a second run finds nothing and writes nothing.
    /// It runs before the content import, because a room that still had the field would be read as a plain room and lose its stock. It reads and writes stored
    /// documents only (it runs before the world has players online); a failure is logged and the next start tries again.
    /// </summary>
    public sealed class ShopRoomMigration
    {
        public const string WriterName = "ShopRoomMigration";

        private readonly IRoomRepository _rooms;
        private readonly Action<string> _log;

        public ShopRoomMigration(IRoomRepository rooms, Action<string> log)
        {
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _log = log ?? (_ => { });
        }

        /// <summary>Rooms rewritten as a ShopRoom by the last Run.</summary>
        public int Converted { get; private set; }

        /// <summary>Rooms whose empty "shop" field was removed by the last Run (they stay plain rooms).</summary>
        public int Cleared { get; private set; }

        public void Run()
        {
            Converted = 0;
            Cleared = 0;
            foreach (BsonDocument stored in _rooms.ListWithShopField())
            {
                string id = stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
                if (id == null) { continue; }
                BsonValue shop = stored["shop"];
                var rewritten = new BsonDocument();
                foreach (BsonElement element in stored)
                {
                    if (element.Name != "shop") { rewritten[element.Name] = element.Value; }
                }
                if (shop.IsBsonDocument)
                {
                    foreach (string field in ShopRoom.OwnedFields)
                    {
                        if (shop.AsBsonDocument.TryGetValue(field, out BsonValue value)) { rewritten[field] = value; }
                    }
                    rewritten["_t"] = Room.StoredClassName(ShopRoom.KindName);
                }
                bool written;
                try { written = ((ISnapshotRepository)_rooms).ReplaceDocument(id, rewritten); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { _log(WriterName + ": room " + id + " could not be rewritten (" + ex.GetType().Name + "); it is tried again at the next start."); continue; }
                if (!written) { _log(WriterName + ": room " + id + " could not be rewritten; it is tried again at the next start."); }
                else if (shop.IsBsonDocument) { Converted++; }
                else { Cleared++; }
            }
            if (Converted > 0 || Cleared > 0) { _log(WriterName + ": rewrote " + Converted + " room(s) as shop rooms and removed the empty shop field of " + Cleared + " room(s)."); }
        }
    }
}
