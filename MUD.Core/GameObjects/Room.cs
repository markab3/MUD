using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MUD.Core.Commands;
using MUD.Core.Formatting;
using MUD.CoreApi;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.GameObjects
{
    public class Room : GameObject, MUD.Core.Behaviors.IBehaviorHolder
    {
        // The kind of a room (specs/ROOM_FILES.md section 4a): exactly one, a concrete class. The word of the kind is what the area file key `type`, the admin API
        // and the website say. A plain room is a Room; every other kind is a subclass and says its own word. Stored as the class name (the discriminator).
        public const string PlainKindName = "room";

        [BsonIgnore]
        public virtual string Kind { get { return PlainKindName; } }

        // The words of the kinds, in the order the website lists them.
        public static readonly IReadOnlyList<string> Kinds = new[] { PlainKindName, ShopRoom.KindName, BankRoom.KindName };

        // A new room of the kind, or null for a word that is no kind.
        public static Room Create(string kind, IRoomRepository roomRepository)
        {
            if (kind == PlainKindName) { return new Room(roomRepository); }
            if (kind == ShopRoom.KindName) { return new ShopRoom(roomRepository); }
            if (kind == BankRoom.KindName) { return new BankRoom(roomRepository); }
            return null;
        }

        // The kind word of a stored class name (the last entry of "_t"); a document with no discriminator is a plain room. Null for a name that is no kind.
        public static string KindOfClass(string className)
        {
            if (string.IsNullOrEmpty(className)) { return PlainKindName; }
            foreach (string kind in Kinds)
            {
                if (Create(kind, null).GetType().Name == className) { return kind; }
            }
            return null;
        }

        // The class names the driver stores with a room of the kind (the "_t" value; the last one names the concrete class). BsonNull for the plain kind: a document
        // with no discriminator is a plain room (the driver itself writes one for a plain Room only when it knows a subclass, which is not something to depend on).
        public static MongoDB.Bson.BsonValue StoredClassName(string kind)
        {
            if (kind == PlainKindName) { return MongoDB.Bson.BsonNull.Value; }
            MongoDB.Bson.BsonDocument stored = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(Create(kind, null), typeof(Room));
            return stored.GetValue("_t", MongoDB.Bson.BsonNull.Value);
        }

        // This room as a room of another kind: a new object with everything the two kinds share (descriptions, features, exits, search, behaviors, items and the
        // temporary exits). What only this kind owns is not carried over. The people in this room stay in it until PassPeopleTo. Used when a room's kind is changed.
        public Room ChangedTo(string kind)
        {
            Room changed = Create(kind, _roomRepository);
            changed.Id = Id;
            changed.CopyFrom(this);
            changed.Search = Search;
            changed.Items = Items;
            changed._temporaryExits.AddRange(_temporaryExits);
            changed.RebuildExitCommands();
            return changed;
        }

        // Everyone in this room, and its place in the heartbeat index, go to the room that takes its place (made by ChangedTo).
        public void PassPeopleTo(Room successor)
        {
            MUD.Core.Events.EventDispatcher dispatcher = MUD.Core.Events.EventDispatcher.Current;
            if (dispatcher != null) { dispatcher.Heartbeats.Untrack(this); dispatcher.Heartbeats.Track(successor); }
            foreach (Living living in _occupants.ToList())
            {
                _occupants.Remove(living);
                living.CurrentLocation = successor;
                living.CurrentLocationId = successor.Id;
                successor._occupants.Add(living);
            }
        }

        // Behavior entries (owner decisions D5, D53): stored as the embedded array "behaviors". Not dispatched yet.
        [BsonElement("behaviors")]
        public List<MUD.Core.Behaviors.BehaviorRef> Behaviors
        {
            // Never null, including for a stored document that has no behaviors element.
            get { return _behaviors ?? (_behaviors = new List<MUD.Core.Behaviors.BehaviorRef>()); }
            set { _behaviors = value; }
        }

        private List<MUD.Core.Behaviors.BehaviorRef> _behaviors;

        // The search configuration and cooldown (core component "search", owner decisions D2, D13). Never null,
        // including for a stored document that has no search element. The cooldown is stored with the room.
        [BsonElement("search")]
        public MUD.Core.Components.Search Search
        {
            get { return _search ?? (_search = new MUD.Core.Components.Search()); }
            set { _search = value; }
        }

        private MUD.Core.Components.Search _search;

        // Generator provenance (map, terrain, seed, libVersion). Null for hand-authored rooms. Definition field.
        [BsonElement("gen")]
        [BsonIgnoreIfNull]
        public GenProvenance Gen { get; set; }

        // Area prefix this room belongs to (e.g. "castle"). Definition field.
        public string Area { get; set; }

        // True for a room open to the sky, as opposed to one inside a structure or a cave: day and night reach it. Definition field.
        // Stored only when true.
        [BsonIgnoreIfDefault]
        public bool Outside { get; set; }

        // How bright the room is, 0 (complete darkness) to 255. 120 is an average well-lit room. Definition field. Stored only when not 120.
        [BsonDefaultValue(DefaultLight)]
        [BsonIgnoreIfDefault]
        public byte Light { get; set; } = DefaultLight;

        public const byte DefaultLight = 120;

        // Below this effective light the room is too dark to see the description; above TooBrightAbove it is too bright (card t_d61afc00).
        public const int TooDarkBelow = 30;

        public const int TooBrightAbove = 210;

        // How much an Outside room's light drops at night. Chosen by the card; the owner gave no amount.
        public const int NightLightDrop = 100;

        public const string TooDarkMessage = "It is too dark here and you are unable to see anything.";

        // Chosen by the card; the owner gave no text for the bright case.
        public const string TooBrightMessage = "It is too bright here and you are unable to see anything.";

        // The light level now: the stored level; an Outside room at night is lowered by NightLightDrop, not below 0. Indoor rooms ignore the clock.
        // A null clock counts as day.
        public byte EffectiveLight(WorldClock clock)
        {
            if (!Outside || clock == null || !clock.IsNight) { return Light; }
            return (byte)System.Math.Max(0, Light - NightLightDrop);
        }

        // The long description used at night (the world's night, see WorldClock). Null or empty means the long description is used. Definition field.
        [BsonIgnoreIfNull]
        public string NightDescription { get; set; }

        // The message players in this room get when the sun sets or rises. Null or empty means the default text. Definition fields.
        [BsonIgnoreIfNull]
        public string SunsetMessage { get; set; }

        [BsonIgnoreIfNull]
        public string SunriseMessage { get; set; }

        public const string DefaultSunsetMessage = "The sun slips below the horizon as the day ends.";

        public const string DefaultSunriseMessage = "The sun rises to the east and begins a new day.";

        // What players here are told when the sun crosses the horizon: this room's own text, or the default.
        public string MessageFor(SunCrossing crossing)
        {
            string own = crossing == SunCrossing.Sunset ? SunsetMessage : SunriseMessage;
            if (!string.IsNullOrEmpty(own)) { return own; }
            return crossing == SunCrossing.Sunset ? DefaultSunsetMessage : DefaultSunriseMessage;
        }

        // Per-area local grid coordinates. Null means "unplaced" (distinct from the origin).
        public int? X { get; set; }

        public int? Y { get; set; }

        public int? Z { get; set; }

        public List<InventoryItem> Items { get { return _items ?? (_items = new List<InventoryItem>()); } set { _items = value; } }
        private List<InventoryItem> _items;

        public List<Feature> Features { get { return _features ?? (_features = new List<Feature>()); } set { _features = value; } }
        private List<Feature> _features;

        public List<Exit> Exits { get { return _exits ?? (_exits = new List<Exit>()); } set { _exits = value; } }
        private List<Exit> _exits;

        // Runtime-only exits (a secret passage that opens for a while). They are never stored, exported or re-imported:
        // a restart or reload starts without them, so none can be left open. Game thread only.
        private sealed class TemporaryExit
        {
            public Exit Exit;
            public DateTime ExpiresAt;
            public Action<Room, Exit> OnClosed;
        }

        private readonly List<TemporaryExit> _temporaryExits = new List<TemporaryExit>();

        // The stored exits followed by the temporary ones that are open now.
        [BsonIgnore]
        public IEnumerable<Exit> AllExits { get { return Exits.Concat(_temporaryExits.Select(t => t.Exit)); } }

        public bool HasTemporaryExit(string name)
        {
            return _temporaryExits.Any(t => string.Equals(t.Exit.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        // Opens an exit that closes by itself at expiresAt (see ExpireTemporaryExits). Returns false, changing nothing,
        // when the room already has an exit of that name, stored or temporary.
        public bool OpenTemporaryExit(Exit exit, DateTime expiresAt, Action<Room, Exit> onClosed = null)
        {
            if (exit == null || string.IsNullOrEmpty(exit.Name)) { return false; }
            if (AllExits.Any(e => e != null && string.Equals(e.Name, exit.Name, StringComparison.OrdinalIgnoreCase))) { return false; }
            _temporaryExits.Add(new TemporaryExit { Exit = exit, ExpiresAt = expiresAt, OnClosed = onClosed });
            RebuildExitCommands();
            return true;
        }

        // Closes every temporary exit whose time is up and runs its close callback. Returns how many were closed.
        public int ExpireTemporaryExits(DateTime now)
        {
            List<TemporaryExit> due = _temporaryExits.Where(t => t.ExpiresAt <= now).ToList();
            if (due.Count == 0) { return 0; }
            foreach (TemporaryExit t in due) { _temporaryExits.Remove(t); }
            RebuildExitCommands();
            foreach (TemporaryExit t in due)
            {
                if (t.OnClosed != null) { t.OnClosed(this, t.Exit); }
            }
            return due.Count;
        }

        [BsonIgnore]
        public CommandSource RoomCommandSource
        {
            get
            {
                if (_roomCommandSource == null)
                {
                    RebuildExitCommands();
                }
                return _roomCommandSource;
            }
        }

        [BsonIgnore]
        public List<Living> Occupants { get { return _occupants; } }

        private CommandSource _roomCommandSource = null;

        private List<Living> _occupants = new List<Living>();

        private List<string[]> _exitAliases = new List<string[]>() {
            {new string[] {"northwest", "nw"}},
            {new string[] {"north", "n"}},
            {new string[] {"northeast", "ne"}},
            {new string[] {"west", "w"}},
            {new string[] {"east", "e"}},
            {new string[] {"southwest", "sw"}},
            {new string[] {"south", "s"}},
            {new string[] {"southeast", "se"}},
            {new string[] {"down", "d"}},
            {new string[] {"up", "u"}}
        };

        private IRoomRepository _roomRepository;

        public Room(IRoomRepository roomRepository)
        {
            _roomRepository = roomRepository;
        }

        public void TellRoom(string message, Living[] exclusionList = null, OutputChannel channel = OutputChannel.Room)
        {
            var recipients = _occupants.ToList();
            if (exclusionList != null)
            {
                recipients = recipients.Where(p => !exclusionList.Contains(p)).ToList();
            }
            foreach (var currentOccupant in recipients)
            {
                currentOccupant.ReceiveMessage(message, channel);
            }
        }

        public void EnterRoom(Living newOccupant, string entranceMessage = null)
        {
            if (string.IsNullOrEmpty(entranceMessage))
            {
                TellRoom(newOccupant.DisplayName + " arrives.");
            }
            else
            {
                TellRoom(entranceMessage);
            }
            _occupants.Add(newOccupant);

            // A room or a living that carries a heartbeat entry joins the heartbeat index (D56) when it is entered, which
            // covers entities that were loaded after the world started.
            MUD.Core.Events.EventDispatcher dispatcher = MUD.Core.Events.EventDispatcher.Current;
            if (dispatcher != null)
            {
                dispatcher.Heartbeats.Track(this);
                dispatcher.Heartbeats.Track(newOccupant);
            }
        }

        public void ExitRoom(Living occupant, string exitMessage = null)
        {
            _occupants.Remove(occupant);
            if (!string.IsNullOrEmpty(exitMessage))
            {
                TellRoom(exitMessage);
            }
        }

        public void RebuildExitCommands()
        {
            _roomCommandSource = new CommandSource();
            string[] aliases;
            foreach (Exit currentExit in AllExits.ToList())
            {
                var keywords = new string[] { currentExit.Name };
                aliases = _exitAliases.FirstOrDefault(s => s.Contains(currentExit.Name.ToLower()));
                if (aliases != null)
                {
                    keywords = aliases;
                }

                _roomCommandSource.AddCommand(new AnonymousCommand()
                {
                    ExitName = currentExit.Name,
                    CommandKeywords = keywords,
                    ParseCommandHandler = ((Living commandIssuer, string input) =>
                        {
                            return new object[] { currentExit };
                        }),
                    DoCommandHandler = ((Living commandIssuer, object[] commandArgs) =>
                    {
                        if (commandArgs[0] != null && commandArgs[0] is Exit)
                        {
                            commandIssuer.MoveToRoom(((Exit)commandArgs[0]).DestinationId, ((Exit)commandArgs[0]).Name);
                        }
                    })
                });
            }
        }

        // Copies authored definition fields (specs/ROOM_FILES.md section 5) from another copy of this room.
        // State (Items, occupants) is untouched.
        public virtual void ApplyDefinition(Room source)
        {
            CopyFrom(source);
            RebuildExitCommands();
        }

        private void CopyFrom(Room source)
        {
            ShortDescription = source.ShortDescription;
            LongDescription = source.LongDescription;
            NightDescription = source.NightDescription;
            Light = source.Light;
            Outside = source.Outside;
            SunsetMessage = source.SunsetMessage;
            SunriseMessage = source.SunriseMessage;
            Handles = source.Handles;
            Adjectives = source.Adjectives;
            Plurals = source.Plurals;
            Components = source.Components;
            Search.ApplyDefinition(source.Search);
            Features = source.Features;
            Behaviors = source.Behaviors;
            Gen = source.Gen;
            Exits = source.Exits;
            Area = source.Area;
            X = source.X;
            Y = source.Y;
            Z = source.Z;
        }

        // The persistence sink for rooms, or null when saves are written synchronously (startup, plain fakes in tests).
        private MUD.Data.IPersistSink Sink
        {
            get
            {
                var snapshots = _roomRepository as MUD.Data.ISnapshotRepository;
                return snapshots == null ? null : snapshots.Sink;
            }
        }

        // Snapshots this room and hands it to the persistence worker (specs/GAME_LOOP.md 8.2a). Game thread only.
        private void Post(MUD.Data.PersistKind kind, MongoDB.Bson.BsonDocument document, MongoDB.Bson.BsonDocument fallback)
        {
            Sink.Post(new MUD.Data.PersistRequest
            {
                Collection = ((MUD.Data.ISnapshotRepository)_roomRepository).CollectionName,
                Id = Id,
                Kind = kind,
                Doc = document,
                Fallback = fallback,
                Reason = kind == MUD.Data.PersistKind.Replace ? "room save" : "room state"
            });
        }

        // The stored document without _id, which a field-level $set cannot change.
        private MongoDB.Bson.BsonDocument WithoutId(MongoDB.Bson.BsonDocument whole)
        {
            var set = new MongoDB.Bson.BsonDocument();
            foreach (var element in whole)
            {
                if (element.Name == "_id") { continue; }
                set[element.Name] = element.Value;
            }
            return set;
        }

        // With a persistence sink this only queues the write and returns true; otherwise it writes now.
        // An existing stored document gets a field-level $set; the whole document is only written when nothing is stored yet.
        public bool Save()
        {
            try
            {
                if (Sink != null && !string.IsNullOrWhiteSpace(Id))
                {
                    var whole = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(this);
                    Post(MUD.Data.PersistKind.SetFields, WithoutId(whole), whole);
                    return true;
                }
                if (string.IsNullOrWhiteSpace(Id))
                {
                    _roomRepository.Insert(this);
                    return true;
                }
                else
                {
                    var whole = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(this);
                    if (_roomRepository.UpdateFields(Id, WithoutId(whole)) || _roomRepository.Update(this))
                    {
                        return true;
                    }
                }
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine("Exception encountered while saving room: " + ex.Message);
            }
            return false;
        }

        // Persists the search component (its cooldown is runtime state, ROOM_FILES 7.4). Call after a reward is found.
        public bool SaveSearchState()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(Id)) { return Save(); }

                var whole = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(this);
                var state = new MongoDB.Bson.BsonDocument("search", whole["search"]);
                if (Sink != null)
                {
                    Post(MUD.Data.PersistKind.SetFields, state, whole);
                    return true;
                }
                if (_roomRepository.UpdateFields(Id, state)) { return true; }
                return Save();
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine("Exception encountered while saving room search state: " + ex.Message);
            }
            return false;
        }

        // The kind adds the stored fields of its own state to a state write (a shop room: its stock). A plain room has none.
        protected virtual void AddStateFields(MongoDB.Bson.BsonDocument state, MongoDB.Bson.BsonDocument whole) { }

        // Write-through of runtime state (Items). Persists only the state fields of the stored document, so
        // authored definition fields are never rewritten from this in-memory copy. Falls back to a whole-document
        // Save() when the room has never been stored. Call after every mutation of Items.
        public bool SaveState()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(Id)) { return Save(); }

                var whole = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(this);
                var state = new MongoDB.Bson.BsonDocument("Items", whole["Items"]);
                AddStateFields(state, whole);
                if (Sink != null)
                {
                    // The worker falls back to replacing the whole document if no stored document matches.
                    Post(MUD.Data.PersistKind.SetFields, state, whole);
                    return true;
                }
                if (_roomRepository.UpdateFields(Id, state)) { return true; }
                return Save();
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine("Exception encountered while saving room state: " + ex.Message);
            }
            return false;
        }

        // The long description followed by each feature's non-empty GetRoomLine(examiner), in Features order.
        // Pieces are separated by a single space so they read as one paragraph.
        private string GetLongDescriptionWithFeatures(Living examiner)
        {
            WorldClock clock = examiner == null || examiner.World == null ? null : examiner.World.WorldClock;
            var parts = new List<string>();
            string description = clock == null ? LongDescription : clock.ForTimeOfDay(LongDescription, NightDescription);
            if (!string.IsNullOrEmpty(description)) { parts.Add(description); }
            if (Features != null)
            {
                parts.AddRange(Features.Where(f => f != null).Select(f => f.GetRoomLine(examiner)).Where(l => !string.IsNullOrEmpty(l)));
            }
            return string.Join(" ", parts);
        }

        public override string Examine(Living examiner)
        {
            // The one place that decides what can be seen: too dark or too bright shows only the sentence (no exits, livings or items).
            // Look, entering a room and admin teleport all come through here; immortals get no exception.
            byte light = EffectiveLight(examiner == null || examiner.World == null ? null : examiner.World.WorldClock);
            if (light < TooDarkBelow) { return TooDarkMessage; }
            if (light > TooBrightAbove) { return TooBrightMessage; }
            string exitLine;
            List<Exit> visibleExits = AllExits.ToList();
            if (visibleExits.Count == 0)
            {
                exitLine = "There are no obvious exits.";
            }
            else if (visibleExits.Count == 1)
            {
                exitLine = "There is one obvious exit: " + visibleExits[0].Name;
            }
            else
            {
                exitLine = string.Format("There are {0} obvious exits: {1}", visibleExits.Count.GetExactNumberText(), visibleExits.Select(e => e.Name).GetListText());
            }
            exitLine = string.Format("%^{0}%^{1}%^{2}%^", EFormatOptions.Green, exitLine, EFormatOptions.Reset) + "\r\n";

            string occupantsLine = null;
            var otherOccupants = _occupants.ToList().Where(p => p != examiner && p.IsVisibleTo(examiner)).ToList();
            if (otherOccupants.Count == 1)
            {
                occupantsLine = otherOccupants.Select(o => o.DisplayName).GetListText() + " is here.\r\n";
            }
            else if (otherOccupants.Count > 1)
            {
                occupantsLine = otherOccupants.Select(o => o.DisplayName).GetListText() + " are here.\r\n";
            }
            if (!string.IsNullOrEmpty(occupantsLine))
            {
                occupantsLine = occupantsLine + "\r\n";
            }

            string itemsLine = null;
            if (Items.Count > 0)
            {
                itemsLine = Items.Select(i => i.ShortDescription).GetListText() + "\r\n";
            }
            if (!string.IsNullOrEmpty(itemsLine))
            {
                itemsLine = itemsLine + "\r\n";
            }

            return ShortDescription + " (" + Id + ")\r\n" + GetLongDescriptionWithFeatures(examiner) + "\r\n" + exitLine + occupantsLine + itemsLine;
        }
    }

}