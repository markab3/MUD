using MUD.Contracts;

namespace MUD.Web.Components.Shared;

// What an update operation looks like to a person: the banner line, the phase list and the names. Pure functions over core's replies and a clock
// (so tests use a fake one). Shared by the Update page and the banner under the top bar.
public enum PhaseMark { Pending, Current, Done, Failed, Skipped }

public sealed record PhaseView(string Name, string Label, PhaseMark Mark);

public static class UpdateProgress
{
    public const string RestartingText = "Restarting... waiting for the game to come back";

    public static readonly string[] CorePhases = { "check", "build", "countdown", "cutover", "health" };
    public static readonly string[] WebPhases = { "check", "build", "cutover", "health" };

    // Module updates (the Modules page): the operation's own phases, and the phases one module goes through (the hand-over is three steps of core's).
    public static readonly string[] ModuleOperationPhases = { "check", "build", "verify", "place", "handover", "health" };
    public static readonly string[] ModuleEntryPhases = { "check", "build", "verify", "place", "start-new", "switch", "stop-old", "health" };
    private static readonly string[] HandOverSteps = { "start-new", "switch", "stop-old" };

    public static bool IsModuleOperation(string? component) =>
        component != null && (component.StartsWith("module:", StringComparison.Ordinal) || component.StartsWith("modules:", StringComparison.Ordinal));

    // The module names of "module:<name>" or "modules:<a>,<b>"; empty for anything else.
    public static IReadOnlyList<string> ModuleNames(string? component) =>
        IsModuleOperation(component) ? component!.Substring(component.IndexOf(':') + 1).Split(',', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

    // "core" -> "core", "web" -> "website", "module:desert" -> "module desert", "modules:a,b" -> "2 modules" (the word used in the banner and the buttons).
    public static string ComponentWord(string? component)
    {
        if (IsModuleOperation(component))
        {
            var names = ModuleNames(component);
            return names.Count == 1 ? "module " + names[0] : names.Count + " modules";
        }
        return component switch
        {
            "web" => "website",
            "core" => "core",
            _ => "the game",
        };
    }

    public static string PhaseLabel(string phase) => phase switch
    {
        "check" => "Check",
        "build" => "Build",
        "countdown" => "Countdown",
        "cutover" => "Cutover",
        "health" => "Health check",
        "verify" => "Verify",
        "place" => "Place release",
        "handover" => "Hand over",
        "start-new" => "Start new",
        "switch" => "Switch",
        "stop-old" => "Stop old",
        _ => phase,
    };

    // How many modules of the operation are finished (ok, placed, failed or skipped) and how many there are.
    public static (int Done, int Total) ModuleCounts(UpdateStatusReply? status)
    {
        if (status == null) { return (0, 0); }
        var total = status.ModuleResults.Count > 0 ? status.ModuleResults.Count : ModuleNames(status.Component).Count;
        var done = status.ModuleResults.Count(r => r.State is "ok" or "placed" or "failed" or "skipped");
        return (done, total);
    }

    // "1 of 3 modules" for an operation on several modules; empty for one module or no module operation.
    public static string ModuleCountText(UpdateStatusReply? status)
    {
        var (done, total) = ModuleCounts(status);
        return total > 1 ? done + " of " + total + " modules" : string.Empty;
    }

    // "00:42" style elapsed time since the operation started; empty when unknown.
    public static string ElapsedText(string? startedAt, DateTime utcNow)
    {
        if (!DateTime.TryParse(startedAt, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var started)) { return string.Empty; }
        var span = utcNow - started;
        if (span < TimeSpan.Zero) { span = TimeSpan.Zero; }
        return span.TotalHours >= 1 ? ((int)span.TotalHours) + " h " + span.Minutes + " min" : span.Minutes + " min " + span.Seconds.ToString("00") + " s";
    }

    // The phases ONE module is going through in the operation (check, build, verify, place, start new, switch, stop old, health), the current one marked.
    public static IReadOnlyList<PhaseView> ModulePhases(UpdateStatusReply? status, string module)
    {
        if (status == null || !ModuleNames(status.Component).Contains(module) || string.IsNullOrEmpty(status.State)) { return Array.Empty<PhaseView>(); }
        var names = ModuleEntryPhases;
        var result = status.ModuleResults.FirstOrDefault(r => r.Name == module);
        var state = result?.State ?? "pending";
        var running = status.State == "running";
        var index = -1;                                                 // the phase the module is in (running) or stopped at (failed)
        if (running)
        {
            if (status.Phase == "handover")
            {
                index = state switch
                {
                    "running" => Math.Max(4, Array.IndexOf(names, result!.Step)),
                    "ok" or "placed" => 7,                              // waiting for the health check
                    "failed" => -1,
                    _ => 4,                                             // its turn has not come
                };
            }
            else { index = Array.IndexOf(names, status.Phase); }
        }
        var list = new List<PhaseView>();
        for (var i = 0; i < names.Length; i++)
        {
            var handOver = HandOverSteps.Contains(names[i]);
            PhaseMark mark;
            if (state == "failed")
            {
                var stop = Math.Max(0, Array.IndexOf(names, result!.Step));
                mark = i < stop ? PhaseMark.Done : i == stop ? PhaseMark.Failed : PhaseMark.Skipped;
            }
            else if (state == "skipped") { mark = i == 0 && status.Phase != "check" ? PhaseMark.Done : PhaseMark.Skipped; }
            else if (state == "placed" && handOver) { mark = PhaseMark.Skipped; }
            else if (running)
            {
                var pendingTurn = status.Phase == "handover" && state == "pending";
                mark = index < 0 ? PhaseMark.Pending : i < index ? PhaseMark.Done : i == index && !pendingTurn ? PhaseMark.Current : PhaseMark.Pending;
            }
            else { mark = PhaseMark.Done; }                             // ok / partial / up to date: this module got through
            list.Add(new PhaseView(names[i], PhaseLabel(names[i]), mark));
        }
        return list;
    }

    // The module result the operation recorded for a module, or null.
    public static ModuleUpdateResult? ModuleResult(UpdateStatusReply? status, string module) => status?.ModuleResults.FirstOrDefault(r => r.Name == module);

    public static string ShortSha(string? sha) => string.IsNullOrEmpty(sha) ? string.Empty : sha.Length > 10 ? sha.Substring(0, 10) : sha;

    // Seconds left in the countdown (0 when it is over or there is none).
    public static int SecondsLeft(UpdateStatusReply status, DateTime utcNow)
    {
        if (status.Phase != "countdown" || !DateTime.TryParse(status.CountdownEndsAt, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var ends)) { return 0; }
        var left = (ends - utcNow).TotalSeconds;
        return left <= 0 ? 0 : (int)Math.Ceiling(left);
    }

    // One line for the phase an operation is in: "building...", "restart in 17 s", "health check".
    public static string PhaseText(UpdateStatusReply status, DateTime utcNow)
    {
        switch (status.Phase)
        {
            case "check": return "checking the branch...";
            case "build": return "building...";
            case "countdown": return "restart in " + SecondsLeft(status, utcNow) + " s";
            case "cutover": return "restarting...";
            case "health": return "health check";
            case "verify": return "verifying the build...";
            case "place": return "putting the new release in place...";
            case "handover": return HandOverText(status);
            default: return string.IsNullOrEmpty(status.PhaseMessage) ? "working..." : status.PhaseMessage;
        }
    }

    // "handing over desert: start new (1 of 3 modules)" while core hands the running modules over one at a time.
    private static string HandOverText(UpdateStatusReply status)
    {
        var text = "handing the running modules over...";
        if (!string.IsNullOrEmpty(status.CurrentModule))
        {
            text = "handing over " + status.CurrentModule + (string.IsNullOrEmpty(status.CurrentStep) ? string.Empty : ": " + PhaseLabel(status.CurrentStep).ToLowerInvariant());
        }
        var count = ModuleCountText(status);
        return count.Length == 0 ? text : text + " (" + count + ")";
    }

    // The banner under the top bar: null when nothing runs. While core is unreachable in the middle of an operation it is the restart, not an error.
    public static string? BannerText(UpdateStatusReply? status, bool restarting, DateTime utcNow)
    {
        if (status == null) { return null; }
        var running = status.Running && status.State == "running";
        if (!running && !restarting) { return null; }
        var word = ComponentWord(status.Component);
        if (restarting) { return "Updating " + word + ": " + RestartingText.ToLowerInvariant(); }
        var text = "Updating " + word + ": " + PhaseText(status, utcNow);
        // An operation on several modules says where it is: "n of m modules" (the hand-over line already carries it).
        if (IsModuleOperation(status.Component) && status.Phase != "handover")
        {
            var count = ModuleCountText(status);
            if (count.Length > 0) { text += " (" + count + ")"; }
        }
        return text;
    }

    // The phases of the last operation with the current one marked. Empty when there is no operation. A finished operation shows how far it got.
    public static IReadOnlyList<PhaseView> Phases(UpdateStatusReply? status)
    {
        if (status == null || string.IsNullOrEmpty(status.Component) || string.IsNullOrEmpty(status.State)) { return Array.Empty<PhaseView>(); }
        var names = IsModuleOperation(status.Component) ? ModuleOperationPhases : status.Component == "web" ? WebPhases : CorePhases;
        var index = Array.IndexOf(names, status.Phase);
        var list = new List<PhaseView>();
        for (var i = 0; i < names.Length; i++)
        {
            PhaseMark mark;
            switch (status.State)
            {
                case "running":
                    mark = index < 0 ? PhaseMark.Pending : i < index ? PhaseMark.Done : i == index ? PhaseMark.Current : PhaseMark.Pending;
                    break;
                case "ok":
                case "partial":     // a module update that finished with some hand-overs failed: the operation itself got to the end
                    mark = PhaseMark.Done;
                    break;
                case "up_to_date":
                    mark = i == 0 ? PhaseMark.Done : PhaseMark.Skipped;
                    break;
                case "cancelled":
                    mark = index < 0 ? PhaseMark.Pending : i < index ? PhaseMark.Done : i == index ? PhaseMark.Failed : PhaseMark.Skipped;
                    break;
                default: // failed
                    mark = index < 0 ? PhaseMark.Pending : i < index ? PhaseMark.Done : i == index ? PhaseMark.Failed : PhaseMark.Skipped;
                    break;
            }
            list.Add(new PhaseView(names[i], PhaseLabel(names[i]), mark));
        }
        return list;
    }

    public static string MarkText(PhaseMark mark) => mark switch
    {
        PhaseMark.Current => "[>] now",
        PhaseMark.Done => "[+] done",
        PhaseMark.Failed => "[x] stopped here",
        PhaseMark.Skipped => "[-] not run",
        _ => "[ ] waiting",
    };
}
