using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.Generation.Terrains;
using MUD.Core.Modules;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Skills;
using MUD.Data;

namespace MUD.Core.Administration
{
    // Listing, editing, creating, moving and deleting rooms, and the room form parts (exits, features, behaviors, searches).
    public sealed partial class AdminApi
    {
        public const string RoomUpdatedMessage = "Something feels different...";
        public const string RoomDeletedArrivalFormat = "A sudden draft of magical wind deposits {0} in the room!";
        public const string DefaultRoomNotConfiguredMessage = "The default room is not configured, so rooms cannot be deleted.";
        public const string DefaultRoomCannotBeDeletedMessage = "The default room can never be deleted.";
        public const string NothingCouldBeMovedMessage = "This room has no usable exit and the default room does not exist, so its contents could not be moved. Nothing was deleted.";
        public const string ExitsLeftBehindMessage = "The room was deleted, but some exits that led to it could not be removed. They are harmless and can be removed by editing those rooms.";

        public ListRoomsReply ListRooms(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListRoomsReply();
            ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
            HashSet<string> cached = snapshots == null ? new HashSet<string>() : new HashSet<string>(snapshots.CachedIds(), StringComparer.Ordinal);
            foreach (BsonDocument document in _rooms.ListDefinitions())
            {
                string key = document["_id"].ToString();
                // A room edited here may still be queued for the database; the live room is the truth.
                Room live = cached.Contains(key) ? _rooms.Get(key) : null;
                reply.Rooms.Add(live != null ? RoomFrom(live) : RoomFrom(document));
            }
            return reply;
        }

        public GetRoomReply GetRoom(GetRoomRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            Room room = string.IsNullOrWhiteSpace(request.Key) ? null : _rooms.Get(request.Key);
            return room == null ? new GetRoomReply { Found = false } : new GetRoomReply { Found = true, Room = RoomFrom(room) };
        }

        public RoomEditReply UpdateRoom(RoomEditRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor =>
            {
                try { return SaveRoom(actor, request); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return RoomFailed("save", request.Key, ex); }
            });
        }

        private RoomEditReply SaveRoom(Actor actor, RoomEditRequest request)
        {
            string key = request.Key ?? string.Empty;
            Room live = string.IsNullOrWhiteSpace(key) ? null : _rooms.Get(key);
            if (live == null) { return RoomReply(AdminResult.NotFound); }

            AdminRoomValidator.Result checkedRoom = AdminRoomValidator.Validate(key, request.ShortDescription, request.LongDescription, request.Area, request.Exits, RoomExists);
            AdminRoomValidator.CheckNightAndSun(checkedRoom, request.HasNightDescription ? request.NightDescription : null,
                request.HasSunsetMessage ? request.SunsetMessage : null, request.HasSunriseMessage ? request.SunriseMessage : null);
            AdminRoomValidator.CheckLight(checkedRoom, request.HasLight ? request.Light : (int?)null);
            // Features are touched only when the caller says it sent them (features_present); an older caller leaves them alone.
            List<RoomFeature> newFeatures = null;
            if (request.FeaturesPresent)
            {
                AdminFeatureValidator.Result checkedFeatures = AdminFeatureValidator.Validate(request.Features);
                checkedRoom.Errors.AddRange(checkedFeatures.Errors);
                newFeatures = checkedFeatures.Features;
            }
            // Behaviors are touched only when the caller says it sent them (behaviors_set); an older caller leaves them alone.
            List<MUD.Core.Behaviors.BehaviorRef> newBehaviors = null;
            var behaviorWarnings = new List<string>();
            if (request.BehaviorsSet)
            {
                newBehaviors = CheckSentBehaviors(MUD.Core.Behaviors.Catalogue.BehaviorKinds.Room, request.Behaviors, live.Behaviors, MaxRoomBehaviors, checkedRoom.Errors, behaviorWarnings);
            }
            string kind = WantedKind(request, live.Kind, checkedRoom.Errors);
            // A bank that holds money does not become another kind (chosen).
            if (live is BankRoom heldBank && kind != BankRoom.KindName && heldBank.VaultTotal > 0)
            {
                checkedRoom.Errors.Add(new FieldError { Field = "Kind", Message = "The vault holds " + heldBank.VaultTotal + " gold, so this bank cannot become a room of type " + kind + "." });
            }
            ShopRoom newShop = request.ShopSet && request.Shop != null && kind == ShopRoom.KindName ? CheckShop(request.Shop, checkedRoom.Errors) : null;
            if (checkedRoom.Errors.Count > 0) { return RoomReply(AdminResult.Invalid, RoomFrom(live), checkedRoom.Errors); }
            FieldError dangling = DanglingError(checkedRoom, request.ConfirmDangling);
            if (dangling != null) { return RoomReply(AdminResult.Invalid, RoomFrom(live), new[] { dangling }); }

            int? x = Optional(request.HasX, request.X), y = Optional(request.HasY, request.Y), z = Optional(request.HasZ, request.Z);
            var set = new BsonDocument();
            var rows = new List<FieldChange>();
            FieldChange.Text("ShortDescription", live.ShortDescription, checkedRoom.Short)?.Apply(rows, set);
            FieldChange.Text("LongDescription", live.LongDescription, checkedRoom.Long)?.Apply(rows, set);
            // The sun and night fields change only when the request sent them.
            if (checkedRoom.NightDescription != null) { FieldChange.OptionalText("NightDescription", live.NightDescription, checkedRoom.NightDescription)?.Apply(rows, set); }
            if (checkedRoom.SunsetMessage != null) { FieldChange.OptionalText("SunsetMessage", live.SunsetMessage, checkedRoom.SunsetMessage)?.Apply(rows, set); }
            if (checkedRoom.SunriseMessage != null) { FieldChange.OptionalText("SunriseMessage", live.SunriseMessage, checkedRoom.SunriseMessage)?.Apply(rows, set); }
            if (checkedRoom.Light.HasValue && checkedRoom.Light.Value != live.Light)
            {
                new FieldChange("Light", (int)live.Light, (int)checkedRoom.Light.Value).Apply(rows, set);
            }
            if (request.HasOutside && request.Outside != live.Outside)
            {
                new FieldChange("Outside", live.Outside, request.Outside).Apply(rows, set);
            }
            FieldChange.Text("Area", live.Area ?? string.Empty, checkedRoom.Area)?.Apply(rows, set);
            FieldChange.Number("X", live.X, x)?.Apply(rows, set);
            FieldChange.Number("Y", live.Y, y)?.Apply(rows, set);
            FieldChange.Number("Z", live.Z, z)?.Apply(rows, set);
            BsonArray oldExits = ExitsToBson(live.Exits.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId }));
            BsonArray newExits = ExitsToBson(checkedRoom.Exits);
            if (!oldExits.Equals(newExits)) { new FieldChange("Exits", oldExits, newExits).Apply(rows, set); }
            bool featuresChanged = false;
            if (newFeatures != null)
            {
                BsonArray oldFeatures = FeaturesToBson((live.Features ?? new List<Feature>()).Where(f => f != null).Select(FeatureToDetail));
                BsonArray newFeaturesBson = FeaturesToBson(newFeatures);
                if (!oldFeatures.Equals(newFeaturesBson))
                {
                    featuresChanged = true;
                    new FieldChange("Features", oldFeatures, newFeaturesBson, MergedFeatureDocuments(live, newFeatures)).Apply(rows, set);
                }
            }
            bool behaviorsChanged = false;
            if (newBehaviors != null)
            {
                // An entry sent back as stored keeps the stored object (its schema version stays).
                List<MUD.Core.Behaviors.BehaviorRef> stored = live.Behaviors.Where(b => b != null).ToList();
                newBehaviors = newBehaviors.Select(n => stored.FirstOrDefault(s => MUD.Core.Behaviors.Catalogue.BehaviorValidator.SameEntry(s, n)) ?? n).ToList();
                List<FieldChange> behaviorRows = BehaviorAuditRows(stored, newBehaviors);
                if (behaviorRows.Count > 0 || stored.Count != newBehaviors.Count)
                {
                    behaviorsChanged = true;
                    rows.AddRange(behaviorRows);
                    set["behaviors"] = new BsonArray(newBehaviors.Select(b => (BsonValue)b.ToBsonDocument()));
                }
            }
            // The kind: a changed kind is an audit row of its own (the stored class name is written with the whole document, below).
            bool kindChanged = kind != live.Kind;
            if (kindChanged) { rows.Add(new FieldChange("kind", live.Kind, kind)); }
            // The shop part of a shop room: what was sent, or what the room has, or the defaults for a room that has just become a shop.
            ShopRoom currentShop = live as ShopRoom;
            bool shopChanged = false;
            if (kind == ShopRoom.KindName)
            {
                newShop = ShopWithStock(newShop ?? currentShop ?? new ShopRoom(_rooms), currentShop);
            }
            else { newShop = null; }
            if (currentShop != null || newShop != null)
            {
                BsonValue oldShopDefinition = ShopDefinition(currentShop), newShopDefinition = ShopDefinition(newShop);
                if (!oldShopDefinition.Equals(newShopDefinition) || (newShop != null && currentShop != null && !currentShop.Stocked))
                {
                    shopChanged = true;
                    rows.Add(new FieldChange("shop", oldShopDefinition, newShopDefinition));
                    if (newShop != null)
                    {
                        set["sellPercent"] = newShop.SellPercent;
                        set["buyPercent"] = newShop.BuyPercent;
                        set["startingStock"] = new BsonArray(newShop.StartingStock.Select(e => (BsonValue)new BsonDocument { { "template", e.Template }, { "count", e.Count } }));
                        if (currentShop == null || !currentShop.Stocked)
                        {
                            set["stock"] = new BsonArray(newShop.Contents.Select(item => (BsonValue)item.ToBsonDocument(typeof(InventoryItem))));
                            set["stocked"] = newShop.Stocked;
                        }
                    }
                }
            }
            if (rows.Count == 0) { return RoomReplyWith(RoomReply(AdminResult.NoChange, RoomFrom(live)), behaviorWarnings); }

            List<AuditRecord> entries = BuildEntries(actor, "room", key, key, rows);
            if (!TryAudit(entries)) { return RoomReply(AdminResult.AuditFailed, RoomFrom(live)); }

            set["WebUpdatedAt"] = Now();
            // A changed kind is a new object of the new class (the people and the items move to it) and the whole document is rewritten with it.
            Room target = kindChanged ? live.ChangedTo(kind) : live;
            Action applyEdits = () =>
            {
                target.ShortDescription = checkedRoom.Short;
                target.LongDescription = checkedRoom.Long;
                if (checkedRoom.NightDescription != null) { target.NightDescription = checkedRoom.NightDescription.Length == 0 ? null : checkedRoom.NightDescription; }
                if (checkedRoom.SunsetMessage != null) { target.SunsetMessage = checkedRoom.SunsetMessage.Length == 0 ? null : checkedRoom.SunsetMessage; }
                if (checkedRoom.SunriseMessage != null) { target.SunriseMessage = checkedRoom.SunriseMessage.Length == 0 ? null : checkedRoom.SunriseMessage; }
                if (checkedRoom.Light.HasValue) { target.Light = checkedRoom.Light.Value; }
                if (request.HasOutside) { target.Outside = request.Outside; }
                target.Area = checkedRoom.Area;
                target.X = x;
                target.Y = y;
                target.Z = z;
                target.Exits = checkedRoom.Exits.Select(e => new Exit { Name = e.Name, DestinationId = e.To }).ToList();
                target.RebuildExitCommands();
                if (featuresChanged) { ApplyFeatures(target, newFeatures); }
                if (behaviorsChanged) { ApplyBehaviors(target, newBehaviors); }
                if (shopChanged && newShop != null) { ((ShopRoom)target).TakeDefinition(newShop); }
            };
            bool saved;
            if (kindChanged)
            {
                applyEdits();
                ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
                if (snapshots != null) { snapshots.Evict(key); }
                saved = _rooms.Update(target);
                if (saved) { live.PassPeopleTo(target); }
            }
            else { saved = PersistRoomFields(live, set, applyEdits); }
            Finish(entries, saved);
            if (!saved) { return RoomReply(AdminResult.Failed, RoomFrom(live)); }
            target.TellRoom(RoomUpdatedMessage);
            return RoomReplyWith(RoomReply(AdminResult.Ok, RoomFrom(target)), behaviorWarnings);
        }

        // The kind word the request asks for: the one it names; for a caller that predates `kind`, shop_set with a shop makes a shop and without one a plain room;
        // else the room's own. A word that is no kind, and a shop sent for a room that is not a shop, add a field error.
        private static string WantedKind(RoomEditRequest request, string current, List<FieldError> errors)
        {
            string kind = request.HasKind ? request.Kind : request.ShopSet ? (request.Shop != null ? ShopRoom.KindName : Room.PlainKindName) : current;
            if (!Room.Kinds.Contains(kind))
            {
                errors.Add(new FieldError { Field = "Kind", Message = "The room type must be one of " + string.Join(", ", Room.Kinds) + "." });
                return current;
            }
            if (request.HasKind && request.ShopSet && request.Shop != null && kind != ShopRoom.KindName)
            {
                errors.Add(new FieldError { Field = "Shop", Message = "Only a room of type shop has a shop." });
            }
            return kind;
        }

        private static RoomEditReply RoomReplyWith(RoomEditReply reply, List<string> warnings)
        {
            if (warnings != null) { reply.Warnings.AddRange(warnings); }
            return reply;
        }

        // The live room takes the new list; a heartbeat entry puts it in the heartbeat index (D56). One that lost its last heartbeat entry
        // drops out of the index the next time the heartbeat reaches it.
        private static void ApplyBehaviors(Room room, List<MUD.Core.Behaviors.BehaviorRef> wanted)
        {
            room.Behaviors = wanted.Select(b => b).ToList();
            MUD.Core.Events.EventDispatcher dispatcher = MUD.Core.Events.EventDispatcher.Current;
            if (dispatcher != null) { dispatcher.Heartbeats.Track(room); }
        }

        public RoomEditReply CreateRoom(RoomEditRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor =>
            {
                try { return MakeRoom(actor, request); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return RoomFailed("create", request.Key, ex); }
            });
        }

        private RoomEditReply MakeRoom(Actor actor, RoomEditRequest request)
        {
            string key = (request.Key ?? string.Empty).Trim();
            AdminRoomValidator.Result checkedRoom = AdminRoomValidator.Validate(key, request.ShortDescription, request.LongDescription, request.Area, request.Exits, RoomExists);
            AdminRoomValidator.CheckNightAndSun(checkedRoom, request.HasNightDescription ? request.NightDescription : null,
                request.HasSunsetMessage ? request.SunsetMessage : null, request.HasSunriseMessage ? request.SunriseMessage : null);
            AdminRoomValidator.CheckLight(checkedRoom, request.HasLight ? request.Light : (int?)null);
            var errors = checkedRoom.Errors.ToList();
            string kind = WantedKind(request, Room.PlainKindName, errors);
            ShopRoom newShop = request.ShopSet && request.Shop != null && kind == ShopRoom.KindName ? CheckShop(request.Shop, errors) : null;
            if (key.IndexOf('.') < 0)
            {
                // New rooms are always authored: '<area prefix>.<local key>'.
                errors.Add(new FieldError { Field = "Key", Message = "A room key must look like area.room." });
            }
            else if (key.Length > RoomRules.MaxKey)
            {
                errors.Add(new FieldError { Field = "Key", Message = "The room key must be at most " + RoomRules.MaxKey + " characters." });
            }
            else if (checkedRoom.Area.Length > 0 && key.StartsWith(checkedRoom.Area + ".", StringComparison.Ordinal))
            {
                string localProblem = RoomRules.CheckLocalKey(key.Substring(checkedRoom.Area.Length + 1));
                if (localProblem != null) { errors.Add(new FieldError { Field = "Key", Message = char.ToUpperInvariant(localProblem[0]) + localProblem.Substring(1) }); }
            }
            // Backstop: the area must have a record (the website offers only existing areas).
            if (errors.Count == 0) { FieldError noArea = MissingAreaError(checkedRoom.Area, "Area"); if (noArea != null) { errors.Add(noArea); } }
            if (errors.Count > 0) { return RoomReply(AdminResult.Invalid, null, errors); }
            FieldError dangling = DanglingError(checkedRoom, request.ConfirmDangling);
            if (dangling != null) { return RoomReply(AdminResult.Invalid, null, new[] { dangling }); }
            if (RoomExists(key)) { return RoomReply(AdminResult.AlreadyExists); }

            int? x = Optional(request.HasX, request.X), y = Optional(request.HasY, request.Y), z = Optional(request.HasZ, request.Z);
            Room room = Room.Create(kind, _rooms);
            room.Id = key;
            room.ShortDescription = checkedRoom.Short;
            room.LongDescription = checkedRoom.Long;
            room.NightDescription = string.IsNullOrEmpty(checkedRoom.NightDescription) ? null : checkedRoom.NightDescription;
            room.SunsetMessage = string.IsNullOrEmpty(checkedRoom.SunsetMessage) ? null : checkedRoom.SunsetMessage;
            room.SunriseMessage = string.IsNullOrEmpty(checkedRoom.SunriseMessage) ? null : checkedRoom.SunriseMessage;
            room.Light = checkedRoom.Light ?? Room.DefaultLight;
            room.Outside = request.HasOutside && request.Outside;
            room.Area = checkedRoom.Area;
            room.X = x;
            room.Y = y;
            room.Z = z;
            room.Exits = checkedRoom.Exits.Select(e => new Exit { Name = e.Name, DestinationId = e.To }).ToList();
            if (room is ShopRoom shopRoom) { shopRoom.TakeDefinition(ShopWithStock(newShop ?? new ShopRoom(_rooms), null)); }
            var rows = new List<FieldChange>
            {
                new FieldChange("ShortDescription", BsonNull.Value, checkedRoom.Short),
                new FieldChange("LongDescription", BsonNull.Value, checkedRoom.Long),
                new FieldChange("Area", BsonNull.Value, checkedRoom.Area),
                new FieldChange("X", BsonNull.Value, ToBson(x)),
                new FieldChange("Y", BsonNull.Value, ToBson(y)),
                new FieldChange("Z", BsonNull.Value, ToBson(z)),
                new FieldChange("Exits", BsonNull.Value, ExitsToBson(checkedRoom.Exits)),
            };
            if (kind != Room.PlainKindName) { rows.Add(new FieldChange("kind", BsonNull.Value, kind)); }
            if (room is ShopRoom createdShop) { rows.Add(new FieldChange("shop", BsonNull.Value, ShopDefinition(createdShop))); }
            List<AuditRecord> entries = BuildEntries(actor, "room", key, key, rows);
            if (!TryAudit(entries)) { return RoomReply(AdminResult.AuditFailed); }

            bool saved;
            try
            {
                ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
                if (snapshots != null && snapshots.Sink != null)
                {
                    BsonDocument whole = room.ToBsonDocument();
                    snapshots.Sink.Post(new PersistRequest { Collection = snapshots.CollectionName, Id = key, Kind = PersistKind.Replace, Doc = whole, Reason = "admin room create" });
                    saved = true;
                }
                else
                {
                    _rooms.Insert(room);
                    saved = true;
                }
            }
            catch (DuplicateKeyException)
            {
                Finish(entries, false);
                return RoomReply(AdminResult.AlreadyExists);
            }
            Finish(entries, saved);
            if (saved) { RegisterLiveRoom(room); }
            return saved ? RoomReply(AdminResult.Ok, RoomFrom(room)) : RoomReply(AdminResult.Failed);
        }

        public const string DefaultRoomCannotBeMovedMessage = "The default room can never be moved.";
        public const string MoveExitsLeftBehindMessage = "The room was moved, but some exits that led to it could not be updated. Edit those rooms to point at the new key.";

        public RoomEditReply MoveRoom(MoveRoomRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor =>
            {
                try { return RelocateRoom(actor, request); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return RoomFailed("move", request.Key, ex); }
            });
        }

        // A move is "new key, same room": the room is copied under the new key, the old one is deleted, and everything that named the old key
        // (exits in other rooms, players' stored locations) is repointed. Players standing in it stay in it.
        private RoomEditReply RelocateRoom(Actor actor, MoveRoomRequest request)
        {
            string key = request.Key ?? string.Empty;
            string area = (request.NewArea ?? string.Empty).Trim();
            string local = (request.NewLocalKey ?? string.Empty).Trim();
            var errors = new List<FieldError>();
            string areaProblem = RoomRules.CheckAreaPrefix(area);
            if (areaProblem != null) { errors.Add(new FieldError { Field = "NewArea", Message = char.ToUpperInvariant(areaProblem[0]) + areaProblem.Substring(1) }); }
            string localProblem = RoomRules.CheckLocalKey(local);
            if (localProblem != null) { errors.Add(new FieldError { Field = "NewLocalKey", Message = char.ToUpperInvariant(localProblem[0]) + localProblem.Substring(1) }); }
            if (errors.Count == 0 && (area + "." + local).Length > RoomRules.MaxKey) { errors.Add(new FieldError { Field = "NewLocalKey", Message = "The room key must be at most " + RoomRules.MaxKey + " characters." }); }

            Room old = string.IsNullOrWhiteSpace(key) ? null : _rooms.Get(key);
            if (old == null) { return RoomReply(AdminResult.NotFound); }
            if (errors.Count == 0) { FieldError noArea = MissingAreaError(area, "NewArea"); if (noArea != null) { errors.Add(noArea); } }
            if (errors.Count > 0) { return RoomReply(AdminResult.Invalid, RoomFrom(old), errors); }
            string startKey = _host.StartRoomKey;
            if (startKey == null) { return RoomReply(AdminResult.Refused, RoomFrom(old), null, DefaultRoomNotConfiguredMessage); }
            if (string.Equals(key, startKey, StringComparison.Ordinal)) { return RoomReply(AdminResult.Refused, RoomFrom(old), null, DefaultRoomCannotBeMovedMessage); }
            string newKey = area + "." + local;
            if (string.Equals(newKey, key, StringComparison.Ordinal)) { return RoomReply(AdminResult.NoChange, RoomFrom(old)); }
            if (RoomExists(newKey)) { return RoomReply(AdminResult.AlreadyExists, RoomFrom(old)); }

            List<Room> referencing = _rooms.IdsWithExitTo(key).Where(id => id != key).Select(id => _rooms.Get(id)).Where(r => r != null).ToList();
            Func<IEnumerable<Exit>, List<Exit>> repoint = exits => exits.Select(e => new Exit { Name = e.Name, DestinationId = e.DestinationId == key ? newKey : e.DestinationId }).ToList();
            Func<IEnumerable<Exit>, BsonArray> asBson = exits => ExitsToBson(exits.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId }));

            var entries = new List<AuditRecord>();
            entries.AddRange(BuildEntries(actor, "room", key, key, new List<FieldChange>
            {
                new FieldChange("Key", key, newKey),
                new FieldChange("Area", old.Area ?? string.Empty, area),
            }));
            var movedExits = repoint(old.Exits);
            if (old.Exits.Any(e => e.DestinationId == key))
            {
                entries.AddRange(BuildEntries(actor, "room", key, key, new List<FieldChange> { new FieldChange("Exits", asBson(old.Exits), asBson(movedExits)) }));
            }
            var newExitsByRoom = new Dictionary<string, List<Exit>>(StringComparer.Ordinal);
            foreach (Room other in referencing)
            {
                List<Exit> updated = repoint(other.Exits);
                newExitsByRoom[other.Id] = updated;
                entries.AddRange(BuildEntries(actor, "room", other.Id, other.Id, new List<FieldChange> { new FieldChange("Exits", asBson(other.Exits), asBson(updated)) }));
            }
            if (!TryAudit(entries)) { return RoomReply(AdminResult.AuditFailed, RoomFrom(old)); }

            var moved = Room.Create(old.Kind, _rooms);
            if (old is ShopRoom oldShop) { ((ShopRoom)moved).TakeDefinition(oldShop); }
            if (old is BankRoom oldBank) { ((BankRoom)moved).Contents = oldBank.Contents; ((BankRoom)moved).Balances = oldBank.Balances; }
            moved.Id = newKey;
            moved.ShortDescription = old.ShortDescription;
            moved.LongDescription = old.LongDescription;
            moved.NightDescription = old.NightDescription;
            moved.Light = old.Light;
            moved.Outside = old.Outside;
            moved.SunsetMessage = old.SunsetMessage;
            moved.SunriseMessage = old.SunriseMessage;
            moved.Plurals = old.Plurals;
            moved.Adjectives = old.Adjectives;
            moved.Handles = old.Handles;
            moved.Components = old.Components;
            moved.Behaviors = old.Behaviors;
            moved.Search = old.Search;
            moved.Area = area;
            moved.X = old.X;
            moved.Y = old.Y;
            moved.Z = old.Z;
            moved.Items = old.Items;
            moved.Features = old.Features;
            moved.Exits = movedExits;
            try { _rooms.Insert(moved); }
            catch (DuplicateKeyException)
            {
                Finish(entries, false);
                return RoomReply(AdminResult.AlreadyExists, RoomFrom(old));
            }
            if (!_rooms.Delete(old))
            {
                // Nothing has moved yet: take the copy back out and leave the room as it was.
                _rooms.Delete(moved);
                ISnapshotRepository undo = _rooms as ISnapshotRepository;
                if (undo != null) { undo.Evict(newKey); }
                Finish(entries, false);
                return RoomReply(AdminResult.Failed, RoomFrom(old));
            }
            ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
            if (snapshots != null) { snapshots.Evict(key); }
            MUD.Core.Events.EventDispatcher dispatcher = MUD.Core.Events.EventDispatcher.Current;
            if (dispatcher != null) { dispatcher.Heartbeats.Untrack(old); dispatcher.Heartbeats.Track(moved); }

            // Everyone inside stays inside, in the new object.
            List<Living> inside = old.Occupants.ToList();
            foreach (Living living in inside)
            {
                old.ExitRoom(living, null);
                living.CurrentLocation = moved;
                living.CurrentLocationId = newKey;
                moved.Occupants.Add(living);
            }
            foreach (Player player in inside.OfType<Player>()) { player.Save(true); }
            // Players who are not in the world keep their stored location.
            foreach (Player stored in _players.Search(p => p.CurrentLocationId == key).ToList())
            {
                stored.CurrentLocationId = newKey;
                _players.UpdateFields(stored.Id, new BsonDocument("CurrentLocationId", newKey));
            }

            // The insert and delete are the commit point. Exits in other rooms are repointed one document at a time (no transactions).
            var rejected = new List<string>();
            foreach (Room other in referencing)
            {
                List<Exit> updated = newExitsByRoom[other.Id];
                var set = new BsonDocument { { "Exits", asBson(updated) }, { "WebUpdatedAt", Now() } };
                bool done = PersistRoomFields(other, set, () => { other.Exits = updated; other.RebuildExitCommands(); });
                if (!done) { rejected.AddRange(entries.Where(e => e.EntityId == other.Id).Select(e => e.Id)); }
            }
            moved.RebuildExitCommands();
            TrySetOutcome(entries.Select(e => e.Id).Except(rejected).ToList(), true);
            TrySetOutcome(rejected, false);
            return rejected.Count == 0 ? RoomReply(AdminResult.Ok, RoomFrom(moved)) : RoomReply(AdminResult.Ok, RoomFrom(moved), null, MoveExitsLeftBehindMessage);
        }

        public RoomEditReply DeleteRoom(DeleteRoomRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor =>
            {
                try { return RemoveRoom(actor, request.Key ?? string.Empty); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return RoomFailed("delete", request.Key, ex); }
            });
        }

        private RoomEditReply RemoveRoom(Actor actor, string key)
        {
            string startKey = _host.StartRoomKey;
            if (startKey == null) { return RoomReply(AdminResult.Refused, null, null, DefaultRoomNotConfiguredMessage); }
            if (string.Equals(key, startKey, StringComparison.Ordinal)) { return RoomReply(AdminResult.Refused, null, null, DefaultRoomCannotBeDeletedMessage); }
            Room dead = string.IsNullOrWhiteSpace(key) ? null : _rooms.Get(key);
            if (dead == null) { return RoomReply(AdminResult.NotFound); }

            // Everything inside is moved to a random usable neighbour, else to the default room. If neither exists nothing could be moved, so refuse first.
            Room destination = ChooseDestination(dead, startKey);
            if (destination == null) { return RoomReply(AdminResult.Refused, RoomFrom(dead), null, NothingCouldBeMovedMessage); }

            List<Room> referencing = _rooms.IdsWithExitTo(key).Where(id => id != key).Select(id => _rooms.Get(id)).Where(r => r != null).ToList();

            var entries = new List<AuditRecord>();
            entries.AddRange(BuildEntries(actor, "room", key, key, new List<FieldChange>
            {
                new FieldChange("ShortDescription", dead.ShortDescription ?? string.Empty, BsonNull.Value),
                new FieldChange("LongDescription", dead.LongDescription ?? string.Empty, BsonNull.Value),
                new FieldChange("Area", dead.Area ?? string.Empty, BsonNull.Value),
                new FieldChange("X", ToBson(dead.X), BsonNull.Value),
                new FieldChange("Y", ToBson(dead.Y), BsonNull.Value),
                new FieldChange("Z", ToBson(dead.Z), BsonNull.Value),
                new FieldChange("Exits", ExitsToBson(dead.Exits.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId })), BsonNull.Value),
            }));
            var keptByRoom = new Dictionary<string, List<Exit>>(StringComparer.Ordinal);
            foreach (Room other in referencing)
            {
                List<Exit> kept = other.Exits.Where(e => e.DestinationId != key).ToList();
                keptByRoom[other.Id] = kept;
                entries.AddRange(BuildEntries(actor, "room", other.Id, other.Id, new List<FieldChange>
                {
                    new FieldChange("Exits", ExitsToBson(other.Exits.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId })), ExitsToBson(kept.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId }))),
                }));
            }
            if (!TryAudit(entries)) { return RoomReply(AdminResult.AuditFailed, RoomFrom(dead)); }

            MoveContents(dead, destination);
            if (!_rooms.Delete(dead))
            {
                Finish(entries, false);
                return RoomReply(AdminResult.Failed, RoomFrom(dead));
            }
            ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
            if (snapshots != null) { snapshots.Evict(key); }

            // The delete is the commit point. Exits that pointed at the room are removed afterwards, one document at a time (no transactions);
            // a failure there leaves a dangling exit, which the game already guards against.
            var rejected = new List<string>();
            foreach (Room other in referencing)
            {
                List<Exit> kept = keptByRoom[other.Id];
                var set = new BsonDocument { { "Exits", ExitsToBson(kept.Select(e => new RoomExit { Name = e.Name, To = e.DestinationId })) }, { "WebUpdatedAt", Now() } };
                bool stripped = PersistRoomFields(other, set, () => { other.Exits = kept; other.RebuildExitCommands(); });
                if (!stripped) { rejected.AddRange(entries.Where(e => e.EntityId == other.Id).Select(e => e.Id)); }
            }
            TrySetOutcome(entries.Select(e => e.Id).Except(rejected).ToList(), true);
            TrySetOutcome(rejected, false);
            return rejected.Count == 0 ? RoomReply(AdminResult.Ok) : RoomReply(AdminResult.Ok, null, null, ExitsLeftBehindMessage);
        }

        // Everything in the room goes to the destination; players there are shown the new room and saved so the location sticks.
        private void MoveContents(Room dead, Room destination)
        {
            List<Living> movedLivings = dead.Occupants.ToList();
            List<InventoryItem> movedItems = dead.Items.ToList();
            foreach (Living living in movedLivings)
            {
                dead.ExitRoom(living, null);
                living.CurrentLocation = destination;
                living.CurrentLocationId = destination.Id;
                destination.Occupants.Add(living);
            }
            if (movedItems.Count > 0)
            {
                destination.Items.AddRange(movedItems);
                dead.Items.Clear();
                destination.SaveState();
            }
            List<string> names = movedLivings.Select(l => l.ShortDescription).Concat(movedItems.Select(i => i.ShortDescription)).ToList();
            if (names.Count > 0)
            {
                destination.TellRoom(string.Format(RoomDeletedArrivalFormat, MUD.Core.Formatting.StringExtensions.GetListText(names)));
            }
            foreach (Player player in movedLivings.OfType<Player>())
            {
                player.ReceiveMessage(destination.Examine(player));
                player.Save(true);
            }
        }

        private Room ChooseDestination(Room dead, string startKey)
        {
            var neighbours = new List<Room>();
            foreach (Exit exit in dead.Exits ?? new List<Exit>())
            {
                if (exit == null || string.IsNullOrEmpty(exit.DestinationId) || exit.DestinationId == dead.Id) { continue; }
                if (neighbours.Any(n => n.Id == exit.DestinationId)) { continue; }
                Room room = _rooms.Get(exit.DestinationId);
                if (room != null) { neighbours.Add(room); }
            }
            if (neighbours.Count > 0) { return neighbours[_random(neighbours.Count)]; }
            if (string.IsNullOrWhiteSpace(startKey) || startKey == dead.Id) { return null; }
            return _rooms.Get(startKey);
        }

        private bool RoomExists(string key)
        {
            return !string.IsNullOrWhiteSpace(key) && (_rooms.Get(key) != null || _rooms.GetRawDocument(key) != null);
        }

        // Puts a newly created room into the live set so the next lookup finds the same object.
        private void RegisterLiveRoom(Room room)
        {
            // Repository.Insert already caches the instance; with a sink the queued write is not cached yet, so a later Get loads it from the database.
        }

        // The edit reaches the database through the persistence worker when there is one (so writes of one room stay in order), else directly.
        // apply changes the live room; with a direct write it runs only after the database accepted the change.
        private bool PersistRoomFields(Room room, BsonDocument set, Action apply)
        {
            ISnapshotRepository snapshots = _rooms as ISnapshotRepository;
            if (snapshots != null && snapshots.Sink != null)
            {
                apply();
                snapshots.Sink.Post(new PersistRequest
                {
                    Collection = snapshots.CollectionName,
                    Id = room.Id,
                    Kind = PersistKind.SetFields,
                    Doc = set,
                    Fallback = room.ToBsonDocument(),
                    Reason = "admin room edit"
                });
                return true;
            }
            if (!_rooms.UpdateFields(room.Id, set)) { return false; }
            apply();
            return true;
        }

        // A live Feature as the web sees it: only the fields the web can represent. Never includes behaviors or components.
        private static RoomFeature FeatureToDetail(Feature feature)
        {
            var detail = new RoomFeature
            {
                Short = feature.ShortDescription ?? string.Empty,
                Long = feature.LongDescription ?? string.Empty,
                NightDescription = feature.NightDescription ?? string.Empty,
                RoomLine = feature.RoomLine ?? string.Empty
            };
            detail.Handles.AddRange((feature.Handles ?? new List<string>()).Where(w => w != null));
            detail.Adjectives.AddRange((feature.Adjectives ?? new List<string>()).Where(w => w != null));
            detail.Plurals.AddRange((feature.Plurals ?? new List<string>()).Where(w => w != null));
            detail.TemplateId = feature.TemplateId ?? string.Empty;
            detail.TemplateVersion = feature.TemplateVersion ?? 0;
            return detail;
        }

        public static BsonArray FeaturesToBson(IEnumerable<RoomFeature> features)
        {
            return new BsonArray(features.Select(f => new BsonDocument
            {
                { "Short", f.Short },
                { "Long", f.Long },
                { "NightDescription", f.NightDescription ?? string.Empty },
                { "RoomLine", string.IsNullOrEmpty(f.RoomLine) ? (BsonValue)BsonNull.Value : f.RoomLine },
                { "Handles", new BsonArray(f.Handles) },
                { "Adjectives", new BsonArray(f.Adjectives) },
                { "Plurals", new BsonArray(f.Plurals) }
            }));
        }

        private static Feature MatchingFeature(Room room, string shortText)
        {
            return (room.Features ?? new List<Feature>()).FirstOrDefault(f => f != null && string.Equals(f.ShortDescription, shortText, StringComparison.OrdinalIgnoreCase));
        }

        // The stored Features array after the edit. A feature that matches a stored one by short keeps everything the web cannot
        // represent (id, behaviors, components): only the text and word fields are overwritten in a copy of its stored form.
        private static BsonArray MergedFeatureDocuments(Room room, List<RoomFeature> wanted)
        {
            var merged = new BsonArray();
            foreach (RoomFeature feature in wanted)
            {
                Feature existing = MatchingFeature(room, feature.Short);
                BsonDocument doc = existing != null ? existing.ToBsonDocument() : new Feature { Id = room.Id + "#" + feature.Short.ToLowerInvariant() }.ToBsonDocument();
                doc["ShortDescription"] = feature.Short;
                doc["LongDescription"] = feature.Long;
                doc["NightDescription"] = string.IsNullOrEmpty(feature.NightDescription) ? (BsonValue)BsonNull.Value : feature.NightDescription;
                doc["RoomLine"] = string.IsNullOrEmpty(feature.RoomLine) ? (BsonValue)BsonNull.Value : feature.RoomLine;
                doc["Handles"] = new BsonArray(feature.Handles);
                doc["Adjectives"] = new BsonArray(feature.Adjectives);
                doc["Plurals"] = new BsonArray(feature.Plurals);
                merged.Add(doc);
            }
            return merged;
        }

        // The live room gets the same result as MergedFeatureDocuments: matched Feature objects are kept (so their behaviors and
        // components stay) and have their text and word fields set; new ones are added; the list order is the requested order.
        // Items and occupants are never touched.
        private static void ApplyFeatures(Room room, List<RoomFeature> wanted)
        {
            var result = new List<Feature>();
            foreach (RoomFeature feature in wanted)
            {
                Feature live = MatchingFeature(room, feature.Short) ?? new Feature { Id = room.Id + "#" + feature.Short.ToLowerInvariant() };
                live.ShortDescription = feature.Short;
                live.LongDescription = feature.Long;
                live.NightDescription = string.IsNullOrEmpty(feature.NightDescription) ? null : feature.NightDescription;
                live.RoomLine = string.IsNullOrEmpty(feature.RoomLine) ? null : feature.RoomLine;
                live.Handles = feature.Handles.ToList();
                live.Adjectives = feature.Adjectives.ToList();
                live.Plurals = feature.Plurals.ToList();
                result.Add(live);
            }
            room.Features = result;
        }

        private static FieldError DanglingError(AdminRoomValidator.Result checkedRoom, bool confirmed)
        {
            if (checkedRoom.Dangling.Count == 0 || confirmed) { return null; }
            return new FieldError
            {
                Field = "ConfirmDangling",
                Message = "Some exits lead to rooms that do not exist (" + string.Join(", ", checkedRoom.Dangling) + "). Confirm to save them anyway."
            };
        }

        private static int? Optional(bool has, int value)
        {
            return has ? value : (int?)null;
        }

        private static BsonValue ToBson(int? value)
        {
            return value.HasValue ? new BsonInt32(value.Value) : (BsonValue)BsonNull.Value;
        }

        public static BsonArray ExitsToBson(IEnumerable<RoomExit> exits)
        {
            return new BsonArray(exits.Select(e => new BsonDocument { { "Name", e.Name }, { "DestinationId", e.To } }));
        }

        private RoomEditReply RoomFailed(string what, string key, Exception ex)
        {
            // Generic result: no exception text, no values.
            _log("Room " + what + " failed for " + key + " (" + ex.GetType().Name + ").");
            return RoomReply(AdminResult.Failed);
        }

        private static RoomEditReply RoomReply(AdminResult result, RoomDetail room = null, IEnumerable<FieldError> errors = null, string message = null)
        {
            var reply = new RoomEditReply { Result = result };
            if (room != null) { reply.Room = room; }
            if (errors != null) { reply.Errors.AddRange(errors); }
            if (message != null) { reply.Message = message; }
            return reply;
        }

        private static RoomBehavior BehaviorToDetail(string hook, string module, string type, int priority, BsonDocument config)
        {
            return new RoomBehavior { Hook = hook ?? string.Empty, Module = module ?? string.Empty, Type = type ?? string.Empty, Priority = priority, ConfigJson = CompactJson(config) };
        }

        private static RoomSearchEntry SearchToDetail(string id, string target, int refreshMilliseconds, string rewardShort, RoomSearchDiscovery discovery)
        {
            var detail = new RoomSearchEntry { Id = id ?? string.Empty, Target = target ?? string.Empty, RefreshMs = refreshMilliseconds, RewardShort = rewardShort ?? string.Empty };
            if (discovery != null) { detail.Discovery = discovery; }
            return detail;
        }

        // Compact JSON text of a behavior config; "{}" for null or empty. Never throws.
        private static string CompactJson(BsonDocument config)
        {
            if (config == null || config.ElementCount == 0) { return "{}"; }
            try
            {
                using (var stream = new System.IO.MemoryStream())
                {
                    using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
                    {
                        WriteJson(writer, config);
                    }
                    return System.Text.Encoding.UTF8.GetString(stream.ToArray());
                }
            }
            catch (Exception) { return "{}"; }
        }

        private static void WriteJson(System.Text.Json.Utf8JsonWriter writer, BsonValue value)
        {
            switch (value.BsonType)
            {
                case BsonType.Document:
                    writer.WriteStartObject();
                    foreach (BsonElement element in value.AsBsonDocument)
                    {
                        writer.WritePropertyName(element.Name);
                        WriteJson(writer, element.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case BsonType.Array:
                    writer.WriteStartArray();
                    foreach (BsonValue item in value.AsBsonArray) { WriteJson(writer, item); }
                    writer.WriteEndArray();
                    break;
                case BsonType.String: writer.WriteStringValue(value.AsString); break;
                case BsonType.Boolean: writer.WriteBooleanValue(value.AsBoolean); break;
                case BsonType.Int32: writer.WriteNumberValue(value.AsInt32); break;
                case BsonType.Int64: writer.WriteNumberValue(value.AsInt64); break;
                case BsonType.Double:
                    if (double.IsNaN(value.AsDouble) || double.IsInfinity(value.AsDouble)) { writer.WriteStringValue(value.AsDouble.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                    else { writer.WriteNumberValue(value.AsDouble); }
                    break;
                case BsonType.Null: writer.WriteNullValue(); break;
                default: writer.WriteStringValue(value.ToString()); break;
            }
        }

        private static RoomDetail RoomFrom(Room room)
        {
            var detail = new RoomDetail
            {
                Key = room.Id ?? string.Empty,
                ShortDescription = room.ShortDescription ?? string.Empty,
                LongDescription = room.LongDescription ?? string.Empty,
                Area = room.Area ?? string.Empty,
                NightDescription = room.NightDescription ?? string.Empty,
                Light = room.Light,
                Outside = room.Outside,
                SunsetMessage = room.SunsetMessage ?? string.Empty,
                SunriseMessage = room.SunriseMessage ?? string.Empty
            };
            if (room.X.HasValue) { detail.X = room.X.Value; }
            if (room.Y.HasValue) { detail.Y = room.Y.Value; }
            if (room.Z.HasValue) { detail.Z = room.Z.Value; }
            foreach (Exit exit in room.Exits ?? new List<Exit>())
            {
                if (exit != null && exit.Name != null && exit.DestinationId != null) { detail.Exits.Add(new RoomExit { Name = exit.Name, To = exit.DestinationId }); }
            }
            foreach (Feature feature in room.Features ?? new List<Feature>())
            {
                if (feature != null) { detail.Features.Add(FeatureToDetail(feature)); }
            }
            foreach (MUD.Core.Behaviors.BehaviorRef behavior in room.Behaviors ?? new List<MUD.Core.Behaviors.BehaviorRef>())
            {
                if (behavior != null) { detail.Behaviors.Add(BehaviorToDetail(behavior.Hook, behavior.Module, behavior.Type, behavior.Priority, behavior.Config)); }
            }
            foreach (MUD.Core.Components.SearchEntry entry in room.Search.Entries)
            {
                if (entry != null) { detail.Searches.Add(SearchToDetail(entry.EntryId, entry.Target, entry.RefreshMilliseconds, entry.Reward == null ? null : entry.Reward.ShortDescription, entry.Discovery == null ? null : new RoomSearchDiscovery { Id = entry.Discovery.FlagId ?? string.Empty, Found = entry.Discovery.Found ?? string.Empty, Again = entry.Discovery.Again ?? string.Empty })); }
            }
            detail.Kind = room.Kind;
            if (room is ShopRoom shop) { detail.Shop = ShopToDetail(shop); }
            if (room is BankRoom bank) { detail.Bank = new RoomBank { VaultTotal = bank.VaultTotal, Accounts = bank.Accounts }; }
            if (room.Gen != null)
            {
                detail.Gen = new RoomGen { Map = room.Gen.Map ?? string.Empty, Terrain = room.Gen.Terrain ?? string.Empty, Seed = room.Gen.Seed ?? string.Empty, LibVersion = room.Gen.LibVersion ?? 0 };
            }
            return detail;
        }

        private static RoomDetail RoomFrom(BsonDocument document)
        {
            var detail = new RoomDetail
            {
                Key = document["_id"].ToString(),
                ShortDescription = Text(document, "ShortDescription") ?? string.Empty,
                LongDescription = Text(document, "LongDescription") ?? string.Empty,
                Area = Text(document, "Area") ?? string.Empty,
                NightDescription = Text(document, "NightDescription") ?? string.Empty,
                Light = Number(document, "Light") ?? Room.DefaultLight,
                Outside = document.GetValue("Outside", BsonNull.Value) == BsonBoolean.True,
                SunsetMessage = Text(document, "SunsetMessage") ?? string.Empty,
                SunriseMessage = Text(document, "SunriseMessage") ?? string.Empty
            };
            int? number = Number(document, "X");
            if (number.HasValue) { detail.X = number.Value; }
            number = Number(document, "Y");
            if (number.HasValue) { detail.Y = number.Value; }
            number = Number(document, "Z");
            if (number.HasValue) { detail.Z = number.Value; }
            BsonValue exits;
            if (document.TryGetValue("Exits", out exits) && exits.IsBsonArray)
            {
                foreach (BsonValue element in exits.AsBsonArray)
                {
                    if (!element.IsBsonDocument) { continue; }
                    string name = Text(element.AsBsonDocument, "Name");
                    string to = Text(element.AsBsonDocument, "DestinationId");
                    if (name != null && to != null) { detail.Exits.Add(new RoomExit { Name = name, To = to }); }
                }
            }
            BsonValue features;
            if (document.TryGetValue("Features", out features) && features.IsBsonArray)
            {
                foreach (BsonValue element in features.AsBsonArray)
                {
                    if (!element.IsBsonDocument) { continue; }
                    BsonDocument f = element.AsBsonDocument;
                    var feature = new RoomFeature
                    {
                        Short = Text(f, "ShortDescription") ?? string.Empty,
                        Long = Text(f, "LongDescription") ?? string.Empty,
                        NightDescription = Text(f, "NightDescription") ?? string.Empty,
                        RoomLine = Text(f, "RoomLine") ?? string.Empty
                    };
                    feature.Handles.AddRange(Words(f, "Handles"));
                    feature.Adjectives.AddRange(Words(f, "Adjectives"));
                    feature.Plurals.AddRange(Words(f, "Plurals"));
                    feature.TemplateId = Text(f, "TemplateId") ?? string.Empty;
                    feature.TemplateVersion = Number(f, "TemplateVersion") ?? 0;
                    detail.Features.Add(feature);
                }
            }
            BsonValue behaviors;
            if (document.TryGetValue("behaviors", out behaviors) && behaviors.IsBsonArray)
            {
                foreach (BsonValue element in behaviors.AsBsonArray)
                {
                    if (!element.IsBsonDocument) { continue; }
                    BsonDocument b = element.AsBsonDocument;
                    BsonValue config;
                    detail.Behaviors.Add(BehaviorToDetail(Text(b, "hook"), Text(b, "module"), Text(b, "type"), Number(b, "priority") ?? 0, b.TryGetValue("config", out config) && config.IsBsonDocument ? config.AsBsonDocument : null));
                }
            }
            BsonValue search;
            if (document.TryGetValue("search", out search) && search.IsBsonDocument && search.AsBsonDocument.TryGetValue("entries", out BsonValue entries) && entries.IsBsonArray)
            {
                foreach (BsonValue element in entries.AsBsonArray)
                {
                    if (!element.IsBsonDocument) { continue; }
                    BsonDocument e = element.AsBsonDocument;
                    BsonValue reward;
                    string rewardShort = e.TryGetValue("reward", out reward) && reward.IsBsonDocument ? Text(reward.AsBsonDocument, "ShortDescription") : null;
                    BsonValue discovery;
                    RoomSearchDiscovery found = null;
                    if (e.TryGetValue("discovery", out discovery) && discovery.IsBsonDocument)
                    {
                        found = new RoomSearchDiscovery { Id = Text(discovery.AsBsonDocument, "id") ?? string.Empty, Found = Text(discovery.AsBsonDocument, "found") ?? string.Empty, Again = Text(discovery.AsBsonDocument, "again") ?? string.Empty };
                    }
                    detail.Searches.Add(SearchToDetail(Text(e, "id"), Text(e, "target"), Number(e, "refreshMilliseconds") ?? 0, rewardShort, found));
                }
            }
            BsonValue gen;
            if (document.TryGetValue("gen", out gen) && gen.IsBsonDocument)
            {
                detail.Gen = new RoomGen
                {
                    Map = Text(gen.AsBsonDocument, "map") ?? string.Empty,
                    Terrain = Text(gen.AsBsonDocument, "terrain") ?? string.Empty,
                    Seed = Text(gen.AsBsonDocument, "seed") ?? string.Empty,
                    LibVersion = Number(gen.AsBsonDocument, "libVersion") ?? 0
                };
            }
            detail.Kind = KindOf(document);
            RoomShop shopDetail = ShopToDetail(document);
            if (shopDetail != null) { detail.Shop = shopDetail; }
            if (detail.Kind == BankRoom.KindName)
            {
                detail.Bank = new RoomBank();
                if (document.TryGetValue("vault", out BsonValue vault) && vault.IsBsonArray)
                {
                    detail.Bank.VaultTotal = vault.AsBsonArray.Sum(stack => stack.IsBsonDocument ? stack.AsBsonDocument.GetValue("count", 0).ToInt64() : 0L);
                }
                if (document.TryGetValue("balances", out BsonValue balances) && balances.IsBsonArray)
                {
                    detail.Bank.Accounts = balances.AsBsonArray.Count(entry => entry.IsBsonDocument && entry.AsBsonDocument.GetValue("v", 0).ToInt64() > 0);
                }
            }
            return detail;
        }
    }
}
