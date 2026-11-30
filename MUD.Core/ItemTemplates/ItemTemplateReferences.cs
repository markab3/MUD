using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;

namespace MUD.Core.ItemTemplates
{
    // A stored search reward that carries a template id (specs/ITEM_TEMPLATES.md "Referenced by").
    public sealed class ItemTemplateReference
    {
        public string RoomKey { get; set; }
        public string EntryId { get; set; }
        public string TemplateId { get; set; }
        public int TemplateVersion { get; set; }
    }

    public static class ItemTemplateReferences
    {
        // Scans stored room documents ("_id", "search.entries[].reward.templateId / templateVersion"). templateId null = every template.
        // Tolerant of missing or wrongly typed fields; a reward without a numeric version counts as version 0 (stale).
        public static List<ItemTemplateReference> Scan(IEnumerable<BsonDocument> rooms, string templateId)
        {
            var found = new List<ItemTemplateReference>();
            foreach (BsonDocument room in rooms ?? new List<BsonDocument>())
            {
                if (room == null || !room.TryGetValue("search", out BsonValue search) || !search.IsBsonDocument) { continue; }
                if (!search.AsBsonDocument.TryGetValue("entries", out BsonValue entries) || !entries.IsBsonArray) { continue; }
                string key = room.TryGetValue("_id", out BsonValue id) ? id.ToString() : string.Empty;
                foreach (BsonValue item in entries.AsBsonArray.Where(e => e.IsBsonDocument))
                {
                    BsonDocument entry = item.AsBsonDocument;
                    if (!entry.TryGetValue("reward", out BsonValue reward) || !reward.IsBsonDocument) { continue; }
                    BsonDocument r = reward.AsBsonDocument;
                    if (!r.TryGetValue("templateId", out BsonValue tid) || !tid.IsString) { continue; }
                    if (templateId != null && tid.AsString != templateId) { continue; }
                    found.Add(new ItemTemplateReference
                    {
                        RoomKey = key,
                        EntryId = entry.TryGetValue("id", out BsonValue eid) && eid.IsString ? eid.AsString : string.Empty,
                        TemplateId = tid.AsString,
                        TemplateVersion = r.TryGetValue("templateVersion", out BsonValue v) && v.IsNumeric ? v.ToInt32() : 0,
                    });
                }
            }
            return found.OrderBy(x => x.RoomKey, StringComparer.Ordinal).ThenBy(x => x.EntryId, StringComparer.Ordinal).ToList();
        }
    }
}
