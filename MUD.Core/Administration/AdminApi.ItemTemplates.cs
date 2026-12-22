using MUD.Core.Repositories.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Behaviors;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Data;
using MUD.Core.Behaviors.Catalogue;

namespace MUD.Core.Administration
{
    // Item template calls of the Admin service (specs/ADMIN_API.md "Item templates", specs/ITEM_TEMPLATES.md).
    public sealed partial class AdminApi
    {
        public const string ItemTemplateUnavailableMessage = "The item template library is not available.";
        public const string ItemTemplateAlreadyExistsMessage = "An item template with that id already exists.";
        public const string ItemTemplateNotFoundMessage = "No item template with that id exists.";
        public const string ItemTemplateWriteFailedMessage = "The item template could not be written. Nothing was changed.";
        public const string ItemTemplateNothingChangedMessage = "Nothing was changed.";
        public const string ItemTemplateEntity = "item_template";

        private readonly IItemTemplateRepository _itemTemplates;

        // ------------------------------------------------------------------ reads (creator or admin)

        public ListItemTemplatesReply ListItemTemplates(ListItemTemplatesRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListItemTemplatesReply();
            if (_itemTemplates == null) { return reply; }
            string area = (request.Area ?? string.Empty).Trim();
            IReadOnlyList<ItemTemplate> all = ReadItemTemplates(() => _itemTemplates.List(area.Length == 0 ? null : area));
            reply.Templates.AddRange(all.Select(ToRecord));
            return reply;
        }

        public GetItemTemplateReply GetItemTemplate(ItemTemplateIdRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            ItemTemplate found = _itemTemplates == null ? null : ReadItemTemplates(() => _itemTemplates.Get((request.Id ?? string.Empty).Trim()));
            return found == null ? new GetItemTemplateReply { Found = false } : new GetItemTemplateReply { Found = true, Template = ToRecord(found) };
        }

        // Where copies of a template are stored (specs/ITEM_TEMPLATES.md "Referenced by"): the search rewards the importer filled from it.
        // Read-only; each reference says which version was copied and whether the template has moved on since.
        public ListItemTemplateReferencesReply ListItemTemplateReferences(ItemTemplateIdRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListItemTemplateReferencesReply();
            string id = (request.Id ?? string.Empty).Trim();
            ItemTemplate template = _itemTemplates == null || id.Length == 0 ? null : ReadItemTemplates(() => _itemTemplates.Get(id));
            if (template == null) { return reply; }
            reply.CurrentVersion = template.Version;
            foreach (ItemTemplateReference r in ScanItemTemplateReferences(id))
            {
                reply.References.Add(new ItemTemplateReferenceRecord { RoomKey = r.RoomKey, EntryId = r.EntryId, TemplateVersion = r.TemplateVersion, Stale = r.TemplateVersion < template.Version });
            }
            return reply;
        }

        public static string ItemTemplateReferencedMessage(int count)
        {
            return "This item template is still used by " + count + (count == 1 ? " search reward" : " search rewards") + ". Nothing was changed.";
        }

        // With no queries source nothing can be counted. A failing scan stops the delete: an unknown count is not "none".
        private List<ItemTemplateReference> ScanItemTemplateReferences(string id)
        {
            try { return ItemTemplateReferences.Scan(_rooms.WithTemplateReward(id), id); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Item template reference scan failed (" + ex.GetType().Name + ").");
                throw new AdminCallException(AdminFailure.Unavailable, "The rooms could not be read.");
            }
        }

        // The store throws when the database cannot be reached; the caller sees "core could not answer" (gRPC Unavailable), not a result code.
        private T ReadItemTemplates<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Item template read failed (" + ex.GetType().Name + ").");
                throw new AdminCallException(AdminFailure.Unavailable, "The item templates could not be read.");
            }
        }

        // ------------------------------------------------------------------ writes (creator or admin, audited first)

        public ItemTemplateEditReply CreateItemTemplate(SaveItemTemplateRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveItemTemplate(actor, request.Template, create: true));
        }

        public ItemTemplateEditReply UpdateItemTemplate(SaveItemTemplateRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveItemTemplate(actor, request.Template, create: false));
        }

        public ItemTemplateEditReply DeleteItemTemplate(ItemTemplateIdRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => RemoveItemTemplate(actor, request.Id));
        }

        private ItemTemplateEditReply SaveItemTemplate(Actor actor, ItemTemplateRecord record, bool create)
        {
            if (_itemTemplates == null) { return ItemTemplateReply(AdminResult.Refused, ItemTemplateUnavailableMessage); }
            if (record == null) { return ItemTemplateReply(AdminResult.Invalid, null, new[] { AdminPlayerValidator.Error("record", "The item template is missing.") }); }

            var errors = new List<FieldError>();
            ItemTemplate entry = ValidateItemTemplate(record, errors);
            if (errors.Count == 0)
            {
                // Backstop: the area must have a record (the website offers only existing areas).
                FieldError noArea = ItemTemplateMissingAreaError(entry.Area);
                if (noArea != null) { errors.Add(noArea); }
            }
            if (errors.Count > 0) { return ItemTemplateReply(AdminResult.Invalid, null, errors); }

            ItemTemplate stored;
            try { stored = _itemTemplates.Get(entry.Id); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return ItemTemplateFailed("read", ex); }
            if (create && stored != null) { return ItemTemplateReply(AdminResult.AlreadyExists, ItemTemplateAlreadyExistsMessage); }
            if (!create && stored == null) { return ItemTemplateReply(AdminResult.NotFound, ItemTemplateNotFoundMessage); }

            // The catalogue check (specs/BEHAVIOR_CATALOGUE.md "The editor"): an entry sent back as stored is kept as it is, anything new or changed is checked.
            var warnings = new List<string>();
            BehaviorCheck behaviorCheck = BehaviorValidator.Check(BehaviorKinds.Item, stored == null ? null : stored.Behaviors, entry.Behaviors, BehaviorLookup());
            if (behaviorCheck.Problems.Count > 0)
            {
                return ItemTemplateReply(AdminResult.Invalid, null, behaviorCheck.Problems.Select(p => AdminPlayerValidator.Error(p.Field, p.Message)));
            }
            warnings.AddRange(behaviorCheck.Warnings);
            if (stored != null)
            {
                // An entry sent back as stored keeps the stored object (its schema version stays).
                entry.Behaviors = entry.Behaviors.Select(n => stored.Behaviors.FirstOrDefault(s => s != null && BehaviorValidator.SameEntry(s, n)) ?? n).ToList();
            }

            var rows = new List<FieldChange>();
            if (create)
            {
                entry.Version = 1;
                rows.Add(new FieldChange("*create*", BsonNull.Value, entry.ToDefinitionDocument()));
            }
            else
            {
                BsonDocument before = stored.ToDefinitionDocument();
                BsonDocument after = entry.ToDefinitionDocument();
                foreach (string field in new[] { "short", "long", "handles", "adjectives", "plurals", "components", "weight", "value", "hands", "wearable", "slots", "armor", "covers", "woundBands", "kind", "polearm", "damage", "missLine", "penetration", "scaling", "uses", "maxUses", "capacity", "count" })
                {
                    BsonValue old = before.TryGetValue(field, out BsonValue o) ? o : BsonNull.Value;
                    BsonValue now = after.TryGetValue(field, out BsonValue n) ? n : BsonNull.Value;
                    if (!old.Equals(now)) { rows.Add(new FieldChange(field, old, now)); }
                }
                // Behaviors: one row per entry added, removed or changed (a pure reorder is stored but has no row of its own).
                List<FieldChange> behaviorRows = BehaviorAuditRows(stored.Behaviors, entry.Behaviors);
                rows.AddRange(behaviorRows);
                bool reordered = behaviorRows.Count == 0 && !before.GetValue("behaviors", BsonNull.Value).Equals(after.GetValue("behaviors", BsonNull.Value));
                if (rows.Count == 0 && !reordered) { return WithWarnings(ItemTemplateReply(AdminResult.NoChange, ItemTemplateNothingChangedMessage, null, stored), warnings); }
                if (reordered) { rows.Add(new FieldChange("behaviors", before.GetValue("behaviors", BsonNull.Value), after.GetValue("behaviors", BsonNull.Value))); }
                entry.Version = stored.Version + 1;
                rows.Add(new FieldChange("version", stored.Version, entry.Version));
            }

            List<AuditRecord> entries = BuildEntries(actor, ItemTemplateEntity, entry.Id, entry.Id, rows);
            if (!TryAudit(entries)) { return ItemTemplateReply(AdminResult.AuditFailed, null); }

            bool written;
            try { written = create ? _itemTemplates.Insert(entry, actor.Player.PlayerName) : _itemTemplates.Replace(entry, actor.Player.PlayerName); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return ItemTemplateFailed("write", ex);
            }
            Finish(entries, written);
            // Someone else created or removed the id between our read and our write.
            if (!written) { return create ? ItemTemplateReply(AdminResult.AlreadyExists, ItemTemplateAlreadyExistsMessage) : ItemTemplateReply(AdminResult.NotFound, ItemTemplateNotFoundMessage); }
            return WithWarnings(ItemTemplateReply(AdminResult.Ok, null, null, entry), warnings);
        }

        private static ItemTemplateEditReply WithWarnings(ItemTemplateEditReply reply, List<string> warnings)
        {
            reply.Warnings.AddRange(warnings);
            return reply;
        }

        // Normalizes the record into an entry and lists every broken rule (fixed sentences, nothing echoed). Null lists count as empty.
        private static ItemTemplate ValidateItemTemplate(ItemTemplateRecord record, List<FieldError> errors)
        {
            string id = (record.Id ?? string.Empty).Trim();
            string area = (record.Area ?? string.Empty).Trim();
            string shortText = RoomRules.NormalizeText(record.Short ?? string.Empty);
            string longText = RoomRules.NormalizeText(record.Long ?? string.Empty);
            var entry = new ItemTemplate { Id = id, Area = area, Short = shortText, Long = longText };

            Add(errors, "Id", ItemTemplateRules.CheckId(id, area));
            Add(errors, "Short", RoomRules.CheckShort(shortText));
            Add(errors, "Long", RoomRules.CheckLong(longText));
            entry.Handles = Words(errors, "Handles", record.Handles);
            entry.Adjectives = Words(errors, "Adjectives", record.Adjectives);
            entry.Plurals = Words(errors, "Plurals", record.Plurals);

            Add(errors, "ComponentsJson", ItemTemplateRules.ParseComponents(record.ComponentsJson, out BsonDocument components));
            entry.Components = components;

            // Item properties (ItemProperties.Check, the rules of card 1). Each field is judged alone so the message names its field.
            var slots = (record.Slots ?? new Google.Protobuf.Collections.RepeatedField<string>()).Select(s => (s ?? string.Empty).Trim()).ToList();
            Add(errors, "Weight", ItemTemplateRules.CheckProperties(new ItemProperties { Weight = record.Weight }));
            Add(errors, "Value", ItemTemplateRules.CheckProperties(new ItemProperties { Value = record.Value }));
            Add(errors, "Hands", ItemTemplateRules.CheckProperties(new ItemProperties { Hands = record.Hands }));
            Add(errors, "Slots", ItemTemplateRules.CheckProperties(new ItemProperties { Slots = slots }));
            var covers = (record.Covers ?? new Google.Protobuf.Collections.RepeatedField<string>()).Select(s => (s ?? string.Empty).Trim()).ToList();
            var bands = (record.WoundBands ?? new Google.Protobuf.Collections.RepeatedField<WoundBandRecord>())
                .Select(b => new MUD.Core.Fighting.WoundBand { Part = (b.BodyPart ?? string.Empty).Trim(), From = b.FirstRoll, To = b.LastRoll, Wound = (b.WoundType ?? string.Empty).Trim() }).ToList();
            Add(errors, "Armor", ItemTemplateRules.CheckProperties(new ItemProperties { Armor = record.Armor }));
            Add(errors, "Covers", ItemTemplateRules.CheckProperties(new ItemProperties { Covers = covers }));
            Add(errors, "WoundBands", ItemTemplateRules.CheckProperties(new ItemProperties { WoundBands = bands }));
            if (errors.All(e => e.Field != "Weight" && e.Field != "Value" && e.Field != "Hands" && e.Field != "Armor" && e.Field != "Covers" && e.Field != "WoundBands"))
            {
                entry.Properties = new ItemProperties
                {
                    Weight = record.Weight, Value = record.Value, Hands = record.Hands, Wearable = record.Wearable, Slots = slots, Armor = record.Armor, Covers = covers, WoundBands = bands,
                };
            }

            // The kind (specs/ITEM_KINDS.md).
            string kind = (record.Kind ?? string.Empty).Trim();
            Add(errors, "Kind", ItemTemplateRules.CheckKind(kind));
            if (kind.Length > 0 && errors.All(e => e.Field != "Kind"))
            {
                entry.Kind = kind;

                // A field the kind does not own is not an error and is not stored: the entry's Prototype decides at save time.
                if (entry.Prototype is IUsable)
                {
                    Add(errors, "Uses", ItemTemplateRules.CheckUses(record.Uses, record.MaxUses));
                    entry.Uses = record.Uses;
                    entry.MaxUses = record.MaxUses;
                }
                if (entry.Prototype is IContainer)
                {
                    Add(errors, "Capacity", ItemTemplateRules.CheckCapacity(record.Capacity));
                    if (record.Capacity == 0) { Add(errors, "Capacity", ItemTemplateRules.ContainerNeedsCapacity); }
                    entry.Capacity = record.Capacity;
                }
                if (entry.Prototype is Weapon)
                {
                    string damage = (record.Damage ?? string.Empty).Trim();
                    Add(errors, "Damage", Weapon.Check(1, false, damage));
                    if (errors.All(e => e.Field != "Hands")) { Add(errors, "Hands", Weapon.Check(record.Hands, record.Polearm, null)); }
                    entry.Polearm = record.Polearm;
                    entry.Damage = damage;
                    int missLine = record.HasMissLine ? record.MissLine : ItemProperties.DefaultMissLine;
                    Add(errors, "MissLine", ItemTemplateRules.CheckProperties(new ItemProperties { MissLine = missLine }));
                    Add(errors, "Penetration", ItemTemplateRules.CheckProperties(new ItemProperties { Penetration = record.Penetration }));
                    entry.MissLine = missLine;
                    entry.Penetration = record.Penetration;
                }
                if (entry.Prototype is Coins)
                {
                    Add(errors, "Count", ItemTemplateRules.CheckCount(record.Count));
                    entry.Count = record.Count;
                }
                if (entry.Prototype is Shield)
                {
                    int scaling = record.HasScaling ? record.Scaling : ItemProperties.DefaultScaling;
                    Add(errors, "Scaling", ItemTemplateRules.CheckProperties(new ItemProperties { Scaling = scaling }));
                    entry.Scaling = scaling;
                }
            }

            // What the kind owns is what is stored (specs/ITEM_KINDS.md section 2); a plain template owns everything the old shape had, so it is Normalised only.
            entry.Properties = entry.Prototype.Owned(entry.Properties);

            if (record.Behaviors != null && record.Behaviors.Count > ItemTemplateRules.MaxBehaviors)
            {
                errors.Add(AdminPlayerValidator.Error("Behaviors", "An item template may have at most " + ItemTemplateRules.MaxBehaviors + " behaviors."));
            }
            else
            {
                int number = 0;
                foreach (RoomBehavior b in record.Behaviors ?? new Google.Protobuf.Collections.RepeatedField<RoomBehavior>())
                {
                    number++;
                    string problem = ItemTemplateRules.ParseBehavior(b.Hook, b.Module, b.Type, b.Priority, b.ConfigJson, out MUD.Core.Behaviors.BehaviorRef parsed);
                    if (problem != null) { errors.Add(AdminPlayerValidator.Error("Behaviors", "Behavior " + number + ": " + problem)); }
                    else { entry.Behaviors.Add(parsed); }
                }
            }
            return entry;
        }

        private static void Add(List<FieldError> errors, string field, string problem)
        {
            if (problem != null) { errors.Add(AdminPlayerValidator.Error(field, AdminPlayerValidator.Capitalize(problem))); }
        }

        // Trims entries; a list that breaks a rule adds one error and yields what was sent.
        private static List<string> Words(List<FieldError> errors, string field, IEnumerable<string> sent)
        {
            List<string> words = (sent ?? new string[0]).Select(w => (w ?? string.Empty).Trim()).ToList();
            Add(errors, field, ItemTemplateRules.CheckWords(field.ToLowerInvariant(), words));
            return words;
        }

        private ItemTemplateEditReply RemoveItemTemplate(Actor actor, string rawId)
        {
            if (_itemTemplates == null) { return ItemTemplateReply(AdminResult.Refused, ItemTemplateUnavailableMessage); }
            string id = (rawId ?? string.Empty).Trim();
            ItemTemplate stored;
            try { stored = id.Length == 0 ? null : _itemTemplates.Get(id); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return ItemTemplateFailed("read", ex); }
            if (stored == null) { return ItemTemplateReply(AdminResult.NotFound, ItemTemplateNotFoundMessage); }
            // A template that a stored search reward was copied from is kept: Refused, naming the count (as DeleteArea does for rooms).
            List<ItemTemplateReference> references;
            try { references = ScanItemTemplateReferences(id); }
            catch (AdminCallException) { return ItemTemplateReply(AdminResult.Failed, ItemTemplateWriteFailedMessage); }
            if (references.Count > 0) { return ItemTemplateReply(AdminResult.Refused, ItemTemplateReferencedMessage(references.Count)); }

            List<AuditRecord> entries = BuildEntries(actor, ItemTemplateEntity, id, id, new List<FieldChange> { new FieldChange("*delete*", stored.ToDefinitionDocument(), BsonNull.Value) });
            if (!TryAudit(entries)) { return ItemTemplateReply(AdminResult.AuditFailed, null); }

            bool deleted;
            try { deleted = _itemTemplates.Delete(id); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return ItemTemplateFailed("delete", ex);
            }
            Finish(entries, deleted);
            return deleted ? ItemTemplateReply(AdminResult.Ok, null) : ItemTemplateReply(AdminResult.NotFound, ItemTemplateNotFoundMessage);
        }

        // With no area store (not configured) nothing can be checked, as for rooms.
        private FieldError ItemTemplateMissingAreaError(string area)
        {
            if (_areas == null) { return null; }
            try { if (_areas.Get(area) != null) { return null; } }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw new AdminCallException(AdminFailure.Unavailable, "The areas could not be read."); }
            return AdminPlayerValidator.Error("Area", "There is no area with that prefix. Create the area first.");
        }

        private ItemTemplateEditReply ItemTemplateFailed(string what, Exception ex)
        {
            // Generic result: no exception text, no values.
            _log("Item template " + what + " failed (" + ex.GetType().Name + ").");
            return ItemTemplateReply(AdminResult.Failed, ItemTemplateWriteFailedMessage);
        }

        private static ItemTemplateEditReply ItemTemplateReply(AdminResult result, string message, IEnumerable<FieldError> errors = null, ItemTemplate entry = null)
        {
            var reply = new ItemTemplateEditReply { Result = result, Message = message ?? string.Empty };
            if (errors != null) { reply.Errors.AddRange(errors); }
            if (entry != null) { reply.Template = ToRecord(entry); }
            return reply;
        }

        public static ItemTemplateRecord ToRecord(ItemTemplate e)
        {
            var record = new ItemTemplateRecord
            {
                Id = e.Id ?? string.Empty, Area = e.Area ?? string.Empty, Short = e.Short ?? string.Empty, Long = e.Long ?? string.Empty,
                ComponentsJson = e.Components == null ? string.Empty : CompactJson(e.Components), Version = e.Version,
            };
            record.Weight = e.Weight; record.Value = e.Value; record.Hands = e.Hands; record.Wearable = e.Wearable;
            record.Kind = e.Kind ?? string.Empty; record.Polearm = e.Polearm; record.Damage = e.Damage ?? string.Empty;
            record.Uses = e.Uses; record.MaxUses = e.MaxUses; record.Capacity = e.Capacity;
            record.Count = e.Prototype is Coins ? e.Count : 0;
            record.MissLine = e.MissLine; record.Penetration = e.Penetration; record.Scaling = e.Scaling;
            record.Slots.AddRange(e.Slots ?? new List<string>());
            record.Armor = e.Armor;
            record.Covers.AddRange(e.Covers ?? new List<string>());
            foreach (MUD.Core.Fighting.WoundBand band in e.WoundBands ?? new List<MUD.Core.Fighting.WoundBand>())
            {
                record.WoundBands.Add(new WoundBandRecord { BodyPart = band.Part ?? string.Empty, FirstRoll = band.From, LastRoll = band.To, WoundType = band.Wound ?? string.Empty });
            }
            record.Handles.AddRange(e.Handles ?? new List<string>());
            record.Adjectives.AddRange(e.Adjectives ?? new List<string>());
            record.Plurals.AddRange(e.Plurals ?? new List<string>());
            foreach (MUD.Core.Behaviors.BehaviorRef b in e.Behaviors ?? new List<MUD.Core.Behaviors.BehaviorRef>())
            {
                if (b != null) { record.Behaviors.Add(BehaviorToDetail(b.Hook, b.Module, b.Type, b.Priority, b.Config)); }
            }
            return record;
        }
    }
}
