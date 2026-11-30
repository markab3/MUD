using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// What the Log section of one module on the Modules page shows: the lines read from core so far, whether older ones exist, and a notice when core could
// not be asked. It loads nothing until the section is first opened. Core keeps the log in memory only, so it is empty after core restarts (the page says so).
public sealed class ModuleLogView
{
    public const int FirstLines = 200;
    public const int MoreLines = 200;
    public const int KeptLines = 1000;
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    public const string UnavailableText = "The module log could not be read: core is not reachable. It will be tried again.";
    public const string RefusedText = "The module log could not be read: you are not allowed to read it.";
    public const string NotFoundText = "Core knows no module with this name.";
    public const string FailedText = "The module log could not be read. Please try again later.";
    public const string LostOnRestartText = "Core keeps this log in memory only: it starts empty when core restarts.";
    public const string EmptyText = "Nothing has been logged for this module since core started.";

    private static readonly string[] ErrorWords = { "exception", "fail", "refused", "not granted" };

    private readonly IModuleClient _client;
    private readonly string _token;
    private readonly string _module;
    private readonly List<ModuleLogLine> _lines = new();

    public ModuleLogView(IModuleClient client, string token, string module)
    {
        _client = client; _token = token; _module = module;
    }

    public bool Open { get; private set; }
    public bool Loaded { get; private set; }
    public bool HasOlder { get; private set; }
    public string? Notice { get; private set; }
    public IReadOnlyList<ModuleLogLine> Lines => _lines;
    public long LastId => _lines.Count == 0 ? 0 : _lines[^1].Id;

    // Error lines: everything the module wrote to its error output, and any line that names an exception, a failure, a refusal or a missing grant.
    public static bool IsError(ModuleLogLine line) =>
        line.Source == "err" || ErrorWords.Any(w => line.Text.Contains(w, StringComparison.OrdinalIgnoreCase));

    // Opening loads the newest lines the first time and never again by itself (the timer and Refresh do that). While Open is true the page polls.
    public async Task SetOpenAsync(bool open, CancellationToken cancellation = default)
    {
        Open = open;
        if (open && !Loaded) { await ReloadAsync(cancellation); }
    }

    // The newest lines again, from scratch (the Refresh button).
    public Task ReloadAsync(CancellationToken cancellation = default) => ReadAsync(0, FirstLines, replace: true, cancellation);

    // Older lines: asks for more of the newest ones and replaces what is shown.
    public Task MoreAsync(CancellationToken cancellation = default) => ReadAsync(0, Math.Min(KeptLines, _lines.Count + MoreLines), replace: true, cancellation);

    // The timer step: only what came after the last line shown.
    public Task PollAsync(CancellationToken cancellation = default) => Open && Loaded ? ReadAsync(LastId, KeptLines, replace: false, cancellation) : Task.CompletedTask;

    private async Task ReadAsync(long sinceId, int max, bool replace, CancellationToken cancellation)
    {
        ModuleLogReply reply;
        try { reply = await _client.GetModuleLogAsync(_token, _module, sinceId, max, cancellation); }
        catch (CoreUnavailableException) { Notice = UnavailableText; return; }
        catch (CoreRefusedException) { Notice = RefusedText; return; }
        catch (Exception) { Notice = FailedText; return; }

        switch (reply.Result)
        {
            case AdminResult.Ok: break;
            case AdminResult.NotFound: Notice = NotFoundText; return;
            case AdminResult.Refused: Notice = string.IsNullOrWhiteSpace(reply.Message) ? UnavailableText : reply.Message; return;
            default: Notice = FailedText; return;
        }
        Notice = null;
        Loaded = true;
        if (replace) { _lines.Clear(); HasOlder = reply.HasOlder; }
        // A poll answers lines newer than the last shown; if core restarted its ids start again, so a first id not above the last one means a new log.
        else if (reply.Lines.Count > 0 && reply.Lines[0].Id <= LastId) { _lines.Clear(); HasOlder = reply.HasOlder; }
        _lines.AddRange(reply.Lines);
        if (_lines.Count > KeptLines)
        {
            _lines.RemoveRange(0, _lines.Count - KeptLines);
            HasOlder = true;
        }
    }
}
