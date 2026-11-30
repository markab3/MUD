using System;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Areas
{
    // The area `default` (specs/ROOM_FILES.md "The default area"): created at startup when missing, never overwritten.
    public static class DefaultArea
    {
        // True when the record was created now. A store failure propagates (the caller logs it).
        public static bool Ensure(IAreaRepository areas, Action<string> log = null, string updatedBy = "startup")
        {
            if (areas == null) { return false; }
            bool created = areas.Insert(new Area { Id = AreaRules.DefaultId, Name = AreaRules.DefaultName, Description = AreaRules.DefaultDescription }, updatedBy);
            if (created && log != null) { log("Default area: record '" + AreaRules.DefaultId + "' created."); }
            return created;
        }
    }
}
