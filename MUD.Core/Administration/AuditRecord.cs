using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Serializers;
using MUD.Data;

namespace MUD.Core.Administration
{
    /// <summary>
    /// One row of the per-field audit trail (specs/WEB_EDITING.md section 7, owner decisions D30, D34). One row per changed field.
    /// Stored in the collection "audit" with the field names below (PascalCase, as written since the audit trail began) and an ObjectId _id
    /// (Id holds its hex string). Old and New are any BSON value, so the row has its own serializer (below) rather than a mapped property
    /// per field; the document shape is the stored shape.
    /// </summary>
    [BsonSerializer(typeof(AuditRecordSerializer))]
    public sealed class AuditRecord : Entity
    {
        public DateTime At { get; set; }
        public string ActorId { get; set; }
        public string ActorName { get; set; }
        public string ActorRole { get; set; }
        public string EntityId { get; set; }
        public string EntityName { get; set; }
        public string Field { get; set; }
        public BsonValue Old { get; set; }
        public BsonValue New { get; set; }
        public string Source { get; set; }
        public bool Applied { get; set; }
        public bool Rejected { get; set; }

        // The kind of record that was edited ("room", "player", "area" ...).
        public string Entity { get; set; }
    }

    public sealed class AuditPage
    {
        public IReadOnlyList<AuditRecord> Items { get; set; }
        public int Total { get; set; }
    }

    // The audit row's stored shape. Rows written by the earlier website code also carry RevBefore and RevAfter; they are not read (D30).
    public sealed class AuditRecordSerializer : SerializerBase<AuditRecord>
    {
        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, AuditRecord row)
        {
            var document = new BsonDocument
            {
                { "_id", ObjectId.Parse(row.Id) },
                { "At", row.At },
                { "ActorId", row.ActorId ?? string.Empty },
                { "ActorName", row.ActorName ?? string.Empty },
                { "ActorRole", row.ActorRole ?? string.Empty },
                { "Entity", row.Entity },
                { "EntityId", row.EntityId },
                { "EntityName", row.EntityName ?? string.Empty },
                { "Field", row.Field },
                { "Old", row.Old ?? BsonNull.Value },
                { "New", row.New ?? BsonNull.Value },
                { "Source", row.Source ?? "web" },
                { "Applied", row.Applied },
            };
            // Rejected is only ever written by SetOutcome, never by an insert.
            if (row.Rejected) { document["Rejected"] = true; }
            BsonDocumentSerializer.Instance.Serialize(context, document);
        }

        public override AuditRecord Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            BsonDocument document = BsonDocumentSerializer.Instance.Deserialize(context);
            return new AuditRecord
            {
                Id = document["_id"].ToString(),
                At = document.GetValue("At", BsonNull.Value).IsValidDateTime ? document["At"].ToUniversalTime() : DateTime.MinValue,
                ActorId = Text(document, "ActorId"),
                ActorName = Text(document, "ActorName"),
                ActorRole = Text(document, "ActorRole"),
                Entity = Text(document, "Entity"),
                EntityId = Text(document, "EntityId"),
                EntityName = Text(document, "EntityName"),
                Field = Text(document, "Field"),
                Old = document.GetValue("Old", BsonNull.Value),
                New = document.GetValue("New", BsonNull.Value),
                Source = Text(document, "Source"),
                Applied = Flag(document, "Applied"),
                Rejected = Flag(document, "Rejected"),
            };
        }

        private static string Text(BsonDocument document, string name)
        {
            return document.TryGetValue(name, out BsonValue value) && !value.IsBsonNull ? value.ToString() : string.Empty;
        }

        private static bool Flag(BsonDocument document, string name)
        {
            return document.TryGetValue(name, out BsonValue value) && value.IsBoolean && value.AsBoolean;
        }
    }
}
