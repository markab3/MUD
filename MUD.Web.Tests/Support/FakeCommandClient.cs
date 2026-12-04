using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's command catalogue: the reply a test sets.
public class FakeCommandClient : ICommandClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public bool RefuseModuleCalls { get; set; }
    public bool CommandsFail { get; set; }

    public ListCommandsReply CommandsReply { get; set; } = new ListCommandsReply();
    public int CommandCalls { get; set; }

    public Task<ListCommandsReply> ListCommandsAsync(string token, CancellationToken cancellation = default)
    {
        CommandCalls++;
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseModuleCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        if (CommandsFail) { throw new InvalidOperationException("scripted"); }
        return Task.FromResult(CommandsReply);
    }
}
