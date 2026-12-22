using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MongoDB.Bson;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MUD.Core.Import
{
    // Phase 1a of specs/ROOM_FILES.md: parse YAML into an AreaDefinition, collecting every
    // structural error (unknown keys, wrong types, missing fields, bad key grammar) rather
    // than stopping at the first. Defaults are resolved here.
    public class AreaParser
    {
        // The rules live in MUD.Data so the website applies the same ones (specs/WEB_EDITING.md section 10).
        public static readonly Regex LocalKeyPattern = MUD.Data.RoomRules.LocalKeyPattern;
        public static readonly Regex PrefixPattern = MUD.Data.RoomRules.PrefixPattern;

        private readonly List<string> _errors = new List<string>();
        private readonly List<string> _warnings = new List<string>();

        public static AreaParseResult Parse(string yaml)
        {
            return new AreaParser().ParseInternal(yaml);
        }

        private AreaParseResult ParseInternal(string yaml)
        {
            YamlMappingNode root;
            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(yaml ?? ""));
                if (stream.Documents.Count == 0) { return Fail("File is empty."); }
                root = stream.Documents[0].RootNode as YamlMappingNode;
                if (root == null) { return Fail("Top level must be a mapping with 'area' and 'rooms'."); }
            }
            catch (YamlException ex)
            {
                return Fail(string.Format("YAML syntax error at line {0}: {1}", ex.Start.Line, ex.Message));
            }

            CheckKeys(root, new[] { "area", "rooms", "npcs" }, "top level");
            var areaNode = Get(root, "area") as YamlMappingNode;
            var roomsNode = Get(root, "rooms") as YamlSequenceNode;
            if (areaNode == null) { _errors.Add("'area' block is required and must be a mapping."); }
            if (roomsNode == null) { _errors.Add("'rooms' is required and must be a list."); }
            if (areaNode == null || roomsNode == null) { return new AreaParseResult { Errors = _errors }; }

            var area = new AreaDefinition();
            int? defaultZ = null;
            ParseArea(areaNode, area, out defaultZ);

            int index = 0;
            foreach (var node in roomsNode.Children)
            {
                index++;
                var roomMap = node as YamlMappingNode;
                if (roomMap == null) { _errors.Add(string.Format("rooms[{0}] must be a mapping.", index)); continue; }
                var room = ParseRoom(roomMap, index, area.Prefix, defaultZ);
                if (room != null) { area.Rooms.Add(room); }
            }

            index = 0;
            foreach (var node in Sequence(root, "npcs", "top level"))
            {
                index++;
                var npcMap = node as YamlMappingNode;
                if (npcMap == null) { _errors.Add(string.Format("npcs[{0}] must be a mapping.", index)); continue; }
                var npc = ParseNpc(npcMap, index, area.Prefix);
                if (npc != null) { area.Npcs.Add(npc); }
            }

            return new AreaParseResult { Area = _errors.Count == 0 ? area : null, Errors = _errors, Warnings = _warnings };
        }

        // One entry of the 'npcs' list: an NPC template (specs/NPC_TEMPLATES.md) with the key, the descriptions and words, the stats that are set, and the innate weapons.
        private MUD.Core.NpcTemplates.NpcTemplate ParseNpc(YamlMappingNode node, int index, string prefix)
        {
            var ctx = string.Format("npcs[{0}]", index);
            CheckKeys(node, new[] { "key", "short", "long", "handles", "adjectives", "plurals", "maxHealth", "maxStamina", "maxAlacrity", "experience", "strength", "dexterity", "intelligence", "wisdom", "constitution", "charisma", "innateWeapons", "knownSpells", "stance" }, ctx);

            var npc = new MUD.Core.NpcTemplates.NpcTemplate { Area = prefix ?? string.Empty };
            var key = Scalar(node, "key", ctx, true);
            if (key != null)
            {
                ctx = string.Format("npc '{0}'", key);
                if (!LocalKeyPattern.IsMatch(key)) { _errors.Add(string.Format("{0}: key must match ^[a-z0-9_]+$.", ctx)); }
                npc.Id = prefix == null ? key : prefix + "." + key;
            }
            var shortText = Text(node, "short", ctx, true);
            var longText = Text(node, "long", ctx, true);
            if (shortText != null) { AddIfProblem(ctx, MUD.Data.RoomRules.CheckShort(shortText)); npc.Short = shortText; }
            if (longText != null) { AddIfProblem(ctx, MUD.Data.RoomRules.CheckLong(longText)); npc.Long = longText; }
            npc.Handles = StringList(node, "handles", ctx);
            npc.Adjectives = StringList(node, "adjectives", ctx);
            npc.Plurals = StringList(node, "plurals", ctx);
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckWords("handles", npc.Handles));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckWords("adjectives", npc.Adjectives));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckWords("plurals", npc.Plurals));

            npc.MaxHealth = Int(node, "maxHealth", ctx);
            npc.MaxStamina = Int(node, "maxStamina", ctx);
            npc.MaxAlacrity = Int(node, "maxAlacrity", ctx);
            npc.Strength = Int(node, "strength", ctx);
            npc.Dexterity = Int(node, "dexterity", ctx);
            npc.Intelligence = Int(node, "intelligence", ctx);
            npc.Wisdom = Int(node, "wisdom", ctx);
            npc.Constitution = Int(node, "constitution", ctx);
            npc.Charisma = Int(node, "charisma", ctx);
            var experience = Scalar(node, "experience", ctx, false);
            if (experience != null)
            {
                if (long.TryParse(experience, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedExperience)) { npc.Experience = parsedExperience; }
                else { _errors.Add(string.Format("{0}: 'experience' must be an integer.", ctx)); }
            }
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckVital("maxHealth", npc.MaxHealth));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckVital("maxStamina", npc.MaxStamina));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckVital("maxAlacrity", npc.MaxAlacrity));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckExperience(npc.Experience));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("strength", npc.Strength));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("dexterity", npc.Dexterity));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("intelligence", npc.Intelligence));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("wisdom", npc.Wisdom));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("constitution", npc.Constitution));
            AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckAbility("charisma", npc.Charisma));

            var weapons = new List<MUD.Core.Fighting.InnateWeapon>();
            var wctx = ctx + ".innateWeapons";
            foreach (var weaponNode in Sequence(node, "innateWeapons", ctx))
            {
                var weaponMap = weaponNode as YamlMappingNode;
                if (weaponMap == null) { _errors.Add(wctx + ": each innate weapon must be a mapping."); continue; }
                CheckKeys(weaponMap, new[] { "name", "damage", "missLine", "penetration", "woundBands" }, wctx);
                var weapon = new MUD.Core.Fighting.InnateWeapon { Name = Scalar(weaponMap, "name", wctx, true) ?? string.Empty, Damage = Scalar(weaponMap, "damage", wctx, true) ?? string.Empty };
                weapon.MissLine = Int(weaponMap, "missLine", wctx) ?? weapon.MissLine;
                weapon.Penetration = Int(weaponMap, "penetration", wctx) ?? weapon.Penetration;
                foreach (var bandNode in Sequence(weaponMap, "woundBands", wctx))
                {
                    var bandMap = bandNode as YamlMappingNode;
                    if (bandMap == null) { _errors.Add(wctx + ": each wound band must be a mapping."); continue; }
                    CheckKeys(bandMap, new[] { "part", "from", "to", "wound" }, wctx + ".woundBands");
                    weapon.WoundBands.Add(new MUD.Core.Fighting.WoundBand
                    {
                        Part = Scalar(bandMap, "part", wctx + ".woundBands", false) ?? MUD.Core.Fighting.WoundBand.AnyPart,
                        From = Int(bandMap, "from", wctx + ".woundBands") ?? -1,
                        To = Int(bandMap, "to", wctx + ".woundBands") ?? -1,
                        Wound = Scalar(bandMap, "wound", wctx + ".woundBands", true) ?? string.Empty,
                    });
                }
                AddIfProblem(wctx, weapon.Check());
                weapons.Add(weapon);
            }
            if (weapons.Count > 0) { npc.InnateWeapons = weapons; }

            var spells = StringList(node, "knownSpells", ctx);
            foreach (var spellKey in spells) { AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckSpellKey(spellKey)); }
            if (spells.Count > 0) { npc.KnownSpells = spells; }

            var stance = Scalar(node, "stance", ctx, false);
            if (stance != null)
            {
                AddIfProblem(ctx, MUD.Core.NpcTemplates.NpcTemplateRules.CheckStance(stance));
                var found = MUD.Core.Fighting.Stance.Find(stance);
                if (found != null && found != MUD.Core.Fighting.Stance.Dodge) { npc.Stance = found.Name; }
            }
            return npc;
        }

        private void AddIfProblem(string ctx, string problem)
        {
            if (problem != null) { _errors.Add(ctx + ": " + problem); }
        }

        private AreaParseResult Fail(string message)
        {
            _errors.Add(message);
            return new AreaParseResult { Errors = _errors };
        }

        private void ParseArea(YamlMappingNode node, AreaDefinition area, out int? defaultZ)
        {
            defaultZ = null;
            CheckKeys(node, new[] { "schema_version", "prefix", "name", "description", "defaults" }, "area");

            var version = Scalar(node, "schema_version", "area", true);
            if (version != null && version != "1")
            {
                _errors.Add(string.Format("area.schema_version: unsupported value '{0}' (supported: 1).", version));
            }

            area.Prefix = Scalar(node, "prefix", "area", true);
            if (area.Prefix != null && !PrefixPattern.IsMatch(area.Prefix))
            {
                _errors.Add(string.Format("area.prefix '{0}' is not a valid key prefix (lowercase letters, digits, '_', segments joined by '.').", area.Prefix));
            }
            area.Name = Scalar(node, "name", "area", true);
            area.Description = Scalar(node, "description", "area", false);

            var defaults = Get(node, "defaults");
            if (defaults != null)
            {
                var defaultsMap = defaults as YamlMappingNode;
                if (defaultsMap == null) { _errors.Add("area.defaults must be a mapping."); return; }
                CheckKeys(defaultsMap, new[] { "coords", "properties" }, "area.defaults");
                var coords = Get(defaultsMap, "coords");
                if (coords != null)
                {
                    var coordsMap = coords as YamlMappingNode;
                    if (coordsMap == null) { _errors.Add("area.defaults.coords must be a mapping."); }
                    else
                    {
                        CheckKeys(coordsMap, new[] { "z" }, "area.defaults.coords");
                        defaultZ = Int(coordsMap, "z", "area.defaults.coords");
                    }
                }
                var props = Get(defaultsMap, "properties");
                if (props != null && !(props is YamlSequenceNode && ((YamlSequenceNode)props).Children.Count == 0))
                {
                    _errors.Add("area.defaults.properties: only an empty list is supported for now.");
                }
            }
        }


        // The room's 'shop' key (specs/SHOPS.md): sellPercent, buyPercent (whole numbers, 0 or more) and stock (a list of 'template' and 'count'). The stock is the STARTING stock.
        private MUD.Core.GameObjects.ShopRoom ParseShop(YamlNode node, string ctx)
        {
            var map = node as YamlMappingNode;
            if (map == null) { _errors.Add(ctx + ": 'shop' must be a mapping."); return null; }
            var sctx = ctx + ".shop";
            CheckKeys(map, new[] { "sellPercent", "buyPercent", "stock" }, sctx);
            var shop = new MUD.Core.GameObjects.ShopRoom(null);
            int? sell = Int(map, "sellPercent", sctx);
            int? buy = Int(map, "buyPercent", sctx);
            if (sell.HasValue) { shop.SellPercent = sell.Value; }
            if (buy.HasValue) { shop.BuyPercent = buy.Value; }
            if (shop.SellPercent < 0 || shop.BuyPercent < 0) { _errors.Add(sctx + ": the percents cannot be negative."); }
            foreach (var entryNode in Sequence(map, "stock", sctx))
            {
                var entryMap = entryNode as YamlMappingNode;
                if (entryMap == null) { _errors.Add(sctx + ": each stock entry must be a mapping."); continue; }
                CheckKeys(entryMap, new[] { "template", "count" }, sctx + ".stock");
                string template = Scalar(entryMap, "template", sctx + ".stock", true);
                int count = Int(entryMap, "count", sctx + ".stock") ?? 1;
                if (count < 1) { _errors.Add(sctx + ".stock: count must be 1 or more."); }
                if (template != null) { shop.StartingStock.Add(new MUD.Core.GameObjects.ShopStockEntry { Template = template, Count = count }); }
            }
            return shop;
        }

        // The room's 'type' (specs/ROOM_FILES.md section 4a): one of Room.Kinds, 'room' when absent. A 'shop' key with no 'type' is read as type shop (old files). The 'shop' key
        // is only for a shop.
        private void ParseKind(YamlMappingNode node, RoomDefinition room, string ctx)
        {
            string type = Scalar(node, "type", ctx, false);
            bool hasShop = Get(node, "shop") != null;
            if (type != null && !MUD.Core.GameObjects.Room.Kinds.Contains(type))
            {
                _errors.Add(string.Format("{0}: 'type' must be one of {1}.", ctx, string.Join(", ", MUD.Core.GameObjects.Room.Kinds)));
                return;
            }
            room.Kind = type ?? (hasShop ? MUD.Core.GameObjects.ShopRoom.KindName : MUD.Core.GameObjects.Room.PlainKindName);
            if (room.Kind != MUD.Core.GameObjects.ShopRoom.KindName)
            {
                if (hasShop) { _errors.Add(string.Format("{0}: 'shop' is only for a room of type shop.", ctx)); }
                return;
            }
            room.Shop = (hasShop ? ParseShop(Get(node, "shop"), ctx) : null) ?? new MUD.Core.GameObjects.ShopRoom(null);
        }

        private RoomDefinition ParseRoom(YamlMappingNode node, int index, string prefix, int? defaultZ)
        {
            var ctx = string.Format("rooms[{0}]", index);
            CheckKeys(node, new[] { "key", "short", "long", "handles", "adjectives", "plurals", "coords", "exits", "features", "properties", "behaviors", "class", "outside", "light", "nightDescription", "sunsetMessage", "sunriseMessage", "type", "shop" }, ctx);

            var room = new RoomDefinition();
            room.LocalKey = Scalar(node, "key", ctx, true);
            if (room.LocalKey != null)
            {
                ctx = string.Format("room '{0}'", room.LocalKey);
                if (!LocalKeyPattern.IsMatch(room.LocalKey))
                {
                    _errors.Add(string.Format("{0}: key must match ^[a-z0-9_]+$.", ctx));
                }
                room.FullKey = prefix == null ? room.LocalKey : prefix + "." + room.LocalKey;
            }
            room.Short = Text(node, "short", ctx, true);
            room.Long = Text(node, "long", ctx, true);
            if (room.Short != null)
            {
                var problem = MUD.Data.RoomRules.CheckShort(room.Short);
                if (problem != null) { _errors.Add(ctx + ": " + problem); }
            }
            if (room.Long != null)
            {
                var problem = MUD.Data.RoomRules.CheckLong(room.Long);
                if (problem != null) { _errors.Add(ctx + ": " + problem); }
            }
            room.NightDescription = NullIfEmpty(Text(node, "nightDescription", ctx, false));
            if (room.NightDescription != null)
            {
                var nightProblem = MUD.Data.RoomRules.CheckLong(room.NightDescription);
                if (nightProblem != null) { _errors.Add(ctx + ": night " + nightProblem); }
            }
            room.SunsetMessage = NullIfEmpty(Text(node, "sunsetMessage", ctx, false));
            room.SunriseMessage = NullIfEmpty(Text(node, "sunriseMessage", ctx, false));
            var outside = Scalar(node, "outside", ctx, false);
            if (outside == "true") { room.Outside = true; }
            else if (outside != null && outside != "false") { _errors.Add(ctx + ": 'outside' must be true or false."); }
            var light = Scalar(node, "light", ctx, false);
            if (light != null)
            {
                if (byte.TryParse(light, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var level)) { room.Light = level; }
                else { _errors.Add(ctx + ": 'light' must be a whole number from 0 to 255."); }
            }
            ParseKind(node, room, ctx);
            room.Handles = StringList(node, "handles", ctx);
            room.Adjectives = StringList(node, "adjectives", ctx);
            room.Plurals = StringList(node, "plurals", ctx);

            if (Get(node, "class") != null && Scalar(node, "class", ctx, false) != null)
            {
                _errors.Add(string.Format("{0}: 'class' is not supported by this importer yet.", ctx));
            }

            room.Z = defaultZ;
            var coords = Get(node, "coords");
            if (coords != null)
            {
                var coordsMap = coords as YamlMappingNode;
                if (coordsMap == null) { _errors.Add(ctx + ": coords must be a mapping."); }
                else
                {
                    CheckKeys(coordsMap, new[] { "x", "y", "z" }, ctx + ".coords");
                    room.X = Int(coordsMap, "x", ctx + ".coords");
                    room.Y = Int(coordsMap, "y", ctx + ".coords");
                    var z = Int(coordsMap, "z", ctx + ".coords");
                    if (z.HasValue) { room.Z = z; }
                }
            }

            foreach (var exitNode in Sequence(node, "exits", ctx))
            {
                var exitMap = exitNode as YamlMappingNode;
                if (exitMap == null) { _errors.Add(ctx + ": each exit must be a mapping."); continue; }
                CheckKeys(exitMap, new[] { "dir", "to", "reverse" }, ctx + ".exits");
                var exit = new ExitDefinition
                {
                    Dir = Scalar(exitMap, "dir", ctx + ".exits", true),
                    To = Scalar(exitMap, "to", ctx + ".exits", true),
                    Reverse = Scalar(exitMap, "reverse", ctx + ".exits", false)
                };
                if (exit.To != null && !exit.To.Contains(".") && prefix != null) { exit.To = prefix + "." + exit.To; }
                if (exit.Dir != null)
                {
                    var dirProblem = MUD.Data.RoomRules.CheckDirection(exit.Dir);
                    if (dirProblem != null) { _errors.Add(ctx + ": " + dirProblem); }
                }
                if (exit.To != null)
                {
                    var toProblem = MUD.Data.RoomRules.CheckRoomKeyReference(exit.To);
                    if (toProblem != null) { _errors.Add(ctx + ": " + toProblem); }
                }
                room.Exits.Add(exit);
            }

            foreach (var featureNode in Sequence(node, "features", ctx))
            {
                var featureMap = featureNode as YamlMappingNode;
                if (featureMap == null) { _errors.Add(ctx + ": each feature must be a mapping."); continue; }
                CheckKeys(featureMap, new[] { "short", "long", "room_line", "detail", "handles", "adjectives", "plurals", "nightDescription" }, ctx + ".features");
                var fctx = ctx + ".features";
                // `detail` is a deprecated alias of `long` (one look text per feature): a non-empty detail wins, and long is then optional.
                var detail = NullIfEmpty(Text(featureMap, "detail", fctx, false));
                var longText = Text(featureMap, "long", fctx, detail == null);
                var shortText = Text(featureMap, "short", fctx, true);
                if (detail != null)
                {
                    if (!string.IsNullOrEmpty(longText)) { _warnings.Add("feature " + shortText + ": detail merged into long; remove detail"); }
                    longText = detail;
                }
                var feature = new FeatureDefinition
                {
                    Short = shortText,
                    Long = longText,
                    NightDescription = NullIfEmpty(Text(featureMap, "nightDescription", fctx, false)),
                    RoomLine = NullIfEmpty(Text(featureMap, "room_line", fctx, false)),
                    Handles = StringList(featureMap, "handles", fctx),
                    Adjectives = StringList(featureMap, "adjectives", fctx),
                    Plurals = StringList(featureMap, "plurals", fctx)
                };
                ParseFeatureGen(featureMap, feature, fctx);
                room.Features.Add(feature);
            }

            room.Properties = ParseProperties(node, ctx);
            room.Behaviors = ParseBehaviors(node, ctx);
            room.Gen = ParseRoomGen(node, ctx);
            return room;
        }

        // Room 'x-gen' (specs/TERRAIN_GENERATORS.md 5.1): map (required), terrain, seed, libVersion. Absent for authored rooms.
        private GenInfo ParseRoomGen(YamlMappingNode node, string ctx)
        {
            var genNode = Get(node, "x-gen");
            if (genNode == null) { return null; }
            var genMap = genNode as YamlMappingNode;
            if (genMap == null) { _errors.Add(ctx + ": x-gen must be a mapping."); return null; }
            var gctx = ctx + ".x-gen";
            CheckKeys(genMap, new[] { "map", "terrain", "seed", "libVersion" }, gctx);
            return new GenInfo
            {
                Map = Scalar(genMap, "map", gctx, true),
                Terrain = Scalar(genMap, "terrain", gctx, false),
                Seed = Scalar(genMap, "seed", gctx, false),
                LibVersion = Int(genMap, "libVersion", gctx)
            };
        }

        // Feature 'x-gen' (section 5.2): templateId and templateVersion, both required when the key is present.
        private void ParseFeatureGen(YamlMappingNode featureMap, FeatureDefinition feature, string fctx)
        {
            var genNode = Get(featureMap, "x-gen");
            if (genNode == null) { return; }
            var genMap = genNode as YamlMappingNode;
            if (genMap == null) { _errors.Add(fctx + ": x-gen must be a mapping."); return; }
            var gctx = fctx + ".x-gen";
            CheckKeys(genMap, new[] { "templateId", "templateVersion" }, gctx);
            feature.TemplateId = Scalar(genMap, "templateId", gctx, true);
            feature.TemplateVersion = Int(genMap, "templateVersion", gctx);
            if (feature.TemplateVersion == null && Get(genMap, "templateVersion") == null) { _errors.Add(gctx + ": templateVersion is required."); }
        }

        // The item property keys of a reward: weight, hands, wearable, slots. A key that is absent stays null. An inline reward is checked
        // here by the item rules (ItemProperties.Check); a 'template:' reward is checked by the importer once the template's values are in.
        private void ParseItemProperties(YamlMappingNode rewardMap, ItemDefinition reward, string rctx)
        {
            reward.Weight = Int(rewardMap, "weight", rctx);
            reward.Value = Int(rewardMap, "value", rctx);
            reward.Hands = Int(rewardMap, "hands", rctx);
            if (Get(rewardMap, "wearable") != null)
            {
                var text = Scalar(rewardMap, "wearable", rctx, false);
                if (text == "true") { reward.Wearable = true; }
                else if (text == "false") { reward.Wearable = false; }
                else if (text != null) { _errors.Add(rctx + ": 'wearable' must be true or false."); }
            }
            if (Get(rewardMap, "slots") != null) { reward.Slots = StringList(rewardMap, "slots", rctx); }
            reward.MissLine = Int(rewardMap, "missLine", rctx);
            reward.Penetration = Int(rewardMap, "penetration", rctx);
            reward.Scaling = Int(rewardMap, "scaling", rctx);
            if (reward.TemplateRef == null)
            {
                // The item kind and a weapon's two skills (specs/ITEM_KINDS.md). A kind of the list is made by InventoryItem.Create; none = plain.
                reward.Kind = Scalar(rewardMap, "kind", rctx, false);
                var polearmText = Scalar(rewardMap, "polearm", rctx, false);
                if (polearmText == "true") { reward.Polearm = true; }
                else if (polearmText == "false") { reward.Polearm = false; }
                else if (polearmText != null) { _errors.Add(rctx + ": 'polearm' must be true or false."); }
                reward.Damage = Scalar(rewardMap, "damage", rctx, false);
                var kindProblem = MUD.Core.ItemTemplates.ItemTemplateRules.CheckKind(reward.Kind);
                if (kindProblem != null) { _errors.Add(rctx + ": " + kindProblem); }
                else if (reward.Kind == MUD.Core.GameObjects.Weapon.KindName)
                {
                    var weaponProblem = MUD.Core.GameObjects.Weapon.Check(reward.Hands.GetValueOrDefault(), reward.Polearm.GetValueOrDefault(), reward.Damage);
                    if (weaponProblem != null) { _errors.Add(rctx + ": " + weaponProblem); }
                }
                else if (reward.Polearm != null || reward.Damage != null) { _errors.Add(rctx + ": polearm and damage are only for a weapon."); }
                var typedCount = Int(rewardMap, "count", rctx);
                if (reward.Kind == MUD.Core.GameObjects.Coins.KindName)
                {
                    reward.Count = typedCount ?? 1;
                    var countProblem = MUD.Core.ItemTemplates.ItemTemplateRules.CheckCount(reward.Count);
                    if (countProblem != null) { _errors.Add(rctx + ": " + countProblem); }
                }
                else if (typedCount != null) { _errors.Add(rctx + ": count is only for coins."); }
                if (reward.Kind != MUD.Core.GameObjects.Weapon.KindName && (reward.MissLine != null || reward.Penetration != null)) { _errors.Add(rctx + ": missLine and penetration are only for a weapon."); }
                if (reward.Kind != MUD.Core.GameObjects.Shield.KindName && reward.Scaling != null) { _errors.Add(rctx + ": scaling is only for a shield."); }
                var problem = reward.PropertiesOver(null).Check();
                if (problem != null) { _errors.Add(rctx + ": " + problem); }
            }
        }

        // Reward 'x-gen' (provenance of a reward the importer copied from an item template, written by the exporter): templateId and
        // templateVersion, both required when the key is present. A hand-written inline reward has none.
        private void ParseRewardGen(YamlMappingNode rewardMap, ItemDefinition reward, string rctx)
        {
            var genNode = Get(rewardMap, "x-gen");
            if (genNode == null) { return; }
            var genMap = genNode as YamlMappingNode;
            if (genMap == null) { _errors.Add(rctx + ": x-gen must be a mapping."); return; }
            var gctx = rctx + ".x-gen";
            CheckKeys(genMap, new[] { "templateId", "templateVersion" }, gctx);
            reward.TemplateId = Scalar(genMap, "templateId", gctx, true);
            reward.TemplateVersion = Int(genMap, "templateVersion", gctx);
            if (reward.TemplateVersion == null && Get(genMap, "templateVersion") == null) { _errors.Add(gctx + ": templateVersion is required."); }
        }

        // The 'behaviors:' list of a room: hook, module, type, and optional priority, config (a mapping) and
        // schema_version. Every problem is collected; a duplicate (hook, module, type) in one list is an error.
        private List<MUD.Core.Behaviors.BehaviorRef> ParseBehaviors(YamlMappingNode owner, string ctx)
        {
            var result = new List<MUD.Core.Behaviors.BehaviorRef>();
            var bctx = ctx + ".behaviors";
            foreach (var behaviorNode in Sequence(owner, "behaviors", ctx))
            {
                var map = behaviorNode as YamlMappingNode;
                if (map == null) { _errors.Add(bctx + ": each behavior must be a mapping."); continue; }
                CheckKeys(map, new[] { "hook", "module", "type", "priority", "config", "schema_version" }, bctx);

                var entry = new MUD.Core.Behaviors.BehaviorRef
                {
                    Hook = Scalar(map, "hook", bctx, true),
                    Module = Scalar(map, "module", bctx, true),
                    Type = Scalar(map, "type", bctx, true),
                    Priority = Int(map, "priority", bctx) ?? 0,
                    SchemaVersion = Int(map, "schema_version", bctx) ?? 1
                };

                var configNode = Get(map, "config");
                if (configNode != null)
                {
                    var configMap = configNode as YamlMappingNode;
                    if (configMap == null) { _errors.Add(bctx + ": 'config' must be a mapping."); }
                    else { entry.Config = (BsonDocument)ToBson(configMap); }
                }

                if (entry.Hook == null || entry.Module == null || entry.Type == null) { continue; }
                var problem = entry.Validate();
                if (problem != null) { _errors.Add(string.Format("{0} ({1}): {2}", bctx, entry, problem)); continue; }
                if (result.Any(e => e.HasSameBinding(entry.Hook, entry.Module, entry.Type)))
                {
                    _errors.Add(string.Format("{0}: duplicate behavior ({1}).", bctx, entry));
                    continue;
                }
                result.Add(entry);
            }
            return result;
        }

        // Converts a YAML node to BSON. Plain scalars become booleans, integers, doubles or null where they read as
        // such; quoted scalars are always strings.
        private static BsonValue ToBson(YamlNode node)
        {
            var map = node as YamlMappingNode;
            if (map != null)
            {
                var doc = new BsonDocument();
                foreach (var pair in map.Children)
                {
                    var key = ((pair.Key as YamlScalarNode)?.Value) ?? "";
                    doc[key] = ToBson(pair.Value);
                }
                return doc;
            }
            var seq = node as YamlSequenceNode;
            if (seq != null) { return new BsonArray(seq.Children.Select(ToBson)); }

            var scalar = (YamlScalarNode)node;
            var text = scalar.Value;
            if (text == null) { return BsonNull.Value; }
            if (scalar.Style != ScalarStyle.Plain) { return new BsonString(text); }
            if (text == "~" || text == "null") { return BsonNull.Value; }
            if (text == "true") { return BsonBoolean.True; }
            if (text == "false") { return BsonBoolean.False; }
            if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i)) { return new BsonInt32(i); }
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) { return new BsonInt64(l); }
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) && !double.IsInfinity(d)) { return new BsonDouble(d); }
            return new BsonString(text);
        }

        private List<SearchPropertyDefinition> ParseProperties(YamlMappingNode owner, string ctx)
        {
            var result = new List<SearchPropertyDefinition>();
            foreach (var propNode in Sequence(owner, "properties", ctx))
            {
                var propMap = propNode as YamlMappingNode;
                if (propMap == null) { _errors.Add(ctx + ": each property must be a mapping."); continue; }
                var pctx = ctx + ".properties";
                CheckKeys(propMap, new[] { "behavior", "id", "params" }, pctx);
                var behavior = Scalar(propMap, "behavior", pctx, true);
                var id = Scalar(propMap, "id", pctx, true);
                if (behavior == null) { continue; }
                if (behavior != "search")
                {
                    _errors.Add(string.Format("{0}: unknown behavior '{1}' (registered: search).", pctx, behavior));
                    continue;
                }

                var prop = new SearchPropertyDefinition { Id = id };
                var paramsMap = Get(propMap, "params") as YamlMappingNode;
                if (paramsMap == null) { _errors.Add(pctx + ": 'params' is required and must be a mapping."); result.Add(prop); continue; }
                var sctx = pctx + " (search" + (id == null ? "" : " '" + id + "'") + ")";
                CheckKeys(paramsMap, new[] { "target", "refresh_ms", "reward", "discovery" }, sctx);
                prop.Target = Scalar(paramsMap, "target", sctx, true);
                prop.RefreshMs = Int(paramsMap, "refresh_ms", sctx) ?? 0;
                if (Get(paramsMap, "refresh_ms") == null) { _errors.Add(sctx + ": 'refresh_ms' is required."); }
                else if (prop.RefreshMs < 0) { _errors.Add(sctx + ": 'refresh_ms' must not be negative."); }

                var rewardNode = Get(paramsMap, "reward");
                var rewardMap = rewardNode as YamlMappingNode;
                var discoveryNode = Get(paramsMap, "discovery");
                if (rewardNode == null && discoveryNode == null) { _errors.Add(sctx + ": needs a 'reward', a 'discovery', or both."); }
                if (rewardNode != null && rewardMap == null) { _errors.Add(sctx + ": 'reward' must be a mapping."); }
                if (discoveryNode != null)
                {
                    var discoveryMap = discoveryNode as YamlMappingNode;
                    if (discoveryMap == null) { _errors.Add(sctx + ": 'discovery' must be a mapping."); }
                    else
                    {
                        CheckKeys(discoveryMap, new[] { "id", "found", "again" }, sctx + ".discovery");
                        prop.Discovery = new DiscoveryDefinition
                        {
                            Id = Scalar(discoveryMap, "id", sctx + ".discovery", true),
                            Found = Text(discoveryMap, "found", sctx + ".discovery", false),
                            Again = Text(discoveryMap, "again", sctx + ".discovery", false)
                        };
                    }
                }
                if (rewardMap != null)
                {
                    var rctx = sctx + ".reward";
                    CheckKeys(rewardMap, new[] { "short", "long", "handles", "adjectives", "plurals", "template", "weight", "value", "hands", "wearable", "slots", "kind", "polearm", "damage", "missLine", "penetration", "scaling", "count" }, rctx);
                    if (Get(rewardMap, "template") != null)
                    {
                        // A reference to an item template (specs/ROOM_FILES.md): the importer copies the template's fields. Only short and
                        // long may accompany it, as overrides.
                        foreach (var inline in new[] { "handles", "adjectives", "plurals", "kind", "polearm", "damage", "count" })
                        {
                            if (Get(rewardMap, inline) != null) { _errors.Add(rctx + ": '" + inline + "' cannot be given with 'template' (only 'short' and 'long' override the template; the kind comes from the template)."); }
                        }
                        var templateId = Scalar(rewardMap, "template", rctx, true);
                        if (templateId != null)
                        {
                            var dot = templateId.LastIndexOf('.');
                            var problem = dot <= 0 ? "id must be '<area>.<local key>'." : MUD.Core.ItemTemplates.ItemTemplateRules.CheckId(templateId, templateId.Substring(0, dot));
                            if (problem != null) { _errors.Add(rctx + ": 'template' is not a template id (" + problem + ")"); templateId = null; }
                        }
                        prop.Reward = new ItemDefinition
                        {
                            TemplateRef = templateId,
                            Short = Text(rewardMap, "short", rctx, false),
                            Long = Text(rewardMap, "long", rctx, false),
                        };
                        ParseItemProperties(rewardMap, prop.Reward, rctx);
                    }
                    else
                    {
                        prop.Reward = new ItemDefinition
                        {
                            Short = Text(rewardMap, "short", rctx, true),
                            Long = Text(rewardMap, "long", rctx, true),
                            Handles = StringList(rewardMap, "handles", rctx),
                            Adjectives = StringList(rewardMap, "adjectives", rctx),
                            Plurals = StringList(rewardMap, "plurals", rctx)
                        };
                        ParseItemProperties(rewardMap, prop.Reward, rctx);
                        ParseRewardGen(rewardMap, prop.Reward, rctx);
                    }
                }
                result.Add(prop);
            }
            return result;
        }

        // ---- helpers ----

        private static YamlNode Get(YamlMappingNode map, string key)
        {
            foreach (var pair in map.Children)
            {
                if ((pair.Key as YamlScalarNode)?.Value == key) { return pair.Value; }
            }
            return null;
        }

        private void CheckKeys(YamlMappingNode map, string[] allowed, string ctx)
        {
            foreach (var pair in map.Children)
            {
                var key = (pair.Key as YamlScalarNode)?.Value;
                if (key == null) { _errors.Add(ctx + ": non-scalar key."); continue; }
                if (key.StartsWith("x-")) { continue; }
                if (!allowed.Contains(key)) { _errors.Add(string.Format("{0}: unknown key '{1}'.", ctx, key)); }
            }
        }

        private string Scalar(YamlMappingNode map, string key, string ctx, bool required)
        {
            var node = Get(map, key);
            if (node == null)
            {
                if (required) { _errors.Add(string.Format("{0}: '{1}' is required.", ctx, key)); }
                return null;
            }
            var scalar = node as YamlScalarNode;
            if (scalar == null) { _errors.Add(string.Format("{0}: '{1}' must be a scalar.", ctx, key)); return null; }
            if (scalar.Value == null || scalar.Value == "~" || scalar.Value == "null")
            {
                if (required) { _errors.Add(string.Format("{0}: '{1}' is required.", ctx, key)); }
                return null;
            }
            return scalar.Value;
        }

        private string Text(YamlMappingNode map, string key, string ctx, bool required)
        {
            var value = Scalar(map, key, ctx, required);
            return value == null ? null : NormalizeText(value);
        }

        // An empty optional text is the same as an absent one, so the stored value is stable.
        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        // Spec section 11: trim trailing whitespace per line and overall, LF line endings.
        public static string NormalizeText(string value)
        {
            return MUD.Data.RoomRules.NormalizeText(value);
        }

        private int? Int(YamlMappingNode map, string key, string ctx)
        {
            var value = Scalar(map, key, ctx, false);
            if (value == null) { return null; }
            int parsed;
            if (!int.TryParse(value, out parsed)) { _errors.Add(string.Format("{0}: '{1}' must be an integer.", ctx, key)); return null; }
            return parsed;
        }

        private List<string> StringList(YamlMappingNode map, string key, string ctx)
        {
            var result = new List<string>();
            foreach (var item in Sequence(map, key, ctx))
            {
                var scalar = item as YamlScalarNode;
                if (scalar == null || scalar.Value == null) { _errors.Add(string.Format("{0}: '{1}' must be a list of strings.", ctx, key)); continue; }
                result.Add(scalar.Value);
            }
            return result;
        }

        private IEnumerable<YamlNode> Sequence(YamlMappingNode map, string key, string ctx)
        {
            var node = Get(map, key);
            if (node == null) { return Enumerable.Empty<YamlNode>(); }
            var seq = node as YamlSequenceNode;
            if (seq == null)
            {
                var scalar = node as YamlScalarNode;
                if (scalar != null && (scalar.Value == null || scalar.Value == "~" || scalar.Value == "null")) { return Enumerable.Empty<YamlNode>(); }
                _errors.Add(string.Format("{0}: '{1}' must be a list.", ctx, key));
                return Enumerable.Empty<YamlNode>();
            }
            return seq.Children;
        }
    }

    public class AreaParseResult
    {
        public AreaDefinition Area { get; set; }

        public List<string> Errors { get; set; } = new List<string>();

        public List<string> Warnings { get; set; } = new List<string>();
    }
}
