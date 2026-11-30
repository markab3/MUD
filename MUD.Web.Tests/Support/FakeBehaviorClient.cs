using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's behavior catalogue: the reply a test sets.
public class FakeBehaviorClient : IBehaviorClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public bool RefuseModuleCalls { get; set; }

    public ListBehaviorsReply BehaviorsReply { get; set; } = new ListBehaviorsReply();
    public int BehaviorCalls { get; set; }
    public bool BehaviorsFail { get; set; }

    public Task<ListBehaviorsReply> ListBehaviorsAsync(string token, CancellationToken cancellation = default)
    {
        BehaviorCalls++;
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        if (BehaviorsFail) { throw new InvalidOperationException("scripted"); }
        return Task.FromResult(BehaviorsReply);
    }
}
