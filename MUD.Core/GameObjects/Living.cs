using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MUD.CoreApi;
using MUD.Core.Commands;
using MUD.Core.Events;
using MUD.Core.Formatting;
using MUD.Core.Mastery;
using MUD.Core.Skills;
using MUD.Core.Spells;
using MUD.Core.Wounds;

namespace MUD.Core.GameObjects
{
    public class Living : GameObject, MUD.Core.Behaviors.IBehaviorHolder
    {
        // Behavior entries (owner decisions D5, D53): stored as the embedded array "behaviors", on players and NPCs.
        // Not dispatched yet.
        [BsonElement("behaviors")]
        public List<MUD.Core.Behaviors.BehaviorRef> Behaviors
        {
            // Never null, including for a stored document that has no behaviors element.
            get { return _behaviors ?? (_behaviors = new List<MUD.Core.Behaviors.BehaviorRef>()); }
            set { _behaviors = value; }
        }

        private List<MUD.Core.Behaviors.BehaviorRef> _behaviors;

        // Creator and admin roles (owner decisions D45, G30): the core component "roles", stored as the embedded
        // document "roles": { creator, admin, currentDirectory }. The website reads creator and admin from it.
        [BsonElement("roles")]
        public MUD.Core.Components.Roles Roles
        {
            // Never null, including for a stored document that has no roles element.
            get { return _roles ?? (_roles = new MUD.Core.Components.Roles()); }
            set { _roles = value; }
        }

        private MUD.Core.Components.Roles _roles;

        // ---- Vitals, experience and ability scores (specs/ARCHITECTURE_V2.md, "Vitals and conditions"; specs/WOUNDS.md) ----
        // The maximums are stored. The current values are DERIVED and never stored: the maximum minus the sum of the effects of the active
        // wounds, kept within 0..the maximum (specs/WOUNDS.md section 4). A stored document that still carries Health, Stamina or Alacrity
        // loads (extra elements are ignored) and the values are dropped when it is next written.
        // A stored document without the maximums must get the defaults, not zero: the driver would otherwise fill
        // default(T), so each property carries [BsonDefaultValue] (which the class map applies for a missing element). Setters clamp rather than throw: a Max is kept within 1..1000,
        // experience at 0 or more. Ability scores are bytes, so 0..255 by type.
        public const short VitalScale = 1000;
        public const byte DefaultAbilityScore = 10;

        private short _maxHealth = VitalScale, _maxStamina = VitalScale, _maxAlacrity = VitalScale;
        private long _experience;

        private static short ClampMax(short value) { return value < 1 ? (short)1 : value > VitalScale ? VitalScale : value; }

        [BsonDefaultValue((short)1000)]
        public short MaxHealth { get { return _maxHealth; } set { _maxHealth = ClampMax(value); } }
        [BsonIgnore]
        public short Health { get { return Vital(_maxHealth, type => type.Health); } }
        [BsonDefaultValue((short)1000)]
        public short MaxStamina { get { return _maxStamina; } set { _maxStamina = ClampMax(value); } }
        // Fatigue, as `score` calls it.
        [BsonIgnore]
        public short Stamina { get { return Vital(_maxStamina, type => type.Fatigue); } }
        [BsonDefaultValue((short)1000)]
        public short MaxAlacrity { get { return _maxAlacrity; } set { _maxAlacrity = ClampMax(value); } }
        [BsonIgnore]
        public short Alacrity { get { return (short)Math.Max(0, Vital(_maxAlacrity, type => type.Alacrity) - AlacritySpent); } }

        // ---- Spent alacrity (specs/SPELLS.md section 3) ----
        // What casting has spent and not yet got back: taken off the derived Alacrity, and it comes back by AlacrityRecoveredPerHeartbeat each
        // heartbeat (chosen). Stored as "alacritySpent", omitted at 0.
        public const int AlacrityRecoveredPerHeartbeat = 10;

        private int _alacritySpent;

        [BsonElement("alacritySpent")]
        [BsonIgnoreIfDefault]
        public int AlacritySpent { get { return _alacritySpent; } set { _alacritySpent = value < 0 ? 0 : value; } }

        public void SpendAlacrity(int amount)
        {
            AlacritySpent += amount;
            TrackNpcClock();
        }

        /// <summary>One heartbeat of spent alacrity: AlacrityRecoveredPerHeartbeat comes back, down to 0.</summary>
        public void AgeAlacrity()
        {
            if (AlacritySpent > 0) { AlacritySpent = Math.Max(0, AlacritySpent - AlacrityRecoveredPerHeartbeat); }
        }

        // An NPC is not visited by the world's heartbeat, so an NPC with something to age is put on the list the world does visit (WoundedNpcs).
        private void TrackNpcClock()
        {
            if (this is NPC && _world != null && _world.WoundedNpcs != null) { _world.WoundedNpcs.Track((NPC)this); }
        }

        // ---- Casting (specs/SPELLS.md section 3) ----
        // The cast in progress, or null. Runtime only. One at a time.
        [BsonIgnore]
        public SpellCast Casting { get; set; }

        /// <summary>Starts casting the spell at the target (null when the spell has no target). The cast command has checked and charged the caster.</summary>
        public void BeginCasting(Spell spell, GameObject target)
        {
            Casting = new SpellCast(this, spell, target);
            TrackNpcClock();
            Casting.Begin();
        }

        /// <summary>One heartbeat of the cast in progress, if any.</summary>
        public void AgeCasting()
        {
            if (Casting != null) { Casting.Beat(); }
        }

        /// <summary>Ends the cast in progress and tells the caster why ("you moved"). Nothing is refunded: the alacrity is gone and no component was taken yet. With no cast in progress nothing happens.</summary>
        public void InterruptCasting(string reason)
        {
            if (Casting == null) { return; }
            Spell spell = Casting.Spell;
            Casting = null;
            ReceiveMessage(string.Format("Your {0} spell is interrupted because {1}.", spell.DisplayName, reason));
        }

        // ---- Wounds (specs/WOUNDS.md) ----
        // The active wounds, stored with the living ("wounds"); none stored reads as empty. A wound whose type is not in the wound library
        // contributes nothing and is dropped at the next heartbeat.
        [BsonElement("wounds")]
        public List<Wound> Wounds { get { return _wounds ?? (_wounds = new List<Wound>()); } set { _wounds = value; } }
        private List<Wound> _wounds;

        // ---- Skills (specs/SKILLS.md) ----
        // The skill levels. Stored as the document "skills" (skill key to level), omitted when none was given; a stored
        // document without it, or with null, loads empty and every skill reads 0.
        [BsonIgnore]
        public SkillLevels Skills { get { return _skills ?? (_skills = new SkillLevels()); } }
        private SkillLevels _skills;

        [BsonElement("skills")]
        public Dictionary<string, int> StoredSkills { get { return Skills.ToStored(); } set { _skills = SkillLevels.FromStored(value); } }
        public bool ShouldSerializeStoredSkills() { return !Skills.IsEmpty; }

        // ---- Known spells (specs/SPELLS.md section 2) ----
        // The keys of the spells this living knows, in the order learned. Stored with the living as "knownSpells", omitted when empty; none stored reads as empty.
        [BsonElement("knownSpells")]
        public string[] KnownSpells { get { return _knownSpells ?? (_knownSpells = new string[0]); } set { _knownSpells = value ?? new string[0]; } }
        private string[] _knownSpells;
        public bool ShouldSerializeKnownSpells() { return KnownSpells.Length > 0; }

        /// <summary>Adds a spell key at the end of the list. A key already in the list is left alone. True when it was added.</summary>
        public bool LearnSpell(string key)
        {
            if (KnownSpells.Contains(key)) { return false; }
            KnownSpells = KnownSpells.Concat(new[] { key }).ToArray();
            return true;
        }

        // ---- Timed skill modifiers (specs/SKILLS.md 3.8) ----
        // Stored with the living like the wounds ("modifiers"); none stored reads as empty.
        [BsonElement("modifiers")]
        public List<SkillModifier> SkillModifiers { get { return _skillModifiers ?? (_skillModifiers = new List<SkillModifier>()); } set { _skillModifiers = value; } }
        private List<SkillModifier> _skillModifiers;
        public bool ShouldSerializeSkillModifiers() { return SkillModifiers.Count > 0; }

        /// <summary>The one entry point to add a timed modifier: the signed amount applies to the skill for the given heartbeats. Each add is its own entry, so adds stack.</summary>
        public void AddSkillModifier(string source, Skill skill, int amount, int beats)
        {
            SkillModifiers.Add(new SkillModifier { Source = source, Skill = skill.Key, Amount = amount, Remaining = beats });
            if (this is NPC && _world != null && _world.WoundedNpcs != null) { _world.WoundedNpcs.Track((NPC)this); }
        }

        /// <summary>The one read of a skill level for effects and display: the stored level plus the active modifiers for it, never below 0. The stored level is not changed.</summary>
        public int EffectiveSkill(Skill skill)
        {
            long level = Skills.Get(skill);
            foreach (SkillModifier modifier in SkillModifiers) { if (modifier.Skill == skill.Key) { level += modifier.Amount; } }
            return level < 0 ? 0 : level > int.MaxValue ? int.MaxValue : (int)level;
        }

        /// <summary>One heartbeat of the modifiers, on the wound clock: each has one fewer beat left and at zero it is removed.</summary>
        public void AgeSkillModifiers()
        {
            foreach (SkillModifier modifier in SkillModifiers.ToList())
            {
                modifier.Remaining--;
                if (modifier.Remaining <= 0) { SkillModifiers.Remove(modifier); }
            }
        }

        // ---- Mastery (specs/SKILLS.md section 4) ----
        // Mastery scores, 0 to 1000 per mastery key. Stored as the document "mastery" (key to score), omitted when none was given;
        // a stored document without it, or with null, loads empty and every mastery reads 0.
        [BsonIgnore]
        public MasteryScores Mastery { get { return _mastery ?? (_mastery = new MasteryScores()); } }
        private MasteryScores _mastery;

        [BsonElement("mastery")]
        public Dictionary<string, int> StoredMastery { get { return Mastery.ToStored(); } set { _mastery = MasteryScores.FromStored(value); } }
        public bool ShouldSerializeStoredMastery() { return !Mastery.IsEmpty; }

        private short Vital(short max, Func<WoundType, short> effect)
        {
            int value = max;
            WoundLibrary library = _world == null ? null : _world.WoundTypes;
            // A living without wounds never consults the library.
            if (library != null && Wounds.Count > 0)
            {
                foreach (Wound wound in Wounds.ToList())
                {
                    WoundType type = library.Get(wound.Type);
                    if (type != null) { value += effect(type); }
                }
            }
            return (short)(value < 0 ? 0 : value > max ? max : value);
        }

        /// <summary>Adds a wound of the type with its full duration. Adding the same type again stacks: each wound lasts its own time.</summary>
        public void AddWound(WoundType type)
        {
            Wounds.Add(new Wound { Type = type.Id, Remaining = type.Duration });
            if (this is NPC && _world != null && _world.WoundedNpcs != null) { _world.WoundedNpcs.Track((NPC)this); }
        }

        /// <summary>
        /// One heartbeat of this living's wounds (specs/WOUNDS.md section 5). For each active wound in the order they were added: when its type
        /// names a per-heartbeat wound, one wound of that type is added (not aged in this heartbeat); its remaining time goes down by one; at
        /// zero it is removed and the living is told it healed. A wound whose type no longer exists is removed without a word.
        /// </summary>
        public void AgeWounds()
        {
            if (Wounds.Count == 0) { return; }
            WoundLibrary library = _world == null ? null : _world.WoundTypes;
            foreach (Wound wound in Wounds.ToList())
            {
                WoundType type = library == null ? null : library.Get(wound.Type);
                if (type == null) { Wounds.Remove(wound); continue; }
                WoundType bleed = type.PerHeartbeat == null ? null : library.Get(type.PerHeartbeat);
                if (bleed != null) { Wounds.Add(new Wound { Type = bleed.Id, Remaining = bleed.Duration }); }
                wound.Remaining--;
                if (wound.Remaining > 0) { continue; }
                Wounds.Remove(wound);
                if (type.Messages.Healed.Length > 0) { ReceiveMessage(type.Messages.Healed); }
            }
            CheckDeath();
        }

        // ---- Death (specs/WOUNDS.md section 10) ----
        // Stored flag, omitted when false so stored livings load unchanged. Only CheckDeath sets it and `raise` clears it.
        [BsonElement("dead")]
        [BsonIgnoreIfDefault]
        public bool Dead { get; set; }

        /// <summary>The one place that decides death: a living that is not dead and whose derived Health is 0 dies. Called after a combat round and after the wound clock.</summary>
        public void CheckDeath()
        {
            if (Dead || Health > 0) { return; }
            Die();
        }

        /// <summary>Marks the living dead, tells it and its room, ends its fights and puts a corpse in its room. An NPC also leaves the world (NPC.Die).</summary>
        protected virtual void Die()
        {
            Dead = true;
            ReceiveMessage("You have died.");
            Room room = CurrentLocation;
            if (room != null) { room.TellRoom(SentenceName + " dies.", new Living[] { this }); }
            if (_world != null && _world.Combat != null) { _world.Combat.EndFightsOf(this); }
            if (room != null)
            {
                room.Items.Add(new InventoryItem { ShortDescription = "corpse" });
                room.SaveState();
            }
        }

        [BsonDefaultValue((long)0)]
        public long Experience { get { return _experience; } set { _experience = value < 0 ? 0 : value; } }

        [BsonDefaultValue((byte)10)]
        public byte Strength { get; set; } = DefaultAbilityScore;
        [BsonDefaultValue((byte)10)]
        public byte Dexterity { get; set; } = DefaultAbilityScore;
        [BsonDefaultValue((byte)10)]
        public byte Intelligence { get; set; } = DefaultAbilityScore;
        [BsonDefaultValue((byte)10)]
        public byte Wisdom { get; set; } = DefaultAbilityScore;
        [BsonDefaultValue((byte)10)]
        public byte Constitution { get; set; } = DefaultAbilityScore;
        [BsonDefaultValue((byte)10)]
        public byte Charisma { get; set; } = DefaultAbilityScore;

        protected Room _currentLocation;

        protected World _world;

        public string Gender { get; set; }

        public string Race { get; set; }

        /// <summary>The living's short description with its first letter capitalised, for the start of a sentence.</summary>
        /// <summary>The living's short description followed by (dead) when it is dead: the name as shown to others and to itself.</summary>
        [BsonIgnore]
        public string DisplayName { get { return ShortDescription + DeadMark; } }

        /// <summary>DisplayName with its first letter capitalised, for the start of a sentence.</summary>
        [BsonIgnore]
        public string SentenceDisplayName { get { return SentenceName + DeadMark; } }

        /// <summary>' (dead)' for a dead living, else nothing. A player's name (who, chat) takes this after PlayerName.</summary>
        [BsonIgnore]
        public string DeadMark { get { return Dead ? " (dead)" : string.Empty; } }

        [BsonIgnore]
        public string SentenceName { get { return string.IsNullOrEmpty(ShortDescription) ? ShortDescription : char.ToUpper(ShortDescription[0]) + ShortDescription.Substring(1); } }

        public string CurrentLocationId { get; set; }

        public string Class { get; set; }

        // The name of the guild this living belongs to (owner request 2026-12-01); null means none. Stored as the optional field
        // "guild", omitted when none, so documents written before it existed load unchanged. Setting trims and turns empty into none;
        // what a guild name may contain is GuildName's rule, applied where a person enters one (the admin API).
        [BsonElement("guild")]
        [BsonIgnoreIfNull]
        public string Guild { get { return _guild; } set { _guild = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); } }
        private string _guild;

        // The command words this living knows, in the order they were learned. Commands of the category Learned are matched only against this
        // list (Living.ResolveCommand). Stored with the living as "KnownCommands"; none stored (or a stored null) reads as empty.
        public string[] KnownCommands { get { return _knownCommands ?? (_knownCommands = new string[0]); } set { _knownCommands = value ?? new string[0]; } }
        private string[] _knownCommands;

        /// <summary>Adds a command word at the end of the list. A word already in the list is left alone. True when it was added.</summary>
        public bool LearnCommand(string word)
        {
            if (KnownCommands.Contains(word)) { return false; }
            KnownCommands = KnownCommands.Concat(new[] { word }).ToArray();
            return true;
        }

        public List<InventoryItem> Inventory { get { return _inventory ?? (_inventory = new List<InventoryItem>()); } set { _inventory = value; } }
        private List<InventoryItem> _inventory;

        public List<InventoryItem> WornItems { get { return _wornItems ?? (_wornItems = new List<InventoryItem>()); } set { _wornItems = value; } }
        private List<InventoryItem> _wornItems;

        // Held items: each entry is an item and the grip it is held with (one item per hand; a two-handed item is one entry, Both).
        public List<HeldItem> HeldItems { get { return _heldItems ?? (_heldItems = new List<HeldItem>()); } set { _heldItems = value; } }
        private List<HeldItem> _heldItems;

        // The weapons that are part of this living (specs/COMBAT.md "Innate weapons"): fists and feet unless set otherwise (InnateWeapon.CreateDefaults, the one
        // place the default lives; a future race will replace it, an NPC template replaces it now). Not items: never in the inventory, held, worn, weighed, listed
        // or matched. Not stored with the living: players always have the default, and an NPC gets its list from its template when it is made.
        [BsonIgnore]
        public List<MUD.Core.Fighting.InnateWeapon> InnateWeapons { get { return _innateWeapons ?? (_innateWeapons = MUD.Core.Fighting.InnateWeapon.CreateDefaults()); } set { _innateWeapons = value; } }
        private List<MUD.Core.Fighting.InnateWeapon> _innateWeapons;

        // The defensive stance (specs/COMBAT.md R2): dodge, parry or block. Stored as "stance", omitted when dodge; an unknown stored word reads dodge.
        [BsonIgnore]
        public MUD.Core.Fighting.Stance Stance { get { return MUD.Core.Fighting.Stance.Find(StoredStance) ?? MUD.Core.Fighting.Stance.Dodge; } set { StoredStance = value.Name; } }

        [BsonElement("stance")]
        public string StoredStance { get; set; }

        public bool ShouldSerializeStoredStance() { return Stance != MUD.Core.Fighting.Stance.Dodge; }

        // The hand an item goes to first when none is named. Stored; a document without it loads as Right. Nothing changes it yet.
        [BsonRepresentation(BsonType.String)]
        [BsonDefaultValue(Hand.Right)]
        public Hand DominantHand { get; set; } = Hand.Right;

        // The most a living may carry, hold and wear together, in units of 0.1 oz (40 lb). Only get enforces it (specs/LIVING_STATS.md).
        public const int MaxCarriedWeight = 6400;

        [BsonIgnore]
        public int CarriedWeight
        {
            get { return ItemsOnPerson().Sum(item => item.TotalWeight); }
        }

        // Everything on this living: carried, then held, then worn. The contents of a container are not on the person (specs/ITEM_KINDS.md rule 10).
        public IEnumerable<InventoryItem> ItemsOnPerson()
        {
            return Inventory.Concat(HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item)).Concat(WornItems);
        }

        public bool IsOnPerson(InventoryItem item)
        {
            return ItemsOnPerson().Contains(item);
        }

        // Takes the item off this living wherever it is (carried, held or worn), e.g. when it is used up. True when it was there.
        public bool RemoveFromPerson(InventoryItem item)
        {
            return Inventory.Remove(item) || WornItems.Remove(item) || HeldItems.RemoveAll(h => h != null && ReferenceEquals(h.Item, item)) > 0;
        }

        public bool CanCarryMore(InventoryItem item)
        {
            return CarriedWeight + item.TotalWeight <= MaxCarriedWeight;
        }

        // The entry holding something in the given hand, or null (a two-handed item is in both).
        public HeldItem HeldIn(Hand hand)
        {
            return HeldItems.FirstOrDefault(h => h != null && h.Occupies(hand));
        }

        // The Holding, Wearing and Carrying lines (each omitted when empty), one per line; empty when the living has nothing.
        // Inventory and looking at a living show this same text.
        public string DescribeBelongings()
        {
            var lines = new List<string>();
            var held = HeldItems.Where(h => h != null && h.Item != null).ToList();
            if (held.Count > 0) { lines.Add("Holding: " + held.Select(h => string.Format("{0} ({1})", Named(h.Item), HandText(h.Grip))).GetListText()); }
            if (WornItems.Count > 0) { lines.Add("Wearing: " + WornItems.Select(Named).GetListText()); }
            if (Inventory.Count > 0) { lines.Add("Carrying: " + Inventory.Select(Named).GetListText()); }
            return string.Join("\r\n", lines);
        }

        private static string Named(InventoryItem item)
        {
            return item.ShortDescription.GetArticle() + " " + item.ShortDescription;
        }

        private static string HandText(Grip grip)
        {
            return grip == Grip.Both ? "both hands" : grip == Grip.Right ? "right hand" : "left hand";
        }

        // Game time before which this living may not act (see CommandQueue). Replaces the old IsBusy flag.
        [BsonIgnore]
        public System.DateTime NextActionAt { get; set; } = System.DateTime.MinValue;

        [BsonIgnore]
        public Room CurrentLocation
        {
            get
            {
                if (_currentLocation == null && !string.IsNullOrWhiteSpace(CurrentLocationId))
                {
                    _currentLocation = _world.GetRoom(CurrentLocationId);
                }
                return _currentLocation;
            }
            set { _currentLocation = value; } // Maybe make this private so we have to load via ID?
        }

        // The world this living belongs to (the clone command makes an NPC for the creator's world).
        [BsonIgnore]
        public World World { get { return _world; } }

        public Living(World world)
        {
            _world = world;
        }

        public virtual void ReceiveMessage(string message) { }

        // The room with the given key, or null. For behaviors that need a room other than the one the living is in.
        public Room FindRoom(string roomId)
        {
            return _world == null ? null : _world.GetRoom(roomId);
        }

        /// <summary>
        /// Delivers a message tagged with an output channel. By default it is the same as the untagged
        /// ReceiveMessage(string), so a Living that only overrides that method still receives every message.
        /// Untagged messages are on the System channel.
        /// </summary>
        public virtual void ReceiveMessage(string message, OutputChannel channel)
        {
            // The channel is carried to the one-argument method (which subclasses override) for the duration of the call.
            OutputChannel previousChannel = _deliveryChannel;
            _deliveryChannel = channel;
            try { ReceiveMessage(message); }
            finally { _deliveryChannel = previousChannel; }
        }

        private OutputChannel _deliveryChannel = OutputChannel.System;

        /// <summary>The channel of the message being delivered by ReceiveMessage right now; System for untagged messages.</summary>
        [BsonIgnore]
        protected OutputChannel DeliveryChannel { get { return _deliveryChannel; } }

        public virtual void DoHeartbeat()
        {
            AgeWounds();
            AgeSkillModifiers();
            AgeAlacrity();
            AgeCasting();
            // Delivers this living's own heartbeat entries through the dispatcher: each is resolved by (Module, Type), and
            // an entry nothing is registered for is dormant, skipped and counted (D10, D60). The world calls this for
            // every player; other entities with an entry are reached through the heartbeat index (D56). Without a bound
            // dispatcher (tests, tools) a throwaway one with the in-process registry does the same work.
            if (!MUD.Core.Events.EventDispatcher.HasEntry(this, MUD.Core.Behaviors.BehaviorHooks.Heartbeat)) { return; }
            (MUD.Core.Events.EventDispatcher.Current ?? new MUD.Core.Events.EventDispatcher(log: message => { })).DeliverHeartbeat(this);
        }

        public override string Examine()
        {
            return string.Format("Here stands {0}, a prime example of {1} {2}.", DisplayName, Race.GetArticle(), Race);
        }

        // The description, then what the living is holding, wearing and carrying.
        public override string Examine(Living examiner)
        {
            string belongings = DescribeBelongings();
            return belongings.Length == 0 ? Examine() : Examine() + "\r\n" + belongings;
        }

        // Hidden state (specs/STEALTH.md): runtime only, never stored.
        private Concealment _concealment;

        [BsonIgnore]
        private Concealment Concealment { get { return _concealment ?? (_concealment = new Concealment(this)); } }

        [BsonIgnore]
        public bool IsHidden { get { return Concealment.IsHidden; } }

        /// <summary>Goes into hiding (no message). False when already hidden.</summary>
        public bool Hide() { return Concealment.Conceal(); }

        /// <summary>Comes out of hiding. When it was hidden, the living is told (unless quietly) and true is returned.</summary>
        public bool Reveal(bool tellTheLiving = true)
        {
            if (!Concealment.Reveal()) { return false; }
            if (tellTheLiving) { ReceiveMessage(NoLongerHiddenMessage); }
            return true;
        }

        public const string NoLongerHiddenMessage = "You are no longer hidden.";

        /// <summary>False when this living is hidden and the viewer is somebody else.</summary>
        public bool IsVisibleTo(Living viewer) { return Concealment.IsVisibleTo(viewer); }

        // seeHidden is for the creator tools, which must find everyone (specs/STEALTH.md); players never pass it.
        public GameObject[] MatchObjects(string input, bool includeInventory = true, bool includeRoomItems = true, bool includeRoomOccupants = true, bool includeRoomFeatures = true, bool seeHidden = false)
        {
            List<GameObject> searchList = new List<GameObject>();
            if (includeInventory) { searchList.AddRange(ItemsOnPerson()); }// Check everything on the living: carried, held and worn
            if (includeRoomItems) { searchList.AddRange(CurrentLocation.Items ?? new List<InventoryItem>()); }// Check inventory of items in the living's inventory
            if (includeRoomOccupants) { searchList.AddRange((CurrentLocation.Occupants ?? new List<Living>()).Where(o => seeHidden || o.IsVisibleTo(this))); }// Check the living occupants of the current room
            if (includeRoomFeatures) { searchList.AddRange(CurrentLocation.Features ?? new List<Feature>()); }// Check the features of the current room

            return Match(input, searchList);
        }

        // The same matching as MatchObjects (quantity, plurals, ordinal) over only the given items: wear and wield look at the carried
        // list, remove at the worn list, lower at the held items.
        public static GameObject[] MatchAmong(string input, IEnumerable<GameObject> candidates)
        {
            return Match(input, candidates.ToList());
        }

        private static GameObject[] Match(string input, List<GameObject> searchList)
        {
            // Trim whitespace.
            input = input.Trim().ToLower();

            // support adding a number at the start - so "2 swords" would get the first 2 swords in the room.
            int? quantity = null;
            if (input.Contains(" "))
            {
                var quantityMatches = Regex.Match(input, "^(\\d+) (.*)$");
                if (quantityMatches.Success)
                {
                    quantity = int.Parse(quantityMatches.Groups[1].Value);
                    input = Regex.Replace(input, "^(\\d+) (.*)$", "$2");
                }
            }

            // Support adding a number at the end - so "sword 2" would get the second sword in the room.
            int? ordinalValue = null;
            if (input.Contains(" "))
            {
                var ordinalMatches = Regex.Match(input, "^(.*) (\\d+)$");
                if (ordinalMatches.Success)
                {
                    ordinalValue = int.Parse(ordinalMatches.Groups[2].Value);
                    input = Regex.Replace(input, "^(.*) (\\d+)$", "$1");
                }
            }

            // Return all (or quantity of) the things that match on plurals.
            GameObject[] matches = searchList.Where(g => g.IsPluralMatchForString(input)).ToArray();
            if (matches != null && matches.Length >= 1)
            {
                if (quantity != null && quantity.Value <= matches.Count())
                {
                    return matches.Take(quantity.Value).ToArray(); // Return first quantity matches
                }
                else
                {
                    return matches; // Return all plural matches
                }
            }

            // If nothing matches on plurals, return the first (or ordinal) item that matches otherwise.
            matches = searchList.Where(g => g.IsMatchForString(input)).ToArray();

            if (ordinalValue != null && ordinalValue < matches.Count())
            {
                return new GameObject[] { matches[ordinalValue.Value] }; // Return the ordinalValue-th match
            }

            return matches; // Return all singular matches
        }

        public void MoveToRoom(string roomIdToEnter, string viaExitName = null)
        {
            var roomToEnter = _world.GetRoom(roomIdToEnter);
            if (roomToEnter == null)
            {
                ReceiveMessage("The way is blocked.");
                return;
            }

            MoveToRoom(roomToEnter, string.Format("{0} leaves.", this.DisplayName), null, "walk", viaExitName);
        }

        // ---- Parking while a Before chain runs (CORE_API 2.3; owner decisions D15, D62) ----
        //
        // While a Before chain waits, the living is parked: CommandQueue holds its further commands ("Command queued."),
        // but it still receives output and can still be targeted, killed, moved or made to quit. "stop" ends the wait
        // unless the commit has begun (the commit is one synchronous step on the game thread, so a stop can only arrive
        // before it). Game thread only.
        private readonly List<BeforeChain> _waitingChains = new List<BeforeChain>();

        [BsonIgnore]
        public bool IsParked { get { return _waitingChains.Count > 0; } }

        internal void RegisterWaitingChain(BeforeChain chain)
        {
            _waitingChains.Add(chain);
        }

        internal void UnregisterWaitingChain(BeforeChain chain)
        {
            _waitingChains.Remove(chain);
        }

        // Ends every Before chain this living is waiting on; each chain's completion step then runs with a Cancelled
        // result. Returns how many were cancelled.
        public int CancelWaitingChains()
        {
            if (_waitingChains.Count == 0) { return 0; }
            BeforeChain[] waiting = _waitingChains.ToArray();
            foreach (BeforeChain chain in waiting) { chain.Cancel(); }
            return waiting.Length;
        }

        // Starts a Before chain on the world's dispatcher and parks this living while it waits. afterwards runs exactly
        // once: inline when the answer is immediate, otherwise later on the game thread (parking has ended by then).
        internal void RunBefore(string eventName, IReadOnlyList<EventParty> parties, IReadOnlyDictionary<string, object> payload, bool sequential, Action<BeforeOutcome> afterwards)
        {
            RunBefore(onComplete => _world.Events.BeginBefore(eventName, parties, payload, sequential, onComplete), afterwards);
        }

        // The same parking for a chain the caller starts itself (a module command's proxy starts its chain with BeginBeforeFor).
        internal void RunBefore(Func<Action<BeforeOutcome>, BeforeChain> begin, Action<BeforeOutcome> afterwards)
        {
            BeforeChain chain = null;
            chain = begin(outcome =>
            {
                if (chain != null) { _waitingChains.Remove(chain); }
                afterwards(outcome);
            });
            if (chain != null && !chain.IsComplete) { _waitingChains.Add(chain); }
        }

        private const string NoLongerPossibleMessage = "Things changed while you waited, so you did not do that.";

        /// <summary>
        /// Moves to an already resolved room. A null entranceMessage uses the room's default arrival message.
        ///
        /// One entity.move event covers leaving and entering (D4). When the mover, the room being left or the room being
        /// entered carries a living.exit or living.enter entry (D54), the move is a Before chain: the mover is parked,
        /// every handler is waited for, any Deny vetoes, and the first Deny to arrive gives the message (D6, D7, D15). If
        /// all allow, the move is re-validated (still online, still in the room it left, exit still present) and then
        /// committed, followed by After notifications. With no entries anywhere the move happens at once, as before.
        /// </summary>
        public void MoveToRoom(Room roomToEnter, string exitMessage, string entranceMessage, string reason = "walk", string viaExitName = null)
        {
            Room fromRoom = CurrentLocation;
            EventDispatcher dispatcher = _world == null ? null : _world.Events;
            bool hooked = dispatcher != null
                && (EventDispatcher.HasEntry(this, MUD.Core.Behaviors.BehaviorHooks.LivingExit)
                    || EventDispatcher.HasEntry(this, MUD.Core.Behaviors.BehaviorHooks.LivingEnter)
                    || EventDispatcher.HasEntry(fromRoom, MUD.Core.Behaviors.BehaviorHooks.LivingExit)
                    || EventDispatcher.HasEntry(roomToEnter, MUD.Core.Behaviors.BehaviorHooks.LivingEnter));

            if (!hooked)
            {
                CommitMove(fromRoom, roomToEnter, exitMessage, entranceMessage);
                AnnounceMove(dispatcher, false, fromRoom, roomToEnter, reason, viaExitName);
                return;
            }

            RunBefore(EventNames.EntityMove, MoveParties(fromRoom, roomToEnter), MovePayload(fromRoom, roomToEnter, reason, viaExitName), false, outcome =>
            {
                switch (outcome.Result)
                {
                    case BeforeResult.Allowed:
                        if (!StillCanMove(fromRoom, roomToEnter, viaExitName)) { ReceiveMessage(NoLongerPossibleMessage); return; }
                        CommitMove(fromRoom, roomToEnter, exitMessage, entranceMessage);
                        AnnounceMove(dispatcher, true, fromRoom, roomToEnter, reason, viaExitName);
                        break;
                    case BeforeResult.Denied:
                        ReceiveMessage(string.IsNullOrEmpty(outcome.Message) ? "Something stops you." : outcome.Message);
                        break;
                    case BeforeResult.Cancelled:
                        ReceiveMessage("You stop.");
                        break;
                    default:
                        ReceiveMessage("Something stops you.");
                        break;
                }
            });
        }

        // The re-validation step before commit (D15, D62): the world may have changed while the chain waited.
        private bool StillCanMove(Room fromRoom, Room toRoom, string viaExitName)
        {
            var player = this as Player;
            if (player != null && player.ConnectionStatus == PlayerConnectionStatuses.Offline) { return false; }
            if (!ReferenceEquals(CurrentLocation, fromRoom)) { return false; }
            if (viaExitName != null)
            {
                if (fromRoom == null || fromRoom.Exits == null) { return false; }
                if (!fromRoom.AllExits.Any(e => e != null && string.Equals(e.Name, viaExitName, System.StringComparison.OrdinalIgnoreCase) && e.DestinationId == toRoom.Id)) { return false; }
            }
            return true;
        }

        private void CommitMove(Room fromRoom, Room roomToEnter, string exitMessage, string entranceMessage)
        {
            Reveal(); // moving ends hiding, before the others hear the leave message (specs/STEALTH.md)
            InterruptCasting("you moved");
            if (fromRoom != null)
            {
                fromRoom.ExitRoom(this, exitMessage);
            }

            CurrentLocation = roomToEnter;
            CurrentLocationId = roomToEnter.Id;

            roomToEnter.EnterRoom(this, entranceMessage);
            ReceiveMessage(roomToEnter.Examine(this));
        }

        // How a mover's own entries are matched (D54): the mover is a party under BOTH hooks, because it both leaves one
        // room and enters another. The room being left is consulted under living.exit and the room being entered under
        // living.enter. The event stays one entity.move (D4); a Deny from any of them vetoes the whole move (D6).
        private static readonly string[] MoverHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingExit, MUD.Core.Behaviors.BehaviorHooks.LivingEnter };
        private static readonly string[] ExitHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingExit };
        private static readonly string[] EnterHooks = { MUD.Core.Behaviors.BehaviorHooks.LivingEnter };

        private List<EventParty> MoveParties(Room fromRoom, Room toRoom)
        {
            var parties = new List<EventParty>(3) { new EventParty("mover", this, MoverHooks) };
            if (fromRoom != null) { parties.Add(new EventParty("from", fromRoom, ExitHooks)); }
            parties.Add(new EventParty("to", toRoom, EnterHooks));
            return parties;
        }

        private static Dictionary<string, object> MovePayload(Room fromRoom, Room toRoom, string reason, string viaExitName)
        {
            return new Dictionary<string, object>
            {
                { "from", fromRoom == null ? null : fromRoom.Id },
                { "to", toRoom.Id },
                { "via_exit", viaExitName },
                { "reason", reason }
            };
        }

        // The After phase: notifications to the mover and both rooms. Nothing is built unless a party carries an entry or
        // an observer is listening.
        private void AnnounceMove(EventDispatcher dispatcher, bool hooked, Room fromRoom, Room toRoom, string reason, string viaExitName)
        {
            if (dispatcher == null) { return; }
            if (!hooked && !dispatcher.WantsChangeEvents) { return; }
            dispatcher.EmitAfter(EventNames.EntityMove, MoveParties(fromRoom, toRoom), MovePayload(fromRoom, toRoom, reason, viaExitName));
        }

        /// <summary>
        /// Moves items between this living's room and inventory for get and drop (event item.move, hooks item.take and
        /// item.drop, D3, D54). commit does the move and returns the objects it really moved. When the living, an item or
        /// the room carries an entry for the hook, each item runs its own Before chain (all waited for together, any Deny
        /// keeps that item where it is), the living is parked meanwhile, and commit only gets the items that were allowed
        /// and are still worth moving; otherwise commit runs at once with every item, as before.
        /// </summary>
        internal void MoveItemsThrough(string hook, string reason, IList<InventoryItem> items, Func<IList<InventoryItem>, IList<GameObject>> commit)
        {
            Room room = CurrentLocation;
            EventDispatcher dispatcher = _world == null ? null : _world.Events;
            bool hooked = dispatcher != null && (EventDispatcher.HasEntry(this, hook) || EventDispatcher.HasEntry(room, hook));
            for (int index = 0; dispatcher != null && !hooked && index < items.Count; index++)
            {
                hooked = EventDispatcher.HasEntry(items[index], hook);
            }

            if (!hooked)
            {
                IList<GameObject> movedNow = commit(items);
                AnnounceItemMoves(dispatcher, false, hook, reason, room, movedNow);
                return;
            }

            var allowed = new List<InventoryItem>();
            var denials = new List<string>();
            int remaining = items.Count;
            bool cancelled = false;
            Action finish = () =>
            {
                if (cancelled) { ReceiveMessage("You stop."); return; }
                var player = this as Player;
                if ((player != null && player.ConnectionStatus == PlayerConnectionStatuses.Offline) || !ReferenceEquals(CurrentLocation, room))
                {
                    ReceiveMessage(NoLongerPossibleMessage);
                    return;
                }
                foreach (string denial in denials) { ReceiveMessage(denial); }
                if (allowed.Count == 0) { return; }
                IList<GameObject> moved = commit(allowed);
                AnnounceItemMoves(dispatcher, true, hook, reason, room, moved);
            };

            foreach (InventoryItem item in items.ToList())
            {
                InventoryItem current = item;
                var parties = new List<EventParty>(3)
                {
                    new EventParty("item", current, new[] { hook }),
                    new EventParty("actor", this, new[] { hook }),
                    new EventParty("room", room, new[] { hook })
                };
                var payload = new Dictionary<string, object> { { "reason", reason }, { "actor", Id }, { "item", current.Id }, { "room", room.Id } };
                RunBefore(EventNames.ItemMove, parties, payload, false, outcome =>
                {
                    if (outcome.Result == BeforeResult.Allowed) { allowed.Add(current); }
                    else if (outcome.Result == BeforeResult.Cancelled) { cancelled = true; }
                    else { denials.Add(string.IsNullOrEmpty(outcome.Message) ? "You can't " + reason + " " + current.ShortDescription + "." : outcome.Message); }
                    if (--remaining == 0) { finish(); }
                });
            }
        }

        private void AnnounceItemMoves(EventDispatcher dispatcher, bool hooked, string hook, string reason, Room room, IList<GameObject> moved)
        {
            if (dispatcher == null || moved == null || moved.Count == 0) { return; }
            if (!hooked && !dispatcher.WantsChangeEvents) { return; }
            foreach (GameObject item in moved)
            {
                var parties = new List<EventParty>(3)
                {
                    new EventParty("item", item, new[] { hook }),
                    new EventParty("actor", this, new[] { hook }),
                    new EventParty("room", room, new[] { hook })
                };
                dispatcher.EmitAfter(EventNames.ItemMove, parties, new Dictionary<string, object> { { "reason", reason }, { "actor", Id }, { "item", item.Id }, { "room", room.Id } });
            }
        }

        /// <summary>
        /// Checks the room, the commands the living's own items supply, the player, their equipment, and the global default commands to find a command that matches the provided input.
        /// </summary>
        public ICommand ResolveCommand(string input)
        {
            ICommand matchedCommand = null;

            if (CurrentLocation != null)
            {
                matchedCommand = CurrentLocation.RoomCommandSource.GetCommandFromInput(input);
            }
            if (matchedCommand != null) { return matchedCommand; }

            matchedCommand = GetItemCommandSource().GetCommandFromInput(input);
            if (matchedCommand != null) { return matchedCommand; }

            matchedCommand = GetKnownCommandSource().GetCommandFromInput(input);
            if (matchedCommand != null) { return matchedCommand; }

            if (Roles.Admin)
            {
                matchedCommand = _world.AdminCommands.GetCommandFromInput(input);
                if (matchedCommand != null) { return matchedCommand; }
            }

            if (Roles.Creator)
            {
                matchedCommand = _world.CreatorCommands.GetCommandFromInput(input);
                if (matchedCommand != null) { return matchedCommand; }
            }

            matchedCommand = _world.DefaultCommands.GetCommandFromInput(input);
            if (matchedCommand != null) { return matchedCommand; }

            return null;
        }

        // The commands the items on this living supply (a wand's zap and use). Built on each call from what is on the person now, so
        // dropping the item takes the command away at once; never stored, taught or registered.
        public CommandSource GetItemCommandSource()
        {
            return new CommandSource(ItemsOnPerson().OfType<IUsable>().Select(item => item.SuppliedCommand()).Where(c => c != null).ToList());
        }

        public CommandSource GetKnownCommandSource()
        {
            if (KnownCommands != null)
            {
                return _world.AllCommands.GetSubset(KnownCommands);
            }
            return new CommandSource();
        }

        public override bool IsMatchForString(string input)
        {
            return input == Gender?.ToLower()
                    || input == Race?.ToLower()
                    || input == Class?.ToLower()
                    || base.IsMatchForString(input);
        }
    }
}