using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MUD.Core.Deployment
{
    /// <summary>
    /// One website-triggered update run as its wrapper (scripts/update-run.sh) recorded it in update-status.json: the single record of the CURRENT or LAST run.
    /// operations.json cannot stand in for it: that is a log of per-phase entries and has no ref, unit, problem list, result message, countdown end or exit code,
    /// which the Update page, the abort and the restart countdown all read. Never trusted: every field is length-capped and cleaned.
    /// </summary>
    public sealed class UpdateRun
    {
        public string State = string.Empty;       // running | ok | failed | up_to_date | cancelled | partial (module updates: some hand-overs failed)
        public string Component = string.Empty;   // core | web | all (the older whole-release wrapper call) | module:<name> | modules:<a>,<b>
        public string Phase = string.Empty;       // check | build | countdown | cutover | health; module updates: check | build | verify | place | handover | health
        public string PhaseMessage = string.Empty;
        public string TargetCommit = string.Empty;
        public string CountdownEndsAt = string.Empty;
        public int CountdownSeconds;
        public string ResultMessage = string.Empty;
        public string Ref = string.Empty;
        public string StartedAt = string.Empty;
        public string FinishedAt = string.Empty;
        public string FromRelease = string.Empty;
        public string ToRelease = string.Empty;
        public int ExitCode = -1;
        public string LogPath = string.Empty;
        public string Unit = string.Empty;
        public List<string> Problems = new List<string>();
    }
}
