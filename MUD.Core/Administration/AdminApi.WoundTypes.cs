using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Wounds;
using MUD.Data;

namespace MUD.Core.Administration
{
    // Wound type calls of the Admin service (specs/ADMIN_API.md "Wound types", specs/WOUNDS.md 7.1 and 8). A wound type is a record of the wound
    // library (collection wound_type, storage seam IWoundTypeRepository). Audit first, writes on the game thread via Mutate. After a write the
    // game's WoundLibrary snapshot is refreshed, so the edit takes effect without a restart.
    public sealed partial class AdminApi
    {
        public const string WoundTypeUnavailableMessage = "The wound library is not available.";
        public const string WoundTypeAlreadyExistsMessage = "A wound type with that id already exists.";
        public const string WoundTypeNotFoundMessage = "No wound type with that id exists.";
        public const string WoundTypeWriteFailedMessage = "The wound type could not be written. Nothing was changed.";
        public const string WoundTypeNothingChangedMessage = "Nothing was changed.";
        public const string WoundTypeEntity = "wound_type";
        public const int MaxWoundTypeName = 64;
        public const int MaxWoundDamageType = 30;

        private readonly IWoundTypeRepository _woundTypes;
        private readonly WoundLibrary _woundLibrary;

        // ------------------------------------------------------------------ reads (creator or admin)

        public ListWoundTypesReply ListWoundTypes(TokenRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListWoundTypesReply();
            if (_woundTypes == null) { return reply; }
            reply.WoundTypes.AddRange(ReadWoundTypes(() => _woundTypes.List()).Select(ToRecord));
            return reply;
        }

        public GetWoundTypeReply GetWoundType(WoundTypeIdRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            WoundType found = _woundTypes == null ? null : ReadWoundTypes(() => _woundTypes.Get((request.Id ?? string.Empty).Trim()));
            return found == null ? new GetWoundTypeReply { Found = false } : new GetWoundTypeReply { Found = true, WoundType = ToRecord(found) };
        }

        // ------------------------------------------------------------------ writes (creator or admin, audited first)

        public WoundTypeEditReply CreateWoundType(SaveWoundTypeRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveWoundType(actor, request.WoundType, create: true));
        }

        public WoundTypeEditReply UpdateWoundType(SaveWoundTypeRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveWoundType(actor, request.WoundType, create: false));
        }

        public WoundTypeEditReply DeleteWoundType(WoundTypeIdRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => RemoveWoundType(actor, request.Id));
        }

        private WoundTypeEditReply SaveWoundType(Actor actor, WoundTypeRecord record, bool create)
        {
            if (_woundTypes == null) { return WoundTypeReply(AdminResult.Refused, WoundTypeUnavailableMessage); }
            if (record == null) { return WoundTypeReply(AdminResult.Invalid, null, new[] { AdminPlayerValidator.Error("record", "The wound type is missing.") }); }

            var errors = new List<FieldError>();
            WoundType entry = ValidateWoundType(record, errors);
            if (errors.Count > 0) { return WoundTypeReply(AdminResult.Invalid, null, errors); }

            WoundType stored;
            try { stored = _woundTypes.Get(entry.Id); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return WoundTypeFailed("read", ex); }
            if (create && stored != null) { return WoundTypeReply(AdminResult.AlreadyExists, WoundTypeAlreadyExistsMessage); }
            if (!create && stored == null) { return WoundTypeReply(AdminResult.NotFound, WoundTypeNotFoundMessage); }

            // The per-heartbeat wound must be a type of the library, and not the type itself.
            if (entry.PerHeartbeat != null)
            {
                bool exists;
                try { exists = entry.PerHeartbeat != entry.Id && _woundTypes.Get(entry.PerHeartbeat) != null; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return WoundTypeFailed("read", ex); }
                if (!exists) { return WoundTypeReply(AdminResult.Invalid, null, new[] { AdminPlayerValidator.Error("PerHeartbeat", "The wound added each heartbeat must be another wound type of the library.") }); }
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
                foreach (string field in new[] { "name", "damageType", "health", "fatigue", "alacrity", "duration", "perHeartbeat", "messages" })
                {
                    BsonValue old = before.TryGetValue(field, out BsonValue o) ? o : BsonNull.Value;
                    BsonValue now = after.TryGetValue(field, out BsonValue n) ? n : BsonNull.Value;
                    if (!old.Equals(now)) { rows.Add(new FieldChange(field, old, now)); }
                }
                if (rows.Count == 0) { return WoundTypeReply(AdminResult.NoChange, WoundTypeNothingChangedMessage, null, stored); }
                entry.Version = stored.Version + 1;
                rows.Add(new FieldChange("version", stored.Version, entry.Version));
            }

            List<AuditRecord> entries = BuildEntries(actor, WoundTypeEntity, entry.Id, entry.Id, rows);
            if (!TryAudit(entries)) { return WoundTypeReply(AdminResult.AuditFailed, null); }

            bool written;
            try { written = create ? _woundTypes.Insert(entry, actor.Player.PlayerName) : _woundTypes.Replace(entry, actor.Player.PlayerName); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return WoundTypeFailed("write", ex);
            }
            Finish(entries, written);
            if (!written) { return create ? WoundTypeReply(AdminResult.AlreadyExists, WoundTypeAlreadyExistsMessage) : WoundTypeReply(AdminResult.NotFound, WoundTypeNotFoundMessage); }
            if (_woundLibrary != null) { _woundLibrary.Refresh(); }
            return WoundTypeReply(AdminResult.Ok, null, null, entry);
        }

        private WoundTypeEditReply RemoveWoundType(Actor actor, string rawId)
        {
            if (_woundTypes == null) { return WoundTypeReply(AdminResult.Refused, WoundTypeUnavailableMessage); }
            string id = (rawId ?? string.Empty).Trim();
            WoundType stored;
            List<string> users;
            try
            {
                stored = id.Length == 0 ? null : _woundTypes.Get(id);
                users = stored == null ? null : WoundTypeUsers(id);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return WoundTypeFailed("read", ex); }
            if (stored == null) { return WoundTypeReply(AdminResult.NotFound, WoundTypeNotFoundMessage); }
            if (users.Count > 0) { return WoundTypeReply(AdminResult.Refused, WoundTypeInUseMessage(users), null, stored); }

            List<AuditRecord> entries = BuildEntries(actor, WoundTypeEntity, id, id, new List<FieldChange> { new FieldChange("*delete*", stored.ToDefinitionDocument(), BsonNull.Value) });
            if (!TryAudit(entries)) { return WoundTypeReply(AdminResult.AuditFailed, null); }

            bool deleted;
            try { deleted = _woundTypes.Delete(id); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return WoundTypeFailed("delete", ex);
            }
            Finish(entries, deleted);
            if (deleted && _woundLibrary != null) { _woundLibrary.Refresh(); }
            return deleted ? WoundTypeReply(AdminResult.Ok, null) : WoundTypeReply(AdminResult.NotFound, WoundTypeNotFoundMessage);
        }

        // The users of a wound type: the other wound types that add it each heartbeat ("wound type <id>") and the item templates whose wound
        // bands name it ("item template <id>"), sorted. Item templates only: items already stored in rooms or on players are not scanned.
        private List<string> WoundTypeUsers(string id)
        {
            var users = _woundTypes.List().Where(t => t.PerHeartbeat == id && t.Id != id).Select(t => "wound type " + t.Id).ToList();
            if (_itemTemplates != null)
            {
                users.AddRange(_itemTemplates.List(null).Where(t => t.WoundBands.Any(b => b.Wound == id)).Select(t => "item template " + t.Id));
            }
            return users.OrderBy(u => u, StringComparer.Ordinal).ToList();
        }

        public static string WoundTypeInUseMessage(IEnumerable<string> users)
        {
            return "This wound type is still used by: " + string.Join(", ", users) + ". Nothing was changed.";
        }

        // Normalizes the record into an entry and lists every broken rule (fixed sentences, nothing echoed).
        private static WoundType ValidateWoundType(WoundTypeRecord record, List<FieldError> errors)
        {
            string id = (record.Id ?? string.Empty).Trim();
            string name = (record.Name ?? string.Empty).Trim();
            var entry = new WoundType { Id = id, Name = name };

            string idProblem = RoomRules.CheckLocalKey(id);
            if (idProblem != null) { errors.Add(AdminPlayerValidator.Error("Id", AdminPlayerValidator.Capitalize(idProblem.Replace("key", "id")))); }
            if (name.Length == 0) { errors.Add(AdminPlayerValidator.Error("Name", "The name is required.")); }
            else if (name.Length > MaxWoundTypeName) { errors.Add(AdminPlayerValidator.Error("Name", "The name is at most " + MaxWoundTypeName + " characters.")); }

            string damageType = (record.DamageType ?? string.Empty).Trim().ToLowerInvariant();
            if (damageType.Length == 0) { errors.Add(AdminPlayerValidator.Error("DamageType", "The damage type is required.")); }
            else if (damageType.Length > MaxWoundDamageType) { errors.Add(AdminPlayerValidator.Error("DamageType", "The damage type is at most " + MaxWoundDamageType + " characters.")); }
            else if (!damageType.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')) { errors.Add(AdminPlayerValidator.Error("DamageType", "The damage type may only use letters, digits and underscores.")); }
            entry.DamageType = damageType;

            entry.Health = Effect(errors, "Health", record.Health);
            entry.Fatigue = Effect(errors, "Fatigue", record.Fatigue);
            entry.Alacrity = Effect(errors, "Alacrity", record.Alacrity);
            if (record.Duration < 1) { errors.Add(AdminPlayerValidator.Error("Duration", "The duration is at least 1 heartbeat.")); }
            entry.Duration = record.Duration;

            string perHeartbeat = (record.PerHeartbeat ?? string.Empty).Trim();
            entry.PerHeartbeat = perHeartbeat.Length == 0 ? null : perHeartbeat;
            entry.Messages = new WoundMessages
            {
                InflictedActor = (record.InflictedActor ?? string.Empty).Trim(), InflictedTarget = (record.InflictedTarget ?? string.Empty).Trim(),
                InflictedRoom = (record.InflictedRoom ?? string.Empty).Trim(), Healed = (record.Healed ?? string.Empty).Trim(),
            };
            return entry;
        }

        private static short Effect(List<FieldError> errors, string field, int value)
        {
            if (value < short.MinValue || value > short.MaxValue) { errors.Add(AdminPlayerValidator.Error(field, "The " + field.ToLowerInvariant() + " effect must be from " + short.MinValue + " to " + short.MaxValue + ".")); return 0; }
            return (short)value;
        }

        // The store throws when the database cannot be reached; the caller sees "core could not answer" (gRPC Unavailable), not a result code.
        private T ReadWoundTypes<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Wound type read failed (" + ex.GetType().Name + ").");
                throw new AdminCallException(AdminFailure.Unavailable, "The wound types could not be read.");
            }
        }

        private WoundTypeEditReply WoundTypeFailed(string what, Exception ex)
        {
            // Generic result: no exception text, no values.
            _log("Wound type " + what + " failed (" + ex.GetType().Name + ").");
            return WoundTypeReply(AdminResult.Failed, WoundTypeWriteFailedMessage);
        }

        private static WoundTypeEditReply WoundTypeReply(AdminResult result, string message, IEnumerable<FieldError> errors = null, WoundType entry = null)
        {
            var reply = new WoundTypeEditReply { Result = result, Message = message ?? string.Empty };
            if (errors != null) { reply.Errors.AddRange(errors); }
            if (entry != null) { reply.WoundType = ToRecord(entry); }
            return reply;
        }

        public static WoundTypeRecord ToRecord(WoundType t)
        {
            return new WoundTypeRecord
            {
                Id = t.Id ?? string.Empty, Name = t.Name ?? string.Empty, Health = t.Health, Fatigue = t.Fatigue, Alacrity = t.Alacrity, Duration = t.Duration,
                PerHeartbeat = t.PerHeartbeat ?? string.Empty, InflictedActor = t.Messages.InflictedActor, InflictedTarget = t.Messages.InflictedTarget,
                InflictedRoom = t.Messages.InflictedRoom, Healed = t.Messages.Healed, Version = t.Version, DamageType = t.DamageType,
            };
        }
    }
}
