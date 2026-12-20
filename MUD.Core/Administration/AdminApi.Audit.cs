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
    // The audit trail: reading it, and the diff and write steps every edit uses (audit first: no row, no change).
    public sealed partial class AdminApi
    {
        public ListAuditReply ListAudit(ListAuditRequest request)
        {
            Authorize(request.Token, AdminRole.Admin);
            int pageSize = request.PageSize <= 0 ? DefaultPageSize : Math.Min(request.PageSize, MaxPageSize);
            int page = Math.Max(1, request.Page);
            AuditPage result = _audit.Query(request.Entity, request.EntityId, page, pageSize);
            var reply = new ListAuditReply { Total = result.Total, Page = page, PageSize = pageSize };
            foreach (AuditRecord row in result.Items)
            {
                reply.Items.Add(new AuditRow
                {
                    Id = row.Id,
                    AtUnixMs = new DateTimeOffset(DateTime.SpecifyKind(row.At, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    ActorId = row.ActorId ?? string.Empty,
                    ActorName = row.ActorName ?? string.Empty,
                    ActorRole = row.ActorRole ?? string.Empty,
                    Entity = row.Entity ?? string.Empty,
                    EntityId = row.EntityId ?? string.Empty,
                    EntityName = row.EntityName ?? string.Empty,
                    Field = row.Field ?? string.Empty,
                    OldValue = Render(row.Old),
                    NewValue = Render(row.New),
                    Source = row.Source ?? string.Empty,
                    Applied = row.Applied,
                    Rejected = row.Rejected
                });
            }
            return reply;
        }

        // One field of one edit: what the audit row says (field, old, new) and what the update stores for it.
        // The stored value is the new value unless the update writes something other than what the row shows.
        private sealed class FieldChange
        {
            public FieldChange(string field, BsonValue oldValue, BsonValue newValue)
                : this(field, oldValue, newValue, newValue)
            {
            }

            public FieldChange(string field, BsonValue oldValue, BsonValue newValue, BsonValue stored)
            {
                Field = field;
                Old = oldValue;
                New = newValue;
                Stored = stored;
            }

            public string Field;
            public BsonValue Old;
            public BsonValue New;
            public BsonValue Stored;

            // Adds the audit row and the $set entry of this change.
            public void Apply(List<FieldChange> rows, BsonDocument set)
            {
                set[Field] = Stored;
                rows.Add(this);
            }

            // The Text, Number and OptionalText changes are null when the value did not change.
            public static FieldChange Text(string field, string oldValue, string newValue)
            {
                if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) { return null; }
                return new FieldChange(field, oldValue ?? string.Empty, newValue);
            }

            // Blank is null (unplaced), never 0.
            public static FieldChange Number(string field, int? oldValue, int? newValue)
            {
                if (oldValue == newValue) { return null; }
                return new FieldChange(field, ToBson(oldValue), ToBson(newValue));
            }

            // null and empty are the same "unset" value.
            public static FieldChange OptionalText(string field, string oldValue, string newValue)
            {
                string before = string.IsNullOrEmpty(oldValue) ? null : oldValue;
                string after = string.IsNullOrEmpty(newValue) ? null : newValue;
                if (string.Equals(before, after, StringComparison.Ordinal)) { return null; }
                BsonValue newBson = after == null ? (BsonValue)BsonNull.Value : after;
                return new FieldChange(field, before == null ? (BsonValue)BsonNull.Value : before, newBson);
            }
        }

        private List<AuditRecord> BuildEntries(Actor actor, string entity, string entityId, string entityName, IEnumerable<FieldChange> rows)
        {
            DateTime now = Now();
            return rows.Select(r => new AuditRecord
            {
                Id = ObjectId.GenerateNewId().ToString(),
                At = now,
                ActorId = actor.Player.Id,
                ActorName = actor.Player.PlayerName,
                ActorRole = actor.Role.ToString(),
                Entity = entity,
                EntityId = entityId,
                EntityName = entityName,
                Field = r.Field,
                Old = r.Old,
                New = r.New,
                Source = "web"
            }).ToList();
        }

        // Audit-first: if the record cannot be written the edit is refused and nothing changes.
        private bool TryAudit(IReadOnlyList<AuditRecord> entries)
        {
            try { _audit.Insert(entries); return true; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Audit write failed (" + ex.GetType().Name + "); the edit was refused.");
                return false;
            }
        }

        private void Finish(IReadOnlyList<AuditRecord> entries, bool applied)
        {
            TrySetOutcome(entries.Select(e => e.Id).ToList(), applied);
        }

        private void TrySetOutcome(IReadOnlyList<string> ids, bool applied)
        {
            if (ids.Count == 0) { return; }
            try { _audit.SetOutcome(ids, applied); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The row stays unapplied, which marks it for review; the edit itself is not undone.
                _log("Could not mark audit rows as " + (applied ? "applied" : "rejected") + " (" + ex.GetType().Name + ").");
            }
        }

        private static string Render(BsonValue value)
        {
            if (value == null || value.IsBsonNull) { return "null"; }
            try { return value.ToJson(); }
            catch (Exception) { return value.ToString(); }
        }
    }
}
