using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's generated-room calls (regenerate, update).
public class FakeGenerationClient : IGenerationClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public bool RefuseRoomCalls { get; set; }
    public List<string> GenerationTokens { get; } = new();

    private void CheckRoomCall(string token)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        GenerationTokens.Add(token);
        if (RefuseRoomCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
    }

    public List<(string Kind, string Key)> GenerationCalls { get; } = new();
    public GenerationReply GenerationResult { get; set; } = new GenerationReply { Result = AdminResult.Ok, UpdatedCount = 1 };

    public Task<GenerationReply> RegenerateRoomsAsync(string token, string key, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        GenerationCalls.Add(("regen", key));
        return Task.FromResult(GenerationResult);
    }

    public Task<GenerationReply> UpdateRoomsAsync(string token, string key, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        GenerationCalls.Add(("update", key));
        return Task.FromResult(GenerationResult);
    }
}
