using MUD.Core.Repositories.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Generation;
using MUD.Core.Generation.Terrains;

namespace MUD.Core.Administration
{
    // Seed map calls of the Admin service (specs/ADMIN_API.md "Seed maps"). A seed map is the generator's ASCII map file stored in MongoDB
    // (collection seed_map, storage seam ISeedMapRepository); its area is the map's generator.prefix. Audit first, writes on the game thread via Mutate.
    public sealed partial class AdminApi
    {
        public const string SeedMapUnavailableMessage = "The seed maps are not available.";
        public const string SeedMapLibraryUnavailableMessage = "The terrain library is not available, so the map cannot be checked. Nothing was changed.";
        public const string SeedMapAlreadyExistsMessage = "A seed map with that name already exists.";
        public const string SeedMapNotFoundMessage = "No seed map with that name exists.";
        public const string SeedMapWriteFailedMessage = "The seed map could not be written. Nothing was changed.";
        public const string SeedMapNothingChangedMessage = "Nothing was changed.";
        public const string SeedMapNoAreaMessage = "There is no area with that prefix. Create the area first.";
        public const string SeedMapAreaChangeMessage = "The generator prefix is the map's area and cannot be changed. Create a new seed map for the other area.";
        public const string SeedMapTooLargeMessage = "The seed map is larger than 200 KB.";
        public const string SeedMapEntity = "seed_map";
        public const int MaxGeneratedKeys = 200;
        // More rooms than this in one area and the per-map generated count is not worked out (-1): it would read every room.
        private const int MaxRoomsToCount = 5000;

        private readonly ISeedMapRepository _seedMaps;

        // The seed_map collection first, the content directory for a map without a record (the same source the commands and regen use).
        private IMapSource MapSource()
        {
            IMapSource files = new FileMapSource(_contentDirectory);
            return _seedMaps == null ? files : new StoreMapSource(_seedMaps, files);
        }

        private static readonly Regex LinePattern = new Regex(@"\bline (\d+)\b", RegexOptions.IgnoreCase);

        private static SeedMapProblem Problem(string message)
        {
            var m = LinePattern.Match(message ?? string.Empty);
            return new SeedMapProblem { Message = message ?? string.Empty, Line = m.Success && int.TryParse(m.Groups[1].Value, out int line) ? line : 0 };
        }

        // ------------------------------------------------------------------ reads (creator or admin)

        public ListSeedMapsReply ListSeedMaps(ListSeedMapsRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            var reply = new ListSeedMapsReply();
            if (_seedMaps == null) { return reply; }
            string area = (request.Area ?? string.Empty).Trim();
            var maps = ReadSeedMaps(() => _seedMaps.List()).Where(m => area.Length == 0 || m.Area == area).ToList();
            var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (var map in maps)
            {
                if (!counts.TryGetValue(map.Area, out var perMap)) { perMap = ReadSeedMaps(() => GeneratedCountsOfArea(map.Area)); counts[map.Area] = perMap; }
                reply.SeedMaps.Add(ToRecord(map, false, perMap == null ? -1 : perMap.TryGetValue(map.Id, out int n) ? n : 0));
            }
            return reply;
        }

        public GetSeedMapReply GetSeedMap(SeedMapNameRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            SeedMap found = _seedMaps == null ? null : ReadSeedMaps(() => _seedMaps.Get((request.Name ?? string.Empty).Trim()));
            if (found == null) { return new GetSeedMapReply { Found = false }; }
            var keys = ReadSeedMaps(() => GeneratedKeysOfMap(found));
            var reply = new GetSeedMapReply { Found = true, SeedMap = ToRecord(found, true, keys == null ? -1 : keys.Count) };
            if (keys != null) { reply.GeneratedKeys.AddRange(keys.Take(MaxGeneratedKeys)); }
            return reply;
        }

        // Read-only: the same checks as a save, nothing written and nothing audited. Without the terrain library the text is checked without it.
        public ValidateSeedMapReply ValidateSeedMap(ValidateSeedMapRequest request)
        {
            Authorize(request.Token, AdminRole.Creator);
            string yaml = request.Yaml ?? string.Empty;
            var reply = new ValidateSeedMapReply();
            var problems = new List<SeedMapProblem>();
            string name = (request.Name ?? string.Empty).Trim();
            if (name.Length > 0) { AddIfProblem(problems, SeedMap.CheckName(name)); }
            if (SeedMap.IsTooLarge(yaml)) { problems.Add(new SeedMapProblem { Message = SeedMapTooLargeMessage }); }
            else
            {
                GenerateResult result;
                try { result = RunGenerator(yaml, name.Length == 0 ? "check" : name, out bool withLibrary); if (!withLibrary) { reply.Warnings.Add("The terrain library is not available: the map was checked without it."); } }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log("Seed map check failed (" + ex.GetType().Name + ").");
                    throw new AdminCallException(AdminFailure.Unavailable, "The terrain library could not be read.");
                }
                reply.RoomCount = result.RoomCount;
                reply.Warnings.AddRange(result.Warnings);
                foreach (string error in result.Errors) { problems.Add(Problem(error)); }
                var info = SeedMapInfo.Read(yaml);
                if (info != null)
                {
                    reply.Preview = string.Join("\n", info.Rows);
                    reply.Legend.AddRange(info.Legend.Select(ToLegend));
                }
                string prefix = MapAreaReader.Read(yaml)?.Prefix ?? result.Prefix;
                reply.Prefix = prefix ?? string.Empty;
                string wanted = (request.Area ?? string.Empty).Trim();
                if (prefix != null && wanted.Length > 0 && prefix != wanted) { problems.Add(new SeedMapProblem { Message = PrefixMismatchMessage(prefix, wanted) }); }
                else if (prefix != null && _areas != null)
                {
                    bool exists;
                    try { exists = _areas.Get(prefix) != null; }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { _log("Seed map check could not read the areas (" + ex.GetType().Name + ")."); throw new AdminCallException(AdminFailure.Unavailable, "The areas could not be read."); }
                    if (!exists) { problems.Add(new SeedMapProblem { Message = SeedMapNoAreaMessage }); }
                }
            }
            reply.Problems.AddRange(problems);
            reply.Valid = problems.Count == 0;
            return reply;
        }

        // ------------------------------------------------------------------ writes (creator or admin, audited first)

        public SeedMapEditReply CreateSeedMap(SaveSeedMapRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveSeedMap(actor, request.Name, request.Yaml, create: true));
        }

        public SeedMapEditReply UpdateSeedMap(SaveSeedMapRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => SaveSeedMap(actor, request.Name, request.Yaml, create: false));
        }

        public SeedMapEditReply DeleteSeedMap(SeedMapNameRequest request)
        {
            return Mutate(request.Token, AdminRole.Creator, actor => RemoveSeedMap(actor, request.Name));
        }

        private SeedMapEditReply SaveSeedMap(Actor actor, string rawName, string rawYaml, bool create)
        {
            if (_seedMaps == null || _areas == null) { return SeedMapReply(AdminResult.Refused, SeedMapUnavailableMessage); }
            string name = (rawName ?? string.Empty).Trim();
            string yaml = rawYaml ?? string.Empty;
            var problems = new List<SeedMapProblem>();
            AddIfProblem(problems, SeedMap.CheckName(name));
            if (SeedMap.IsTooLarge(yaml)) { problems.Add(new SeedMapProblem { Message = SeedMapTooLargeMessage }); }
            if (problems.Count > 0) { return SeedMapReply(AdminResult.Invalid, null, problems); }

            SeedMap stored;
            try { stored = _seedMaps.Get(name); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return SeedMapFailed("read", name, ex); }
            if (create && stored != null) { return SeedMapReply(AdminResult.AlreadyExists, SeedMapAlreadyExistsMessage); }
            if (!create && stored == null) { return SeedMapReply(AdminResult.NotFound, SeedMapNotFoundMessage); }
            if (!create && string.Equals(stored.Yaml, yaml, StringComparison.Ordinal)) { return SeedMapReply(AdminResult.NoChange, SeedMapNothingChangedMessage, null, stored); }

            // The same check as ValidateSeedMap, with the terrain library: the generator's messages are returned verbatim.
            if (_libraryCache == null) { return SeedMapReply(AdminResult.Refused, SeedMapLibraryUnavailableMessage); }
            GenerateResult result;
            try { result = RunGenerator(yaml, name, out _); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return SeedMapFailed("check", name, ex); }
            foreach (string error in result.Errors) { problems.Add(Problem(error)); }
            string prefix = MapAreaReader.Read(yaml)?.Prefix ?? result.Prefix;
            if (problems.Count == 0 && prefix == null) { problems.Add(new SeedMapProblem { Message = "generator.prefix is required." }); }
            if (problems.Count > 0) { return SeedMapReply(AdminResult.Invalid, null, problems); }

            if (!create && prefix != stored.Area) { return SeedMapReply(AdminResult.Invalid, SeedMapAreaChangeMessage, new[] { new SeedMapProblem { Message = PrefixMismatchMessage(prefix, stored.Area) } }); }
            try
            {
                // The area must have a record (the website offers only existing areas).
                if (create && _areas.Get(prefix) == null) { return SeedMapReply(AdminResult.Invalid, null, new[] { new SeedMapProblem { Message = SeedMapNoAreaMessage } }); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return SeedMapFailed("read", name, ex); }

            var entry = new SeedMap { Id = name, Area = prefix, Yaml = yaml, Version = create ? 1 : stored.Version + 1, Source = SeedMap.SourceWeb };
            var rows = new List<AuditChange>();
            if (create) { rows.Add(new AuditChange("*create*", BsonNull.Value, entry.ToDefinitionDocument())); }
            else
            {
                // The whole old and new text, so an edit can be undone from the audit trail.
                rows.Add(new AuditChange("yaml", stored.Yaml ?? string.Empty, yaml));
                rows.Add(new AuditChange("version", stored.Version, entry.Version));
            }

            List<AuditRecord> entries = BuildEntries(actor, SeedMapEntity, name, name, rows);
            if (!TryAudit(entries)) { return SeedMapReply(AdminResult.AuditFailed, null); }

            bool written;
            try { written = create ? _seedMaps.Insert(entry, actor.Player.PlayerName) : _seedMaps.Replace(entry, actor.Player.PlayerName); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return SeedMapFailed("write", name, ex);
            }
            Finish(entries, written);
            if (!written) { return create ? SeedMapReply(AdminResult.AlreadyExists, SeedMapAlreadyExistsMessage) : SeedMapReply(AdminResult.NotFound, SeedMapNotFoundMessage); }
            return SeedMapReply(AdminResult.Ok, null, null, entry);
        }

        private SeedMapEditReply RemoveSeedMap(Actor actor, string rawName)
        {
            if (_seedMaps == null) { return SeedMapReply(AdminResult.Refused, SeedMapUnavailableMessage); }
            string name = (rawName ?? string.Empty).Trim();
            SeedMap stored;
            List<string> generated;
            try
            {
                stored = name.Length == 0 ? null : _seedMaps.Get(name);
                generated = stored == null ? null : GeneratedKeysOfMap(stored);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return SeedMapFailed("read", name, ex); }
            if (stored == null) { return SeedMapReply(AdminResult.NotFound, SeedMapNotFoundMessage); }
            if (generated == null) { return SeedMapReply(AdminResult.Refused, "The generated rooms of this seed map could not be counted. Nothing was changed.", null, stored); }
            if (generated.Count > 0) { return SeedMapReply(AdminResult.Refused, SeedMapInUseMessage(generated.Count), null, stored); }

            List<AuditRecord> entries = BuildEntries(actor, SeedMapEntity, name, name, new List<AuditChange> { new AuditChange("*delete*", stored.ToDefinitionDocument(), BsonNull.Value) });
            if (!TryAudit(entries)) { return SeedMapReply(AdminResult.AuditFailed, null); }

            bool deleted;
            try { deleted = _seedMaps.Delete(name); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Finish(entries, false);
                return SeedMapFailed("delete", name, ex);
            }
            Finish(entries, deleted);
            return deleted ? SeedMapReply(AdminResult.Ok, null) : SeedMapReply(AdminResult.NotFound, SeedMapNotFoundMessage);
        }

        public static string SeedMapInUseMessage(int rooms)
        {
            return (rooms == 1 ? "1 generated room still exists" : rooms + " generated rooms still exist") + " from this seed map. Delete those rooms first. Nothing was changed.";
        }

        public static string PrefixMismatchMessage(string prefix, string area)
        {
            return "The generator prefix '" + prefix + "' does not match the area '" + area + "'. A seed map belongs to the area named by its generator prefix.";
        }

        // ------------------------------------------------------------------ helpers

        private static void AddIfProblem(List<SeedMapProblem> problems, string message)
        {
            if (message != null) { problems.Add(new SeedMapProblem { Message = message }); }
        }

        // Runs the generator with the terrain library (refreshed first, so a library edit just made counts); without a library, library-less.
        private GenerateResult RunGenerator(string yaml, string name, out bool withLibrary)
        {
            withLibrary = _libraryCache != null;
            if (_libraryCache == null) { return MapGenerator.Generate(yaml); }
            _libraryCache.Refresh();
            return MapGenerator.Generate(yaml, name, _libraryCache);
        }

        private T ReadSeedMaps<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Seed map read failed (" + ex.GetType().Name + ").");
                throw new AdminCallException(AdminFailure.Unavailable, "The seed maps could not be read.");
            }
        }

        private static string GenMap(BsonDocument doc)
        {
            var gen = doc == null ? null : doc.GetValue("gen", BsonNull.Value) as BsonDocument;
            var map = gen == null ? BsonNull.Value : gen.GetValue("map", BsonNull.Value);
            return map.IsString ? map.AsString : null;
        }

        // Generated rooms of one area by map name, or null when the area holds too many rooms to look at each of them.
        private Dictionary<string, int> GeneratedCountsOfArea(string area)
        {
            var ids = _rooms.GetIdsByField("Area", area);
            if (ids.Count > MaxRoomsToCount) { return null; }
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                string map = GenMap(_rooms.GetRawDocument(id));
                if (map != null) { counts[map] = (counts.TryGetValue(map, out int n) ? n : 0) + 1; }
            }
            return counts;
        }

        // The keys of the rooms generated from this map (sorted), or null when they cannot be listed (too many rooms in the area).
        private List<string> GeneratedKeysOfMap(SeedMap map)
        {
            var ids = _rooms.GetIdsByField("Area", map.Area);
            if (ids.Count > MaxRoomsToCount) { return null; }
            return ids.Where(id => GenMap(_rooms.GetRawDocument(id)) == map.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        private SeedMapEditReply SeedMapFailed(string what, string name, Exception ex)
        {
            // Generic result: no exception text, no values.
            _log("Seed map " + what + " of " + name + " failed (" + ex.GetType().Name + ").");
            return SeedMapReply(AdminResult.Failed, SeedMapWriteFailedMessage);
        }

        private static SeedMapEditReply SeedMapReply(AdminResult result, string message, IEnumerable<SeedMapProblem> problems = null, SeedMap entry = null)
        {
            var reply = new SeedMapEditReply { Result = result, Message = message ?? string.Empty };
            if (problems != null) { reply.Problems.AddRange(problems); }
            if (entry != null) { reply.SeedMap = ToRecord(entry, false, -1); }
            return reply;
        }

        private static SeedMapLegendEntry ToLegend(MUD.Core.Generation.SeedMapLegendInfo e)
        {
            return new SeedMapLegendEntry { Glyph = e.Glyph ?? string.Empty, Terrain = e.Terrain ?? string.Empty, Color = e.Color ?? string.Empty };
        }

        public static SeedMapRecord ToRecord(SeedMap m, bool withYaml, int generatedCount)
        {
            var record = new SeedMapRecord
            {
                Name = m.Id ?? string.Empty, Area = m.Area ?? string.Empty, Yaml = withYaml ? m.Yaml ?? string.Empty : string.Empty, Version = m.Version,
                Source = m.Source ?? string.Empty, GeneratedCount = generatedCount, UpdatedBy = m.UpdatedBy ?? string.Empty,
                UpdatedAtUnix = m.UpdatedAt == default(DateTime) ? 0 : new DateTimeOffset(DateTime.SpecifyKind(m.UpdatedAt, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            };
            var info = SeedMapInfo.Read(m.Yaml);
            if (info != null)
            {
                record.Width = info.Width;
                record.Height = info.Height;
                record.RoomCount = info.RoomCount;
                record.Legend.AddRange(info.Legend.Select(ToLegend));
            }
            return record;
        }
    }
}
