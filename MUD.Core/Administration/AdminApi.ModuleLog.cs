using System;
using System.Collections.Generic;
using System.Globalization;
using MUD.Contracts;
using MUD.Core.Modules;

namespace MUD.Core.Administration
{
    // The module log (specs/ADMIN_API.md "Module log"). Read-only, no audit, creator or admin (like ListModules). The lines are whatever the module
    // printed and what core said about it; nothing is redacted.
    public sealed partial class AdminApi
    {
        public const int DefaultModuleLogLines = 200;
        public const int MaxModuleLogLines = 1000;

        /// <summary>The most text (characters of the lines) one reply carries; the oldest lines are dropped from a reply that would be larger.</summary>
        public const int MaxModuleLogReplyCharacters = 200 * 1024;

        public ModuleLogReply GetModuleLog(ModuleLogRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ModuleLogReply();
            if (_modules == null || _modules.GetStatuses() == null)
            {
                reply.Result = AdminResult.Refused;
                reply.Message = ModulesUnavailableMessage;
                return reply;
            }
            ModuleLog log = _modules.GetLog(request.Name ?? string.Empty);
            if (log == null)
            {
                reply.Result = AdminResult.NotFound;
                reply.Message = ModuleNotFoundMessage;
                return reply;
            }

            int max = request.MaxLines <= 0 ? DefaultModuleLogLines : Math.Min(request.MaxLines, MaxModuleLogLines);
            IReadOnlyList<ModuleLogEntry> lines = log.Since(Math.Max(0, request.SinceId), max);
            int first = lines.Count;
            int characters = 0;
            while (first > 0 && (characters + lines[first - 1].Text.Length <= MaxModuleLogReplyCharacters || first == lines.Count))
            {
                first--;
                characters += lines[first].Text.Length;
            }
            for (int i = first; i < lines.Count; i++)
            {
                ModuleLogEntry line = lines[i];
                reply.Lines.Add(new MUD.Contracts.ModuleLogLine
                {
                    Id = line.Id,
                    Time = line.TimeUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                    Source = line.Source == ModuleLogSource.Out ? "out" : line.Source == ModuleLogSource.Err ? "err" : "core",
                    Text = line.Text
                });
            }
            // Only a read of the newest lines (no since_id) says whether older ones exist; a reader that sends since_id already has them.
            reply.HasOlder = request.SinceId <= 0 && reply.Lines.Count > 0 && log.FirstId < reply.Lines[0].Id;
            reply.Result = AdminResult.Ok;
            return reply;
        }
    }
}
