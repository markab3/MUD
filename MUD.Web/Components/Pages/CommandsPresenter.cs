using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

// One group of the Commands page: the commands of one source (core or one module).
public sealed record CommandGroup(string Source, string Heading, IReadOnlyList<CommandEntry> Entries, bool IsModule, BehaviorSourceState State);

// The command catalogue page logic (specs/COMMAND_CATALOGUE.md, WEB_BLAZOR.md): groups by source (core first, then one group per module), a live
// text filter over keywords, category and help text, a category choice, and the words the razor page shows. Read-only. Free of the renderer.
public sealed class CommandsPresenter
{
    public const string UnavailableError = Messages.Unavailable;
    public const string ForbiddenError = Messages.ModuleForbidden;
    public const string FailedError = Messages.CommandsFailed;
    public const string CoreHeading = "Built into the game";
    public const string All = "All";
    public const string NoPath = "path not provided";
    public const int MaxFilterLength = 100;

    // The choices of the second row: All, then the categories in the order of ICommand.CommandCategory.
    public static readonly IReadOnlyList<string> Categories = new[] { All, "Default", "Learned", "Creator", "Admin" };

    private readonly ICommandClient _commandClient;
    private readonly string _token;
    private ListCommandsReply _reply = new();

    public CommandsPresenter(ICommandClient commandClient, string token)
    {
        _commandClient = commandClient;
        _token = token;
    }

    public string? Error { get; private set; }
    public bool Loaded { get; private set; }
    public string Filter { get; set; } = string.Empty;
    // One of Categories; All shows every category.
    public string Category { get; set; } = All;
    public int Total => _reply.Sources.Sum(s => s.Commands.Count);

    // True while a text or a category narrows the list: groups with no match are left out, and the entries start open.
    public bool Filtering => Filter.Trim().Length > 0 || Category != All;

    public async Task<bool> LoadAsync(CancellationToken cancellation = default)
    {
        Error = null;
        try
        {
            _reply = await _commandClient.ListCommandsAsync(_token, cancellation);
            Loaded = true;
            return true;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        catch (Exception) { Error = FailedError; }
        _reply = new ListCommandsReply();
        return false;
    }

    // The matches as groups: core first, then the modules by name (the order core sent). Inside a group the commands are by first keyword.
    // A group with no match is left out while filtering; without a filter a module with no commands still shows. Computed on every call, never cached.
    public IReadOnlyList<CommandGroup> Groups
    {
        get
        {
            var groups = new List<CommandGroup>();
            foreach (var source in _reply.Sources)
            {
                var entries = source.Commands.Where(Matches)
                    .OrderBy(c => Title(c), StringComparer.OrdinalIgnoreCase).ThenBy(c => Title(c), StringComparer.Ordinal).ToList();
                if (Filtering && entries.Count == 0) { continue; }
                var isModule = source.Source != "core";
                groups.Add(new CommandGroup(source.Source, isModule ? source.Label : CoreHeading, entries, isModule, source.State));
            }
            return groups;
        }
    }

    public int MatchCount => Groups.Sum(g => g.Entries.Count);

    // The category chosen and, when there is filter text, keyword, category word or help text containing it (case-insensitive).
    public bool Matches(CommandEntry entry)
    {
        if (Category != All && CategoryText(entry.Category) != Category) { return false; }
        var text = (Filter ?? string.Empty).Trim();
        if (text.Length == 0) { return true; }
        bool Has(string? s) => s != null && s.Contains(text, StringComparison.OrdinalIgnoreCase);
        return entry.Keywords.Any(Has) || Has(CategoryText(entry.Category)) || Has(entry.HelpText);
    }

    // All the keywords (the aliases), the way the entry's title shows them.
    public static string Title(CommandEntry entry) => string.Join(", ", entry.Keywords);

    // The first line of the help text that has something on it; empty when there is none.
    public static string Summary(CommandEntry entry) =>
        (entry.HelpText ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;

    public static string CategoryText(CommandCategoryKind category) => category switch
    {
        CommandCategoryKind.Learned => "Learned",
        CommandCategoryKind.Creator => "Creator",
        CommandCategoryKind.Admin => "Admin",
        _ => "Default",
    };

    public static string PathText(CommandEntry entry) => string.IsNullOrEmpty(entry.SourceFile) ? NoPath : entry.SourceFile;

    // The id of a group heading or an entry: letters, digits, '-', '_' and '.' are kept, anything else becomes '_'.
    public static string AnchorId(string kind, string name)
    {
        var chars = (name ?? string.Empty).Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_').ToArray();
        return "cmd-" + kind + "-" + new string(chars);
    }

    public static string StateText(BehaviorSourceState state) => BehaviorsPresenter.StateText(state);

    public static string StateClass(BehaviorSourceState state) => BehaviorsPresenter.StateClass(state);
}
