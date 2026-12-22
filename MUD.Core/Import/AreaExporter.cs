using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;

namespace MUD.Core.Import
{
    public class AreaExportResult
    {
        public string Yaml { get; set; }

        public int RoomCount { get; set; }

        // Rooms of the file whose stored document has generator provenance ('gen'). The exporter does not write it (see AreaExporter).
        public int GeneratedRoomCount { get; set; }

        public List<string> Errors { get; set; } = new List<string>();

        public bool Success { get { return Errors.Count == 0; } }
    }

    // The inverse of AreaImporter (specs/ROOM_FILES.md section 4). Reads stored rooms, keeps only
    // definition fields (section 5), and writes an area file. Items and search runtime state are
    // never written. The output is checked with a dry-run import before it is returned, so a file the
    // importer would reject is never produced.
    public class AreaExporter
    {
        // Identifiers written without quotes when unambiguous (keys, prefixes, exit names, room keys).
        private static readonly Regex PlainScalarPattern = new Regex("^[a-z0-9_.]+$");

        private readonly IRoomImportStore _store;
        private readonly MUD.Core.Repositories.Interfaces.IAreaRepository _areas;

        // areas (optional): the area record gives the file header its name and description. Without it, or without a record for the
        // prefix, the name is the prefix and there is no description.
        // npcs (optional): the NPC templates of the area are written as the file's 'npcs' list. Without it none are written.
        public AreaExporter(IRoomImportStore store, MUD.Core.Repositories.Interfaces.IAreaRepository areas = null, MUD.Core.Repositories.Interfaces.INpcTemplateRepository npcs = null, MUD.Core.Repositories.Interfaces.IItemTemplateRepository templates = null)
        {
            _store = store;
            _areas = areas;
            _npcs = npcs;
            _templates = templates;
        }

        private readonly MUD.Core.Repositories.Interfaces.INpcTemplateRepository _npcs;

        // templates (optional): the item templates a shop room names in its starting stock, so the export check can see they exist.
        private readonly MUD.Core.Repositories.Interfaces.IItemTemplateRepository _templates;

        // Every room whose Area is the given prefix, as one area file.
        public AreaExportResult ExportArea(string prefix)
        {
            var result = new AreaExportResult();
            if (string.IsNullOrEmpty(prefix) || !AreaParser.PrefixPattern.IsMatch(prefix))
            {
                result.Errors.Add(string.Format("'{0}' is not a valid area prefix.", prefix));
                return result;
            }

            var ids = _store.FindIdsByArea(prefix).OrderBy(id => id, StringComparer.Ordinal).ToList();
            if (ids.Count == 0)
            {
                result.Errors.Add(string.Format("No rooms belong to area '{0}'.", prefix));
                return result;
            }

            var area = NewArea(prefix);
            foreach (var id in ids)
            {
                var doc = _store.Find(id);
                if (doc == null)
                {
                    result.Errors.Add(string.Format("Room '{0}' disappeared while exporting.", id));
                    continue;
                }
                var room = BuildRoom(doc, prefix, result.Errors);
                if (room != null) { area.Rooms.Add(room); }
                if (HasGen(doc)) { result.GeneratedRoomCount++; }
            }
            if (_npcs != null)
            {
                try { area.Npcs.AddRange(_npcs.List(prefix)); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { result.Errors.Add(string.Format("The NPC templates of area '{0}' could not be read ({1}).", prefix, ex.GetType().Name)); }
            }
            return Finish(area, result);
        }

        // One room as a single-room area file. The room must be keyed '<Area>.<key>'.
        public AreaExportResult ExportRoom(string roomId)
        {
            var result = new AreaExportResult();
            var doc = _store.Find(roomId);
            if (doc == null)
            {
                result.Errors.Add(string.Format("No room with id '{0}'.", roomId));
                return result;
            }

            var prefix = Str(doc, "Area");
            if (string.IsNullOrEmpty(prefix) || !AreaParser.PrefixPattern.IsMatch(prefix))
            {
                result.Errors.Add(string.Format("Room '{0}' has no valid Area, so it cannot be exported to an area file.", roomId));
                return result;
            }

            var area = NewArea(prefix);
            var room = BuildRoom(doc, prefix, result.Errors);
            if (room != null) { area.Rooms.Add(room); }
            if (HasGen(doc)) { result.GeneratedRoomCount++; }
            return Finish(area, result);
        }

        private AreaExportResult Finish(AreaDefinition area, AreaExportResult result)
        {
            if (!result.Success) { return result; }

            var yaml = Serialize(area);

            // The same checks a real import makes (duplicates, dangling exits, ownership), without writing.
            var check = new AreaImporter(_store, null, _templates, _npcs).Import(yaml, dryRun: true);
            foreach (var error in check.Errors) { result.Errors.Add("Export would not import: " + error); }

            if (result.Success)
            {
                result.Yaml = yaml;
                result.RoomCount = area.Rooms.Count;
            }
            return result;
        }

        private static bool HasGen(BsonDocument doc)
        {
            return doc.GetValue("gen", BsonNull.Value).IsBsonDocument;
        }

        // Name and description come from the area record when there is one; otherwise the prefix stands in as the name. A record that
        // cannot be read (store down) counts as none: the export still works, and importing never overwrites a record anyway.
        private AreaDefinition NewArea(string prefix)
        {
            var area = new AreaDefinition { Prefix = prefix, Name = prefix };
            if (_areas == null) { return area; }
            MUD.Core.Areas.Area record;
            try { record = _areas.Get(prefix); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return area; }
            if (record == null) { return area; }
            if (!string.IsNullOrWhiteSpace(record.Name)) { area.Name = record.Name; }
            if (!string.IsNullOrWhiteSpace(record.Description)) { area.Description = record.Description; }
            return area;
        }

        private static RoomDefinition BuildRoom(BsonDocument doc, string prefix, List<string> errors)
        {
            var id = Str(doc, "_id");
            if (id == null || !id.StartsWith(prefix + ".", StringComparison.Ordinal) || !AreaParser.LocalKeyPattern.IsMatch(id.Substring(prefix.Length + 1)))
            {
                errors.Add(string.Format("Room '{0}' is not keyed as '{1}.<key>' (lowercase letters, digits and '_'), so it cannot be exported to area '{1}'.", id, prefix));
                return null;
            }

            var ctx = string.Format("Room '{0}'", id);
            var room = new RoomDefinition
            {
                LocalKey = id.Substring(prefix.Length + 1),
                FullKey = id,
                Short = Str(doc, "ShortDescription"),
                Long = Str(doc, "LongDescription"),
                NightDescription = NullIfEmpty(Str(doc, "NightDescription")),
                Light = (byte)(Int(doc, "Light") ?? MUD.Core.GameObjects.Room.DefaultLight),
                Outside = doc.GetValue("Outside", BsonNull.Value) == BsonBoolean.True,
                SunsetMessage = NullIfEmpty(Str(doc, "SunsetMessage")),
                SunriseMessage = NullIfEmpty(Str(doc, "SunriseMessage")),
                Handles = StrList(doc, "Handles", ctx, errors),
                Adjectives = StrList(doc, "Adjectives", ctx, errors),
                Plurals = StrList(doc, "Plurals", ctx, errors),
                X = Int(doc, "X"),
                Y = Int(doc, "Y"),
                Z = Int(doc, "Z")
            };
            if (room.Short == null) { errors.Add(ctx + ": ShortDescription is required."); }
            if (room.Long == null) { errors.Add(ctx + ": LongDescription is required."); }
            // The kind is the class name of the stored document (no discriminator is a plain room).
            var classNames = doc.GetValue("_t", BsonNull.Value);
            var className = classNames.IsBsonArray && classNames.AsBsonArray.Count > 0 ? classNames.AsBsonArray[classNames.AsBsonArray.Count - 1] : classNames;
            var kind = MUD.Core.GameObjects.Room.KindOfClass(className.IsString ? className.AsString : null);
            if (kind == null) { errors.Add(ctx + ": its class '" + className + "' is not a room kind a file can name."); }
            else { room.Kind = kind; }
            if (kind == MUD.Core.GameObjects.ShopRoom.KindName)
            {
                room.Shop = new MUD.Core.GameObjects.ShopRoom(null) { SellPercent = Int(doc, "sellPercent") ?? MUD.Core.GameObjects.ShopRoom.DefaultSellPercent, BuyPercent = Int(doc, "buyPercent") ?? MUD.Core.GameObjects.ShopRoom.DefaultBuyPercent };
                foreach (var entryDoc in Docs(doc, "startingStock", ctx, errors))
                {
                    room.Shop.StartingStock.Add(new MUD.Core.GameObjects.ShopStockEntry { Template = Str(entryDoc, "template"), Count = Int(entryDoc, "count") ?? 1 });
                }
            }

            foreach (var exitDoc in Docs(doc, "Exits", ctx, errors))
            {
                var dir = Str(exitDoc, "Name");
                var to = Str(exitDoc, "DestinationId");
                if (dir == null) { errors.Add(ctx + ": an exit has no Name."); }
                if (to == null || !to.Contains(".") || !AreaParser.PrefixPattern.IsMatch(to))
                {
                    errors.Add(string.Format("{0}: exit '{1}' leads to '{2}', which is not a room key a file can reference.", ctx, dir, to));
                }
                room.Exits.Add(new ExitDefinition { Dir = dir, To = to });
            }

            foreach (var featureDoc in Docs(doc, "Features", ctx, errors))
            {
                var fctx = string.Format("{0}, feature '{1}'", ctx, Str(featureDoc, "ShortDescription"));
                var feature = new FeatureDefinition
                {
                    Short = Str(featureDoc, "ShortDescription"),
                    Long = Str(featureDoc, "LongDescription"),
                    NightDescription = NullIfEmpty(Str(featureDoc, "NightDescription")),
                    RoomLine = NullIfEmpty(Str(featureDoc, "RoomLine")),
                    Handles = StrList(featureDoc, "Handles", fctx, errors),
                    Adjectives = StrList(featureDoc, "Adjectives", fctx, errors),
                    Plurals = StrList(featureDoc, "Plurals", fctx, errors)
                };
                if (feature.Short == null) { errors.Add(fctx + ": ShortDescription is required."); }
                if (feature.Long == null) { errors.Add(fctx + ": LongDescription is required."); }
                room.Features.Add(feature);
            }

            room.Properties = BuildProperties(doc, ctx, errors);
            room.Behaviors = BuildBehaviors(doc, ctx, errors);
            return room;
        }

        private static List<MUD.Core.Behaviors.BehaviorRef> BuildBehaviors(BsonDocument owner, string ctx, List<string> errors)
        {
            var result = new List<MUD.Core.Behaviors.BehaviorRef>();
            foreach (var behaviorDoc in Docs(owner, "behaviors", ctx, errors))
            {
                var entry = new MUD.Core.Behaviors.BehaviorRef
                {
                    Hook = Str(behaviorDoc, "hook"),
                    Module = Str(behaviorDoc, "module"),
                    Type = Str(behaviorDoc, "type"),
                    Priority = Int(behaviorDoc, "priority") ?? 0,
                    SchemaVersion = Int(behaviorDoc, "schemaVersion") ?? 1
                };
                var config = behaviorDoc.GetValue("config", BsonNull.Value);
                if (config.IsBsonDocument) { entry.Config = config.AsBsonDocument; }
                else if (!config.IsBsonNull) { errors.Add(string.Format("{0}, behavior '{1}': config is not a document.", ctx, entry)); continue; }

                var problem = entry.Validate();
                if (problem != null) { errors.Add(string.Format("{0}, behavior '{1}': {2}", ctx, entry, problem)); continue; }
                result.Add(entry);
            }
            return result;
        }

        private static List<SearchPropertyDefinition> BuildProperties(BsonDocument owner, string ctx, List<string> errors)
        {
            var result = new List<SearchPropertyDefinition>();
            var searchValue = owner.GetValue("search", BsonNull.Value);
            var searchDoc = searchValue.IsBsonDocument ? searchValue.AsBsonDocument : null;
            if (searchDoc == null) { return result; }

            // The room's "search" component holds the entries; the cooldown (nextRewardAt) is runtime state and is not exported.
            foreach (var propDoc in Docs(searchDoc, "entries", ctx, errors))
            {
                var id = Str(propDoc, "id");
                var pctx = string.Format("{0}, search entry '{1}'", ctx, id);
                if (id == null) { errors.Add(ctx + ": a search entry has no id."); }

                var prop = new SearchPropertyDefinition { Id = id, Target = Str(propDoc, "target") };
                if (prop.Target == null) { errors.Add(pctx + ": target is missing."); }

                var refresh = Int(propDoc, "refreshMilliseconds");
                if (refresh == null) { errors.Add(pctx + ": refreshMilliseconds is missing."); }
                else { prop.RefreshMs = refresh.Value; }

                var reward = propDoc.GetValue("reward", BsonNull.Value);
                if (reward.IsBsonDocument) { prop.Reward = BuildItem(reward.AsBsonDocument, pctx + ", reward", errors); }
                var discovery = propDoc.GetValue("discovery", BsonNull.Value);
                if (discovery.IsBsonDocument)
                {
                    var d = discovery.AsBsonDocument;
                    prop.Discovery = new DiscoveryDefinition { Id = Str(d, "id"), Found = NullIfEmpty(Str(d, "found")), Again = NullIfEmpty(Str(d, "again")) };
                    if (prop.Discovery.Id == null) { errors.Add(pctx + ": discovery id is missing."); }
                }
                if (prop.Reward == null && prop.Discovery == null) { errors.Add(pctx + ": reward is missing."); }

                result.Add(prop);
            }
            return result;
        }

        private static ItemDefinition BuildItem(BsonDocument doc, string ctx, List<string> errors)
        {
            var item = new ItemDefinition
            {
                Short = Str(doc, "ShortDescription"),
                Long = Str(doc, "LongDescription"),
                Handles = StrList(doc, "Handles", ctx, errors),
                Adjectives = StrList(doc, "Adjectives", ctx, errors),
                Plurals = StrList(doc, "Plurals", ctx, errors)
            };
            var stored = new MUD.Core.GameObjects.ItemProperties();
            if (doc.TryGetValue("weight", out var w) && w.IsNumeric) { stored.Weight = w.ToInt32(); }
            if (doc.TryGetValue("value", out var gv) && gv.IsNumeric) { stored.Value = gv.ToInt32(); }
            if (doc.TryGetValue("hands", out var h) && h.IsNumeric) { stored.Hands = h.ToInt32(); }
            if (doc.TryGetValue("wearable", out var wr) && wr.IsBoolean) { stored.Wearable = wr.AsBoolean; }
            if (doc.TryGetValue("slots", out var sl) && sl.IsBsonArray) { stored.Slots = sl.AsBsonArray.Where(v => v.IsString).Select(v => v.AsString).ToList(); }
            if (doc.TryGetValue("missLine", out var ml) && ml.IsNumeric) { stored.MissLine = ml.ToInt32(); }
            if (doc.TryGetValue("penetration", out var pn) && pn.IsNumeric) { stored.Penetration = pn.ToInt32(); }
            if (doc.TryGetValue("scaling", out var sc) && sc.IsNumeric) { stored.Scaling = sc.ToInt32(); }
            item.SetProperties(stored);
            // The kind is the last entry of the class discriminator when it is one of the kinds (the array form the driver writes).
            var discriminator = doc.GetValue("_t", BsonNull.Value);
            var className = discriminator.IsBsonArray && discriminator.AsBsonArray.Count > 0 ? discriminator.AsBsonArray.Last().AsString : discriminator.IsString ? discriminator.AsString : null;
            var kindWord = MUD.Core.GameObjects.InventoryItem.KindOfClass(className);
            if (kindWord != null)
            {
                item.Kind = kindWord;
                if (kindWord == MUD.Core.GameObjects.Coins.KindName)
                {
                    item.Count = doc.TryGetValue("count", out var coinCount) && coinCount.IsNumeric ? coinCount.ToInt32() : 1;
                }
                if (kindWord == MUD.Core.GameObjects.Weapon.KindName) { item.Polearm = doc.TryGetValue("polearm", out var polearm) && polearm.IsBoolean && polearm.AsBoolean ? true : (bool?)null; item.Damage = Str(doc, "damage"); }
            }
            // Provenance of a reward copied from an item template; the copy itself is exported inline (components and behaviors of a
            // reward are not part of the file form).
            var templateId = doc.GetValue("templateId", BsonNull.Value);
            var templateVersion = doc.GetValue("templateVersion", BsonNull.Value);
            if (templateId.IsString && templateVersion.IsNumeric) { item.TemplateId = templateId.AsString; item.TemplateVersion = templateVersion.ToInt32(); }
            if (item.Short == null) { errors.Add(ctx + ": ShortDescription is required."); }
            if (item.Long == null) { errors.Add(ctx + ": LongDescription is required."); }
            return item;
        }

        // ---- stored value readers ----

        private static string Str(BsonDocument doc, string name)
        {
            var value = doc.GetValue(name, BsonNull.Value);
            return value.IsString ? value.AsString : null;
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static int? Int(BsonDocument doc, string name)
        {
            var value = doc.GetValue(name, BsonNull.Value);
            if (value.IsInt32) { return value.AsInt32; }
            if (value.IsInt64) { return (int)value.AsInt64; }
            return null;
        }

        private static List<string> StrList(BsonDocument doc, string name, string ctx, List<string> errors)
        {
            var result = new List<string>();
            var value = doc.GetValue(name, BsonNull.Value);
            if (value.IsBsonNull) { return result; }
            if (!value.IsBsonArray) { errors.Add(ctx + ": " + name + " is not a list."); return result; }
            foreach (var item in value.AsBsonArray)
            {
                if (!item.IsString) { errors.Add(ctx + ": " + name + " contains a non-string value."); continue; }
                result.Add(item.AsString);
            }
            return result;
        }

        private static List<BsonDocument> Docs(BsonDocument doc, string name, string ctx, List<string> errors)
        {
            var result = new List<BsonDocument>();
            var value = doc.GetValue(name, BsonNull.Value);
            if (value.IsBsonNull) { return result; }
            if (!value.IsBsonArray) { errors.Add(ctx + ": " + name + " is not a list."); return result; }
            foreach (var item in value.AsBsonArray)
            {
                if (item.IsBsonDocument) { result.Add(item.AsBsonDocument); }
                else { errors.Add(ctx + ": " + name + " contains a non-document value."); }
            }
            return result;
        }

        // ---- YAML writer (mirrors AreaParser) ----

        private static string Serialize(AreaDefinition area)
        {
            var sb = new StringBuilder();
            sb.Append("# Exported from the database. Definition fields only; items and runtime state are not included.\n");
            sb.Append("area:\n");
            sb.Append("  schema_version: 1\n");
            sb.Append("  prefix: ").Append(Scalar(area.Prefix)).Append('\n');
            sb.Append("  name: ").Append(Quote(area.Name)).Append('\n');
            if (!string.IsNullOrEmpty(area.Description)) { sb.Append("  description: ").Append(Quote(area.Description)).Append('\n'); }
            sb.Append('\n');
            sb.Append("rooms:\n");
            foreach (var room in area.Rooms) { WriteRoom(sb, room, area.Prefix); }
            if (area.Npcs.Count > 0)
            {
                sb.Append('\n').Append("npcs:\n");
                foreach (var npc in area.Npcs) { WriteNpc(sb, npc, area.Prefix); }
            }
            return sb.ToString();
        }

        // One NPC template of the 'npcs' list: only the stats that are set are written, and the innate weapons only when the template has its own.
        private static void WriteNpc(StringBuilder sb, MUD.Core.NpcTemplates.NpcTemplate npc, string prefix)
        {
            const string body = "    ";
            sb.Append("  - key: ").Append(Scalar(npc.Id.Substring(prefix.Length + 1))).Append('\n');
            sb.Append(body).Append("short: ").Append(Quote(npc.Short)).Append('\n');
            WriteText(sb, body, "long", npc.Long);
            WriteList(sb, body, "handles", npc.Handles);
            WriteList(sb, body, "adjectives", npc.Adjectives);
            WriteList(sb, body, "plurals", npc.Plurals);
            if (npc.MaxHealth.HasValue) { sb.Append(body).Append("maxHealth: ").Append(Num(npc.MaxHealth.Value)).Append('\n'); }
            if (npc.MaxStamina.HasValue) { sb.Append(body).Append("maxStamina: ").Append(Num(npc.MaxStamina.Value)).Append('\n'); }
            if (npc.MaxAlacrity.HasValue) { sb.Append(body).Append("maxAlacrity: ").Append(Num(npc.MaxAlacrity.Value)).Append('\n'); }
            if (npc.Experience.HasValue) { sb.Append(body).Append("experience: ").Append(npc.Experience.Value.ToString(CultureInfo.InvariantCulture)).Append('\n'); }
            if (npc.Strength.HasValue) { sb.Append(body).Append("strength: ").Append(Num(npc.Strength.Value)).Append('\n'); }
            if (npc.Dexterity.HasValue) { sb.Append(body).Append("dexterity: ").Append(Num(npc.Dexterity.Value)).Append('\n'); }
            if (npc.Intelligence.HasValue) { sb.Append(body).Append("intelligence: ").Append(Num(npc.Intelligence.Value)).Append('\n'); }
            if (npc.Wisdom.HasValue) { sb.Append(body).Append("wisdom: ").Append(Num(npc.Wisdom.Value)).Append('\n'); }
            if (npc.Constitution.HasValue) { sb.Append(body).Append("constitution: ").Append(Num(npc.Constitution.Value)).Append('\n'); }
            if (npc.Charisma.HasValue) { sb.Append(body).Append("charisma: ").Append(Num(npc.Charisma.Value)).Append('\n'); }
            if (npc.KnownSpells != null && npc.KnownSpells.Count > 0) { WriteList(sb, body, "knownSpells", npc.KnownSpells); }
            if (npc.Stance != null) { sb.Append(body).Append("stance: ").Append(npc.Stance).Append('\n'); }
            if (npc.InnateWeapons == null || npc.InnateWeapons.Count == 0) { return; }
            sb.Append(body).Append("innateWeapons:\n");
            foreach (var weapon in npc.InnateWeapons)
            {
                sb.Append(body).Append("  - name: ").Append(Quote(weapon.Name)).Append('\n');
                sb.Append(body).Append("    damage: ").Append(Scalar(weapon.Damage)).Append('\n');
                if (weapon.MissLine != MUD.Core.GameObjects.ItemProperties.DefaultMissLine) { sb.Append(body).Append("    missLine: ").Append(Num(weapon.MissLine)).Append('\n'); }
                if (weapon.Penetration != 0) { sb.Append(body).Append("    penetration: ").Append(Num(weapon.Penetration)).Append('\n'); }
                if (weapon.WoundBands.Count == 0) { sb.Append(body).Append("    woundBands: []\n"); continue; }
                sb.Append(body).Append("    woundBands:\n");
                foreach (var band in weapon.WoundBands)
                {
                    sb.Append(body).Append("      - { part: ").Append(Quote(band.Part)).Append(", from: ").Append(Num(band.From)).Append(", to: ").Append(Num(band.To)).Append(", wound: ").Append(Quote(band.Wound)).Append(" }\n");
                }
            }
        }

        private static void WriteRoom(StringBuilder sb, RoomDefinition room, string prefix)
        {
            const string body = "    ";
            sb.Append("  - key: ").Append(Scalar(room.LocalKey)).Append('\n');
            if (room.Kind != MUD.Core.GameObjects.Room.PlainKindName) { sb.Append(body).Append("type: ").Append(room.Kind).Append('\n'); }
            sb.Append(body).Append("short: ").Append(Quote(room.Short)).Append('\n');
            WriteText(sb, body, "long", room.Long);
            if (room.NightDescription != null) { WriteText(sb, body, "nightDescription", room.NightDescription); }
            if (room.Light != MUD.Core.GameObjects.Room.DefaultLight) { sb.Append(body).Append("light: ").Append(room.Light).Append('\n'); }
            if (room.Outside) { sb.Append(body).Append("outside: true\n"); }
            if (room.SunsetMessage != null) { WriteText(sb, body, "sunsetMessage", room.SunsetMessage); }
            if (room.SunriseMessage != null) { WriteText(sb, body, "sunriseMessage", room.SunriseMessage); }
            WriteList(sb, body, "handles", room.Handles);
            WriteList(sb, body, "adjectives", room.Adjectives);
            WriteList(sb, body, "plurals", room.Plurals);
            WriteCoords(sb, body, room);
            WriteExits(sb, body, room.Exits, prefix);
            WriteFeatures(sb, body, room.Features);
            WriteProperties(sb, body, room.Properties);
            WriteBehaviors(sb, body, room.Behaviors);
            WriteShop(sb, body, room.Shop);
        }

        // The room's shop (specs/SHOPS.md): the percents and the starting stock; the items in stock are state and are not exported.
        private static void WriteShop(StringBuilder sb, string indent, MUD.Core.GameObjects.ShopRoom shop)
        {
            if (shop == null) { return; }
            sb.Append(indent).Append("shop:\n");
            sb.Append(indent).Append("  sellPercent: ").Append(Num(shop.SellPercent)).Append('\n');
            sb.Append(indent).Append("  buyPercent: ").Append(Num(shop.BuyPercent)).Append('\n');
            if (shop.StartingStock.Count == 0) { return; }
            sb.Append(indent).Append("  stock:\n");
            foreach (var entry in shop.StartingStock)
            {
                sb.Append(indent).Append("    - template: ").Append(Scalar(entry.Template)).Append('\n');
                sb.Append(indent).Append("      count: ").Append(Num(entry.Count)).Append('\n');
            }
        }

        private static void WriteBehaviors(StringBuilder sb, string indent, List<MUD.Core.Behaviors.BehaviorRef> behaviors)
        {
            if (behaviors.Count == 0) { sb.Append(indent).Append("behaviors: []\n"); return; }
            sb.Append(indent).Append("behaviors:\n");
            var item = indent + "    ";
            foreach (var behavior in behaviors)
            {
                sb.Append(indent).Append("  - hook: ").Append(Quote(behavior.Hook)).Append('\n');
                sb.Append(item).Append("module: ").Append(Scalar(behavior.Module)).Append('\n');
                sb.Append(item).Append("type: ").Append(Scalar(behavior.Type)).Append('\n');
                sb.Append(item).Append("priority: ").Append(Num(behavior.Priority)).Append('\n');
                sb.Append(item).Append("schema_version: ").Append(Num(behavior.SchemaVersion)).Append('\n');
                sb.Append(item).Append("config: ").Append(FlowValue(behavior.Config)).Append('\n');
            }
        }

        // A BSON value as a YAML flow value (JSON-style, which YAML reads). Strings are always quoted, so they come
        // back as strings; numbers, booleans and null are plain. Types the importer cannot read back are refused by
        // the dry-run import check, which would not match.
        private static string FlowValue(BsonValue value)
        {
            if (value.IsBsonDocument)
            {
                return "{" + string.Join(", ", value.AsBsonDocument.Select(e => Quote(e.Name) + ": " + FlowValue(e.Value))) + "}";
            }
            if (value.IsBsonArray) { return "[" + string.Join(", ", value.AsBsonArray.Select(FlowValue)) + "]"; }
            if (value.IsString) { return Quote(value.AsString); }
            if (value.IsBoolean) { return value.AsBoolean ? "true" : "false"; }
            if (value.IsInt32) { return Num(value.AsInt32); }
            if (value.IsInt64) { return value.AsInt64.ToString(CultureInfo.InvariantCulture); }
            if (value.IsDouble)
            {
                var text = value.AsDouble.ToString("R", CultureInfo.InvariantCulture);
                return text.IndexOfAny(new[] { '.', 'E', 'e' }) < 0 ? text + ".0" : text;
            }
            return "null";
        }

        private static void WriteCoords(StringBuilder sb, string indent, RoomDefinition room)
        {
            var parts = new List<string>();
            if (room.X.HasValue) { parts.Add("x: " + Num(room.X.Value)); }
            if (room.Y.HasValue) { parts.Add("y: " + Num(room.Y.Value)); }
            if (room.Z.HasValue) { parts.Add("z: " + Num(room.Z.Value)); }
            if (parts.Count > 0)
            {
                sb.Append(indent).Append("coords: {").Append(string.Join(", ", parts)).Append("}\n");
            }
        }

        private static void WriteExits(StringBuilder sb, string indent, List<ExitDefinition> exits, string prefix)
        {
            if (exits.Count == 0) { sb.Append(indent).Append("exits: []\n"); return; }
            sb.Append(indent).Append("exits:\n");
            foreach (var exit in exits)
            {
                sb.Append(indent).Append("  - dir: ").Append(Scalar(exit.Dir)).Append('\n');
                sb.Append(indent).Append("    to: ").Append(Scalar(ToReference(exit.To, prefix))).Append('\n');
            }
        }

        // Same-area destinations are written as local keys (spec section 3); others stay full keys.
        private static string ToReference(string key, string prefix)
        {
            var localPrefix = prefix + ".";
            if (key.StartsWith(localPrefix, StringComparison.Ordinal) && AreaParser.LocalKeyPattern.IsMatch(key.Substring(localPrefix.Length)))
            {
                return key.Substring(localPrefix.Length);
            }
            return key;
        }

        private static void WriteFeatures(StringBuilder sb, string indent, List<FeatureDefinition> features)
        {
            if (features.Count == 0) { sb.Append(indent).Append("features: []\n"); return; }
            sb.Append(indent).Append("features:\n");
            var item = indent + "    ";
            foreach (var feature in features)
            {
                sb.Append(indent).Append("  - short: ").Append(Quote(feature.Short)).Append('\n');
                WriteText(sb, item, "long", feature.Long);
                if (feature.NightDescription != null) { WriteText(sb, item, "nightDescription", feature.NightDescription); }
                if (feature.RoomLine != null) { WriteText(sb, item, "room_line", feature.RoomLine); }
                WriteList(sb, item, "handles", feature.Handles);
                WriteList(sb, item, "adjectives", feature.Adjectives);
                WriteList(sb, item, "plurals", feature.Plurals);
            }
        }

        private static void WriteProperties(StringBuilder sb, string indent, List<SearchPropertyDefinition> properties)
        {
            if (properties.Count == 0) { sb.Append(indent).Append("properties: []\n"); return; }
            sb.Append(indent).Append("properties:\n");
            var item = indent + "    ";
            var parameters = item + "  ";
            foreach (var prop in properties)
            {
                sb.Append(indent).Append("  - behavior: search\n");
                sb.Append(item).Append("id: ").Append(Scalar(prop.Id)).Append('\n');
                sb.Append(item).Append("params:\n");
                sb.Append(parameters).Append("target: ").Append(Quote(prop.Target)).Append('\n');
                sb.Append(parameters).Append("refresh_ms: ").Append(Num(prop.RefreshMs)).Append('\n');
                if (prop.Reward != null)
                {
                    sb.Append(parameters).Append("reward:\n");
                    WriteItem(sb, parameters + "  ", prop.Reward);
                }
                if (prop.Discovery != null)
                {
                    sb.Append(parameters).Append("discovery:\n");
                    sb.Append(parameters).Append("  id: ").Append(Scalar(prop.Discovery.Id)).Append('\n');
                    if (prop.Discovery.Found != null) { WriteText(sb, parameters + "  ", "found", prop.Discovery.Found); }
                    if (prop.Discovery.Again != null) { WriteText(sb, parameters + "  ", "again", prop.Discovery.Again); }
                }
            }
        }

        private static void WriteItem(StringBuilder sb, string indent, ItemDefinition item)
        {
            sb.Append(indent).Append("short: ").Append(Quote(item.Short)).Append('\n');
            WriteText(sb, indent, "long", item.Long);
            WriteList(sb, indent, "handles", item.Handles);
            WriteList(sb, indent, "adjectives", item.Adjectives);
            WriteList(sb, indent, "plurals", item.Plurals);
            // The kind and a weapon's skills (specs/ITEM_KINDS.md), when there are any.
            if (!string.IsNullOrEmpty(item.Kind)) { sb.Append(indent).Append("kind: ").Append(item.Kind).Append('\n'); }
            if (item.Kind == MUD.Core.GameObjects.Coins.KindName)
            {
                sb.Append(indent).Append("count: ").Append(Num(item.Count)).Append('\n');
            }
            if (item.Polearm == true) { sb.Append(indent).Append("polearm: true\n"); }
            if (!string.IsNullOrEmpty(item.Damage)) { sb.Append(indent).Append("damage: ").Append(item.Damage).Append('\n'); }
            if (item.MissLine.HasValue && item.MissLine.Value != MUD.Core.GameObjects.ItemProperties.DefaultMissLine) { sb.Append(indent).Append("missLine: ").Append(Num(item.MissLine.Value)).Append('\n'); }
            if (item.Penetration.GetValueOrDefault() != 0) { sb.Append(indent).Append("penetration: ").Append(Num(item.Penetration.Value)).Append('\n'); }
            if (item.Scaling.HasValue && item.Scaling.Value != MUD.Core.GameObjects.ItemProperties.DefaultScaling) { sb.Append(indent).Append("scaling: ").Append(Num(item.Scaling.Value)).Append('\n'); }
            // Item properties: a key is written only when it is not the default.
            if (item.Weight.GetValueOrDefault() != 0) { sb.Append(indent).Append("weight: ").Append(Num(item.Weight.Value)).Append('\n'); }
            if (item.Value.GetValueOrDefault() != 0) { sb.Append(indent).Append("value: ").Append(Num(item.Value.Value)).Append('\n'); }
            if (item.Hands.GetValueOrDefault() != 0) { sb.Append(indent).Append("hands: ").Append(Num(item.Hands.Value)).Append('\n'); }
            if (item.Wearable == true) { sb.Append(indent).Append("wearable: true\n"); }
            if (item.Wearable == true && item.Slots != null && item.Slots.Count > 0) { WriteList(sb, indent, "slots", item.Slots); }
            if (item.TemplateId != null && item.TemplateVersion.HasValue)
            {
                sb.Append(indent).Append("x-gen:\n");
                sb.Append(indent).Append("  templateId: ").Append(Scalar(item.TemplateId)).Append('\n');
                sb.Append(indent).Append("  templateVersion: ").Append(Num(item.TemplateVersion.Value)).Append('\n');
            }
        }

        // Multi-line text uses a literal block when that is exact; otherwise a quoted string. Both load to the same value.
        private static void WriteText(StringBuilder sb, string indent, string key, string value)
        {
            if (IsBlockSafe(value))
            {
                sb.Append(indent).Append(key).Append(": |-\n");
                foreach (var line in value.Split('\n'))
                {
                    if (line.Length > 0) { sb.Append(indent).Append("  ").Append(line); }
                    sb.Append('\n');
                }
            }
            else
            {
                sb.Append(indent).Append(key).Append(": ").Append(Quote(value)).Append('\n');
            }
        }

        // A block scalar takes its indentation from its first line, so a value starting with whitespace is quoted.
        private static bool IsBlockSafe(string value)
        {
            if (value.IndexOf('\n') < 0) { return false; }
            if (char.IsWhiteSpace(value[0])) { return false; }
            return value.All(c => c == '\n' || !NeedsEscape(c));
        }

        private static void WriteList(StringBuilder sb, string indent, string key, List<string> items)
        {
            sb.Append(indent).Append(key).Append(": [").Append(string.Join(", ", items.Select(Quote))).Append("]\n");
        }

        private static bool NeedsEscape(char c)
        {
            return c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == '\u2028' || c == '\u2029';
        }

        // Double-quoted YAML scalar. Always valid, and round-trips exactly.
        private static string Quote(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (NeedsEscape(c)) { sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)); }
                        else { sb.Append(c); }
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        private static string Scalar(string value)
        {
            if (PlainScalarPattern.IsMatch(value) && value != "null" && value != "~") { return value; }
            return Quote(value);
        }

        private static string Num(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
