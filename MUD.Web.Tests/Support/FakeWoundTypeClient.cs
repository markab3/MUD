using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's wound type calls. Tests seed WoundTypeRecords and set WoundTypeResult (what create/update/delete answer); every call is recorded in WoundTypeCalls.
public class FakeWoundTypeClient : IWoundTypeClient
{
    public bool Unavailable { get; set; }
    public bool RefuseWoundTypeCalls { get; set; }

    public AdminResult WoundTypeResult { get; set; } = AdminResult.Ok;
    public string WoundTypeMessage { get; set; } = string.Empty;
    public List<FieldError> WoundTypeErrors { get; } = new();
    public List<string> WoundTypeTokens { get; } = new();
    public List<string> WoundTypeCalls { get; } = new();
    public List<WoundTypeRecord> WoundTypeSaves { get; } = new();
    public Dictionary<string, WoundTypeRecord> WoundTypes { get; } = new();

    public FakeWoundTypeClient AddWoundType(string id, string name = "", int health = 0, int fatigue = 0, int alacrity = 0, int duration = 10, string perHeartbeat = "", string damageType = "")
    {
        WoundTypes[id] = new WoundTypeRecord { Id = id, Name = string.IsNullOrEmpty(name) ? id : name, Health = health, Fatigue = fatigue, Alacrity = alacrity, Duration = duration, PerHeartbeat = perHeartbeat, DamageType = damageType, Version = 1 };
        return this;
    }

    private void CheckWoundTypeCall(string token, string call)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        WoundTypeTokens.Add(token);
        WoundTypeCalls.Add(call);
        if (RefuseWoundTypeCalls) { throw new CoreRefusedException(false); }
    }

    private WoundTypeEditReply WoundTypeReply()
    {
        var reply = new WoundTypeEditReply { Result = WoundTypeResult, Message = WoundTypeMessage };
        reply.Errors.AddRange(WoundTypeErrors);
        return reply;
    }

    public Task<IReadOnlyList<WoundTypeRecord>> ListWoundTypesAsync(string token, CancellationToken cancellation = default)
    {
        CheckWoundTypeCall(token, "ListWoundTypes");
        return Task.FromResult<IReadOnlyList<WoundTypeRecord>>(WoundTypes.Values.OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
    }

    public Task<WoundTypeRecord?> GetWoundTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckWoundTypeCall(token, "GetWoundType");
        return Task.FromResult(WoundTypes.TryGetValue(id, out var t) ? t : null);
    }

    public Task<WoundTypeEditReply> CreateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default)
    {
        CheckWoundTypeCall(token, "CreateWoundType");
        WoundTypeSaves.Add(woundType);
        var reply = WoundTypeReply();
        if (reply.Result == AdminResult.Ok) { WoundTypes[woundType.Id] = woundType; }
        return Task.FromResult(reply);
    }

    public Task<WoundTypeEditReply> UpdateWoundTypeAsync(string token, WoundTypeRecord woundType, CancellationToken cancellation = default)
    {
        CheckWoundTypeCall(token, "UpdateWoundType");
        WoundTypeSaves.Add(woundType);
        var reply = WoundTypeReply();
        if (reply.Result == AdminResult.Ok) { WoundTypes[woundType.Id] = woundType; }
        return Task.FromResult(reply);
    }

    public Task<WoundTypeEditReply> DeleteWoundTypeAsync(string token, string id, CancellationToken cancellation = default)
    {
        CheckWoundTypeCall(token, "DeleteWoundType:" + id);
        var reply = WoundTypeReply();
        if (reply.Result == AdminResult.Ok) { WoundTypes.Remove(id); }
        return Task.FromResult(reply);
    }
}
