using System.Collections.Generic;
using MUD.Core.Administration;

namespace MUD.Core.Repositories.Interfaces
{
    /// <summary>
    /// Where the audit rows live. Core is the only process that writes them (D34: web and creator edits are audited; module changes are not).
    /// Audit-first: rows are inserted with Applied false before the edit, and marked applied or rejected afterwards.
    /// The trail is append-only, so this is deliberately not an IRepository: there is no Update, Delete or Get-then-replace through it.
    /// </summary>
    public interface IAuditRepository
    {
        /// <summary>Appends the rows. Throws when they cannot be written; the edit is then refused.</summary>
        void Insert(IReadOnlyList<AuditRecord> rows);

        /// <summary>Marks rows written by Insert as applied, or as rejected when the edit they announced did not happen.</summary>
        void SetOutcome(IReadOnlyList<string> ids, bool applied);

        /// <summary>Newest first. entity and entityId are optional filters (null or empty matches everything). Page is 1-based.</summary>
        AuditPage Query(string entity, string entityId, int page, int pageSize);
    }
}
