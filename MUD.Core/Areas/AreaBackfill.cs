using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Areas
{
    // Startup consistency (specs/ADMIN_API.md "Areas"): every distinct Room.Area gets a record when it has none. Idempotent, never overwrites.
    public static class AreaBackfill
    {
        public sealed class Result
        {
            public int Created;
            public int Skipped;     // prefixes that already had a record
            public int Invalid;     // room areas that are not a valid prefix (legacy data); no record is made for them
        }

        public static Result Run(IAreaRepository areas, IEnumerable<string> roomAreas, string updatedBy = "startup")
        {
            var result = new Result();
            foreach (string area in (roomAreas ?? new string[0]).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal))
            {
                if (RoomRules.CheckAreaPrefix(area) != null) { result.Invalid++; continue; }
                if (areas.Insert(new Area { Id = area, Name = AreaRules.ReadableName(area), Description = string.Empty }, updatedBy)) { result.Created++; }
                else { result.Skipped++; }
            }
            return result;
        }
    }
}
