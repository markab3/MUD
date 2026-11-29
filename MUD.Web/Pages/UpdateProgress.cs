using MUD.Contracts;

namespace MUD.Web.Pages;

// What an update operation looks like to a person: the banner line, the phase list and the names. Pure functions over core's replies and a clock
// (so tests use a fake one). Shared by the Update page and the banner under the top bar.
public enum PhaseMark { Pending, Current, Done, Failed, Skipped }

public sealed record PhaseView(string Name, string Label, PhaseMark Mark);

public static class UpdateProgress
{
    public const string RestartingText = "Restarting... waiting for the game to come back";

    public static readonly string[] CorePhases = { "check", "build", "countdown", "cutover", "health" };
    public static readonly string[] WebPhases = { "check", "build", "cutover", "health" };

    // "core" -> "core", "web" -> "website" (the word used in the banner and the buttons).
    public static string ComponentWord(string? component) => component switch
    {
        "web" => "website",
        "core" => "core",
        _ => "the game",
    };

    public static string PhaseLabel(string phase) => phase switch
    {
        "check" => "Check",
        "build" => "Build",
        "countdown" => "Countdown",
        "cutover" => "Cutover",
        "health" => "Health check",
        _ => phase,
    };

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
            default: return string.IsNullOrEmpty(status.PhaseMessage) ? "working..." : status.PhaseMessage;
        }
    }

    // The banner under the top bar: null when nothing runs. While core is unreachable in the middle of an operation it is the restart, not an error.
    public static string? BannerText(UpdateStatusReply? status, bool restarting, DateTime utcNow)
    {
        if (status == null) { return null; }
        var running = status.Running && status.State == "running";
        if (!running && !restarting) { return null; }
        var word = ComponentWord(status.Component);
        if (restarting) { return "Updating " + word + ": " + RestartingText.ToLowerInvariant(); }
        return "Updating " + word + ": " + PhaseText(status, utcNow);
    }

    // The phases of the last operation with the current one marked. Empty when there is no operation. A finished operation shows how far it got.
    public static IReadOnlyList<PhaseView> Phases(UpdateStatusReply? status)
    {
        if (status == null || string.IsNullOrEmpty(status.Component) || string.IsNullOrEmpty(status.State)) { return Array.Empty<PhaseView>(); }
        var names = status.Component == "web" ? WebPhases : CorePhases;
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
