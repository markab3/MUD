using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's seed map calls.
public class FakeSeedMapClient : ISeedMapClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public bool RefuseRoomCalls { get; set; }

    // every call is recorded in SeedMapCalls. RegenMapResult is what RegenerateMapAsync answers (dry run or not).
    public AdminResult SeedMapResult { get; set; } = AdminResult.Ok;
    public string SeedMapMessage { get; set; } = string.Empty;
    public List<SeedMapProblem> SeedMapProblems { get; } = new();
    public Dictionary<string, SeedMapRecord> SeedMaps { get; } = new();
    public Dictionary<string, List<string>> SeedMapGenerated { get; } = new();
    public List<string> SeedMapCalls { get; } = new();
    public List<(string Name, string Yaml)> SeedMapSaves { get; } = new();
    public ValidateSeedMapReply ValidateResult { get; set; } = new() { Valid = true, RoomCount = 9, Preview = "###\n#.#\n###", Prefix = "a" };
    public List<(string? Name, string? Area, string Yaml)> ValidateCalls { get; } = new();
    public GenerationReply RegenMapResult { get; set; } = new() { Result = AdminResult.Ok, UpdatedCount = 2, UnchangedCount = 1 };
    public List<(string Map, bool DryRun)> RegenMapCalls { get; } = new();

    public FakeSeedMapClient AddSeedMap(string name, string area, string yaml = "generator:\n  prefix: a\n", int version = 1, string source = "web", int generated = 0)
    {
        var record = new SeedMapRecord { Name = name, Area = area, Yaml = yaml, Version = version, Source = source, Width = 3, Height = 3, RoomCount = 9, GeneratedCount = generated };
        record.Legend.Add(new SeedMapLegendEntry { Glyph = ".", Terrain = "grass", Color = "#228B22" });
        SeedMaps[name] = record;
        return this;
    }

    private void CheckSeedMapCall(string token, string call)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        SeedMapCalls.Add(call);
        if (RefuseRoomCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
    }

    private SeedMapEditReply SeedMapReply()
    {
        var reply = new SeedMapEditReply { Result = SeedMapResult, Message = SeedMapMessage };
        reply.Problems.AddRange(SeedMapProblems);
        return reply;
    }

    public Task<IReadOnlyList<SeedMapRecord>> ListSeedMapsAsync(string token, string? area = null, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "ListSeedMaps");
        return Task.FromResult<IReadOnlyList<SeedMapRecord>>(SeedMaps.Values.Where(m => string.IsNullOrEmpty(area) || m.Area == area).Select(m => { var c = m.Clone(); c.Yaml = string.Empty; return c; }).OrderBy(m => m.Name, StringComparer.Ordinal).ToList());
    }

    public Task<GetSeedMapReply?> GetSeedMapAsync(string token, string name, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "GetSeedMap");
        if (!SeedMaps.TryGetValue(name, out var m)) { return Task.FromResult<GetSeedMapReply?>(null); }
        var reply = new GetSeedMapReply { Found = true, SeedMap = m };
        if (SeedMapGenerated.TryGetValue(name, out var keys)) { reply.GeneratedKeys.AddRange(keys); }
        return Task.FromResult<GetSeedMapReply?>(reply);
    }

    public Task<SeedMapEditReply> CreateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "CreateSeedMap:" + name);
        SeedMapSaves.Add((name, yaml));
        var reply = SeedMapReply();
        if (reply.Result == AdminResult.Ok) { AddSeedMap(name, "a", yaml); }
        return Task.FromResult(reply);
    }

    public Task<SeedMapEditReply> UpdateSeedMapAsync(string token, string name, string yaml, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "UpdateSeedMap:" + name);
        SeedMapSaves.Add((name, yaml));
        var reply = SeedMapReply();
        if (reply.Result == AdminResult.Ok && SeedMaps.TryGetValue(name, out var m)) { m.Yaml = yaml; m.Version++; m.Source = "web"; }
        return Task.FromResult(reply);
    }

    public Task<SeedMapEditReply> DeleteSeedMapAsync(string token, string name, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "DeleteSeedMap:" + name);
        var reply = SeedMapReply();
        if (reply.Result == AdminResult.Ok) { SeedMaps.Remove(name); }
        return Task.FromResult(reply);
    }

    public Task<ValidateSeedMapReply> ValidateSeedMapAsync(string token, string? name, string? area, string yaml, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "ValidateSeedMap");
        ValidateCalls.Add((name, area, yaml));
        return Task.FromResult(ValidateResult);
    }

    public Task<GenerationReply> RegenerateMapAsync(string token, string map, bool dryRun, CancellationToken cancellation = default)
    {
        CheckSeedMapCall(token, "RegenerateMap:" + map);
        RegenMapCalls.Add((map, dryRun));
        var reply = RegenMapResult.Clone();
        reply.DryRun = dryRun;
        return Task.FromResult(reply);
    }
}
