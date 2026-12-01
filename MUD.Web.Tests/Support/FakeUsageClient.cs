using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's Claude usage call. Tests set Reply, or queue replies and failures in Script.
public sealed class FakeUsageClient : IUsageClient
{
    public bool Unavailable { get; set; }
    public bool RefuseCalls { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public ClaudeUsageReply Reply { get; set; } = new ClaudeUsageReply { Result = AdminResult.Ok, Configured = true };
    public Queue<object> Script { get; } = new();   // ClaudeUsageReply, or an Exception to throw (one per call, then the last repeats)
    public List<(string Token, UsageRange Range)> Calls { get; } = new();

    public Task<ClaudeUsageReply> GetClaudeUsageAsync(string token, UsageRange range, CancellationToken cancellation = default)
    {
        Calls.Add((token, range));
        if (Script.Count > 0)
        {
            var next = Script.Count > 1 ? Script.Dequeue() : Script.Peek();
            if (next is Exception ex) { throw ex; }
            return Task.FromResult((ClaudeUsageReply)next);
        }
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(Reply);
    }
}
