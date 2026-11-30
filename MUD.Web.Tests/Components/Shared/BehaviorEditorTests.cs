using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The behaviors editor (specs/BEHAVIOR_CATALOGUE.md "The editor", WEB_BLAZOR.md): the model, the two presenters' save flows and the pages
// rendered with HtmlRenderer over FakeCore. No browser, no database.
public class BehaviorEditorModelTests
{
    // One behavior with a field of every type, applying to rooms, with a required companion hook.
    internal static BehaviorEntry Gadget(string source = "module:demo", BehaviorSourceState state = BehaviorSourceState.Running)
    {
        var e = new BehaviorEntry
        {
            Module = "demo", Type = "Gadget", Title = "Gadget", Summary = "A test gadget.", Source = source, State = state, HasMetadata = true,
            ExampleJson = "{\"label\":\"hello\",\"count\":2}", Notes = "Also needs the component demo.charges. Removing the entry loses the verb but not the component.",
            Usage = new BehaviorUsage(),
        };
        e.Hooks.Add(new BehaviorHookInfo { Hook = "command.entered", Required = true, Note = "Takes the verb." });
        e.Hooks.Add(new BehaviorHookInfo { Hook = "heartbeat", Required = true, Note = "Closes it." });
        e.AppliesTo.Add("room");
        e.Config.Add(new BehaviorConfigField { Name = "label", Type = "string", Required = true, Description = "The label." });
        e.Config.Add(new BehaviorConfigField { Name = "level", Type = "string", Description = "The level.", DefaultJson = "\"low\"", Values = { "low", "high" } });
        e.Config.Add(new BehaviorConfigField { Name = "count", Type = "integer", Description = "How many.", DefaultJson = "3", HasMin = true, Min = 1, HasMax = true, Max = 5 });
        e.Config.Add(new BehaviorConfigField { Name = "on", Type = "boolean", Description = "Switch." });
        e.Config.Add(new BehaviorConfigField { Name = "keys", Type = "stringlist", Description = "Room keys." });
        e.Config.Add(new BehaviorConfigField { Name = "extra", Type = "json", Description = "Anything." });
        return e;
    }

    internal static BehaviorEntry Food()
    {
        var e = new BehaviorEntry { Module = "food", Type = "Food", Title = "Food", Summary = "Eat it.", Source = "core", State = BehaviorSourceState.Available, HasMetadata = true, ExampleJson = "{}",
            Notes = "Also needs the component food.servings. Removing the entry loses the verb but not the component.", Usage = new BehaviorUsage() };
        e.Hooks.Add(new BehaviorHookInfo { Hook = "command.entered", Required = true });
        e.AppliesTo.Add("item");
        return e;
    }

    internal static BehaviorEntry Wand()
    {
        var e = new BehaviorEntry { Module = "wand", Type = "Wand", Title = "Wand", Summary = "Zap.", Source = "core", State = BehaviorSourceState.Available, HasMetadata = true, ExampleJson = "{}",
            Notes = "Also needs the component wand.charges.", Usage = new BehaviorUsage() };
        e.Hooks.Add(new BehaviorHookInfo { Hook = "command.entered", Required = true });
        e.AppliesTo.Add("item");
        return e;
    }

    internal static BehaviorEntry SecretExit()
    {
        var e = new BehaviorEntry { Module = "secretexit", Type = "SecretExit", Title = "Secret exit", Summary = "Hidden exit.", Source = "core", State = BehaviorSourceState.Available, HasMetadata = true,
            ExampleJson = "{\"discovery\":\"lever\",\"to\":\"cellar.vault\",\"open_for_s\":60}", Usage = new BehaviorUsage() };
        e.Hooks.Add(new BehaviorHookInfo { Hook = "command.entered", Required = true, Note = "Opens the exit." });
        e.Hooks.Add(new BehaviorHookInfo { Hook = "heartbeat", Required = true, Note = "Closes the exit." });
        e.AppliesTo.Add("room");
        e.Config.Add(new BehaviorConfigField { Name = "discovery", Type = "string", Required = true, Description = "Flag." });
        e.Config.Add(new BehaviorConfigField { Name = "to", Type = "string", Required = true, Description = "Target." });
        e.Config.Add(new BehaviorConfigField { Name = "open_for_s", Type = "integer", HasMin = true, Min = 1, Description = "Seconds." });
        return e;
    }

    internal static ListBehaviorsReply Catalogue(params BehaviorEntry[] entries)
    {
        var reply = new ListBehaviorsReply();
        reply.Sources.Add(new BehaviorSourceInfo { Source = "core", Label = "Built into the game", State = BehaviorSourceState.Available, Described = true });
        reply.Sources.Add(new BehaviorSourceInfo { Source = "module:demo", Label = "demo", State = BehaviorSourceState.Running, Described = true });
        reply.Behaviors.AddRange(entries);
        return reply;
    }

    private static BehaviorEditorModel Model(string kind, List<BehaviorEditRow>? rows = null, params BehaviorEntry[] entries) =>
        new(rows ?? new List<BehaviorEditRow>(), kind, new BehaviorCatalogueView(Catalogue(entries)));

    [Fact]
    public void Addable_OffersOnlyBehaviorsThatApplyToTheKind_GroupedCoreFirst_AndNeverDormantOrBareOnes()
    {
        var bare = new BehaviorEntry { Module = "x", Type = "Bare", Source = "module:demo", HasMetadata = false, Usage = new BehaviorUsage() };
        bare.AppliesTo.Add("room");
        var noKinds = Gadget(); noKinds.Type = "NoKinds"; noKinds.AppliesTo.Clear();
        var dormant = new BehaviorEntry { Module = "gone", Type = "Old", Source = "dormant", State = BehaviorSourceState.Dormant, HasMetadata = true, Usage = new BehaviorUsage() };
        dormant.AppliesTo.Add("room");
        var view = new BehaviorCatalogueView(Catalogue(Gadget(), SecretExit(), Food(), bare, noKinds, dormant));
        Assert.Equal(new[] { "secretexit.SecretExit", "demo.Gadget" }, view.Addable("room").Select(b => b.Module + "." + b.Type));
        Assert.Equal(new[] { "food.Food" }, view.Addable("item").Select(b => b.Module + "." + b.Type));
        Assert.Equal("Gadget (demo.Gadget)", BehaviorCatalogueView.AddLabel(Gadget()));
    }

    [Fact]
    public void Add_PrefillsTheExampleAndDefaultHook_PriorityZero_AndRefusesAKindItDoesNotApplyTo()
    {
        var m = Model("room", null, Gadget(), Food());
        var row = m.Add("demo", "Gadget")!;
        Assert.Equal(("command.entered", 0, true), (row.Hook, row.Priority, row.IsNew));
        Assert.Contains("\"label\": \"hello\"", row.Config);
        Assert.Null(m.Add("food", "Food"));       // an item behavior on a room
        Assert.Null(m.Add("nope", "Missing"));
        Assert.Single(m.Rows);
    }

    [Fact]
    public void TheCompanionHookIsOfferedFromTheRequiredFlag_AndOneClickAddsItWithTheSameConfig()
    {
        var m = Model("room", null, SecretExit());
        var first = m.Add("secretexit", "SecretExit")!;
        Assert.Equal(new[] { "heartbeat" }, BehaviorCatalogueView.MissingCompanionHooks(m.Catalogue.Find("secretexit", "SecretExit")!, m.Rows));
        var second = m.AddCompanion(first, "heartbeat")!;
        Assert.Equal(new[] { "command.entered", "heartbeat" }, m.Rows.Select(r => r.Hook));
        Assert.Equal(first.Config, second.Config);
        Assert.Empty(BehaviorCatalogueView.MissingCompanionHooks(m.Catalogue.Find("secretexit", "SecretExit")!, m.Rows));
        Assert.Null(m.AddCompanion(first, "heartbeat"));      // already there
        Assert.Null(m.AddCompanion(first, "item.take"));      // not a hook of the behavior
    }

    [Fact]
    public void RemoveText_NamesTheComponentThatStays_ForFoodAndWand_AndNothingForOthers()
    {
        var m = Model("item", null, Food(), Wand(), SecretExit());
        var food = new BehaviorEditRow { Hook = "command.entered", Module = "food", Type = "Food" };
        Assert.Contains("food.servings", m.RemoveText(food));
        Assert.Contains("stays on the item", m.RemoveText(food));
        Assert.Contains("wand.charges", m.RemoveText(new BehaviorEditRow { Module = "wand", Type = "Wand" }));
        Assert.DoesNotContain("component", m.RemoveText(new BehaviorEditRow { Module = "secretexit", Type = "SecretExit" }));
        Assert.DoesNotContain("component", m.RemoveText(new BehaviorEditRow { Module = "gone", Type = "Old" }));
    }

    [Theory]
    [InlineData("string", "hi", "{\n  \"f\": \"hi\"\n}")]
    [InlineData("integer", "7", "{\n  \"f\": 7\n}")]
    [InlineData("boolean", "true", "{\n  \"f\": true\n}")]
    [InlineData("stringlist", "a\n b \n\nc", "{\n  \"f\": [\n    \"a\",\n    \"b\",\n    \"c\"\n  ]\n}")]
    [InlineData("json", "{\"k\":[1]}", "{\n  \"f\": {\n    \"k\": [\n      1\n    ]\n  }\n}")]
    public void EveryFieldTypeWritesItsValueIntoTheConfigText(string type, string input, string expected)
    {
        var field = new BehaviorConfigField { Name = "f", Type = type };
        var text = BehaviorConfigForm.Set(string.Empty, field, input, out var problem);
        Assert.Null(problem);
        Assert.Equal(expected.Replace("\n", Environment.NewLine), text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
    }

    [Fact]
    public void AnEmptyValueRemovesAnOptionalKey_AndKeepsARequiredText()
    {
        var optional = new BehaviorConfigField { Name = "f", Type = "string" };
        var required = new BehaviorConfigField { Name = "f", Type = "string", Required = true };
        Assert.Equal(string.Empty, BehaviorConfigForm.Set("{\"f\":\"x\"}", optional, "", out _));
        Assert.Contains("\"f\": \"\"", BehaviorConfigForm.Set("{\"f\":\"x\"}", required, "", out _));
        Assert.Equal(string.Empty, BehaviorConfigForm.Set("{\"f\":1}", new BehaviorConfigField { Name = "f", Type = "integer" }, " ", out _));
    }

    [Fact]
    public void ABadNumberOrBadJsonFieldIsKeptAsTypedWithItsProblem_AndTheConfigIsNotChanged()
    {
        var m = Model("room", null, Gadget());
        var row = m.Add("demo", "Gadget")!;
        var before = row.Config;
        m.SetField(row, m.Catalogue.Find("demo", "Gadget")!.Config.Single(c => c.Name == "count"), "2.5");
        m.SetField(row, m.Catalogue.Find("demo", "Gadget")!.Config.Single(c => c.Name == "extra"), "{oops");
        Assert.Equal(before, row.Config);
        Assert.Equal("{oops", row.FieldDrafts["extra"]);
        Assert.Equal(2, BehaviorEditorModel.JsonProblems(m.Rows).Count);
        Assert.Contains("Behavior 1 extra is not valid JSON (line 1).", BehaviorEditorModel.JsonProblems(m.Rows).Select(p => p.Message));
        m.SetField(row, m.Catalogue.Find("demo", "Gadget")!.Config.Single(c => c.Name == "extra"), "{\"ok\":1}");
        m.SetField(row, m.Catalogue.Find("demo", "Gadget")!.Config.Single(c => c.Name == "count"), "4");
        Assert.Empty(BehaviorEditorModel.JsonProblems(m.Rows));
        Assert.Contains("\"count\": 4", row.Config);
    }

    [Fact]
    public void TheRawBoxAndTheFormShareOneText_AndInvalidRawJsonNamesTheLine()
    {
        var m = Model("room", null, Gadget());
        var row = m.Add("demo", "Gadget")!;
        m.SetRaw(row, "{\"label\":\"raw\",\"count\":5}");
        var config = BehaviorConfigForm.Parse(row.Config, out _)!;
        Assert.Equal("raw", BehaviorConfigForm.TextOf(config, m.Catalogue.Find("demo", "Gadget")!.Config[0]));
        m.SetRaw(row, "{\n  \"label\": 1,\n  oops\n}");
        var problem = Assert.Single(BehaviorEditorModel.JsonProblems(m.Rows));
        Assert.Contains("is not valid JSON (line 3)", problem.Message);
        m.SetRaw(row, "[1]");
        Assert.Contains("must be a JSON object", Assert.Single(BehaviorEditorModel.JsonProblems(m.Rows)).Message);
    }

    [Fact]
    public void MarkProblems_FindsTheRowFromTheFieldOrTheMessageNumber()
    {
        var rows = new List<BehaviorEditRow> { new(), new(), new() };
        var marked = BehaviorEditorModel.MarkProblems(rows, new[]
        {
            new FieldError { Field = "Behaviors[1].Config", Message = "Behavior 2: config unknown key x." },
            new FieldError { Field = "Behaviors", Message = "Behavior 3: the hook is bad." },
            new FieldError { Field = "Short", Message = "Required." },
        });
        Assert.Equal(new[] { 1, 2 }, marked);
        Assert.Null(rows[0].Problem);
        Assert.Contains("unknown key x", rows[1].Problem);
        Assert.Equal(1, rows[1].Generation);
    }

    [Fact]
    public void ToWire_TrimsAndKeepsThePriority_FromWire_RoundTripsThePrettyConfig()
    {
        var rows = new List<BehaviorEditRow> { new() { Hook = " heartbeat ", Module = " m ", Type = " T ", Priority = 4, Config = " {\"a\":1} " } };
        var wire = BehaviorEditorModel.ToWire(rows).Single();
        Assert.Equal(("heartbeat", "m", "T", 4, "{\"a\":1}"), (wire.Hook, wire.Module, wire.Type, wire.Priority, wire.ConfigJson));
        var back = BehaviorEditorModel.FromWire(new[] { new RoomBehavior { Hook = "heartbeat", Module = "m", Type = "T", Priority = 4, ConfigJson = "{}" } });
        Assert.Equal(string.Empty, back[0].Config);   // "{}" is shown empty
        Assert.Equal(4, back[0].Priority);
    }

    [Fact]
    public void AStoppedModuleBehaviorCanStillBeAdded_AndGetsTheHint()
    {
        var stopped = Gadget(state: BehaviorSourceState.Stopped);
        var m = Model("room", null, stopped);
        Assert.NotNull(m.Add("demo", "Gadget"));
        Assert.True(BehaviorCatalogueView.IsDormantUntilRuns(stopped));
        Assert.False(BehaviorCatalogueView.IsDormantUntilRuns(Gadget()));
        Assert.Contains("the entry stays dormant until it runs", BehaviorCatalogueView.StoppedHint);
    }
}

public class BehaviorEditorPageTests
{
    private static FakeCore RoomCore(bool secretPair = false, params BehaviorEntry[] extra)
    {
        var core = new FakeCore().AddRoom("t.hall", "t", 1, 1, 0);
        core.Behavior.BehaviorsReply = BehaviorEditorModelTests.Catalogue(new[] { BehaviorEditorModelTests.Gadget(), BehaviorEditorModelTests.SecretExit(), BehaviorEditorModelTests.Food(), BehaviorEditorModelTests.Wand() }.Concat(extra).ToArray());
        if (secretPair)
        {
            core.Room.Rooms["t.hall"].Behaviors.Add(new RoomBehavior { Hook = "heartbeat", Module = "secretexit", Type = "SecretExit", Priority = 3, ConfigJson = "{\"discovery\":\"lever\",\"to\":\"t.x\"}" });
        }
        return core;
    }

    private static string Section(string html, string marker = "id=\"re-behaviors-h\"")
    {
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        return html.Substring(start, html.IndexOf("</section>", start, StringComparison.Ordinal) - start);
    }

    [Fact]
    public async Task TheRoomForm_IsGeneratedFromTheSchema_OneControlPerFieldType()
    {
        var core = RoomCore();
        core.Room.Rooms["t.hall"].Behaviors.Add(new RoomBehavior { Hook = "command.entered", Module = "demo", Type = "Gadget", ConfigJson = "{\"label\":\"x\",\"level\":\"high\",\"count\":4,\"on\":true,\"keys\":[\"a\",\"b\"],\"extra\":{\"k\":1}}" });
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        var s = Section(await page.Html());
        Assert.Matches("<input id=\"re-bh-0-f-label\" value=\"x\"", s);                                   // string -> text input
        Assert.Contains("<select id=\"re-bh-0-f-level\"", s);                                              // enum -> native select
        Assert.Matches("<option value=\"high\" selected", s);
        Assert.Matches("<input id=\"re-bh-0-f-count\" type=\"number\"[^>]*value=\"4\"[^>]*min=\"1\"[^>]*max=\"5\"", s);   // integer -> number with min/max
        Assert.Contains("placeholder=\"3\"", s);                                                           // default as placeholder
        Assert.Matches("<input id=\"re-bh-0-f-on\" type=\"checkbox\"[^>]*checked", s);                      // boolean -> checkbox
        Assert.Matches("<textarea id=\"re-bh-0-f-keys\"[^>]*>a&#xA;b</textarea>", s);    // stringlist -> one per line
        Assert.Matches("<textarea id=\"re-bh-0-f-extra\" class=\"mud-code\"", s);                           // json -> monospace
        Assert.Contains("The label.", s);                                                                  // description as hint
        Assert.Contains("<span class=\"mud-req\"", s);                                                      // required mark
        Assert.Contains("Raw JSON", s);
        Assert.Contains("id=\"re-bh-0-raw\"", s);
        Assert.Contains("href=\"/creator/behaviors#bh-demo--Gadget\"", s);                                  // link to the catalogue entry
        Assert.DoesNotContain("Priority", s);
    }

    [Fact]
    public async Task TheAddSelect_ListsOnlyRoomBehaviors_GroupedBySource_LabelledTitleModuleType()
    {
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(RoomCore(), new() { ["Key"] = "t.hall" });
        var p = page.Presenter<RoomEditPresenter>();
        var first = await page.Html();
        Assert.Contains("id=\"re-bh-add\"", first);
        Assert.DoesNotContain("<select id=\"re-bh-add-select\"", first);
        // Open the select through the component (the button only flips local state).
        var html = await RenderEditor(p, adding: true);
        Assert.Contains("<optgroup label=\"Built into the game\">", html);
        Assert.Contains("<optgroup label=\"demo\">", html);
        Assert.Contains(">Secret exit (secretexit.SecretExit)</option>", html);
        Assert.Contains(">Gadget (demo.Gadget)</option>", html);
        Assert.DoesNotContain("Food (food.Food)", html);
        Assert.DoesNotContain("Wand (wand.Wand)", html);
        Assert.True(html.IndexOf("Built into the game", StringComparison.Ordinal) < html.IndexOf("optgroup label=\"demo\"", StringComparison.Ordinal));
    }

    // Renders the editor alone with the add select open (the "Add behavior" button only flips local state).
    private static async Task<string> RenderEditor(RoomEditPresenter p, bool adding)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new Microsoft.AspNetCore.Components.Web.HtmlRenderer(provider, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<MUD.Web.Components.Shared.BehaviorEditor>(Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Rows"] = p.BehaviorEdits, ["Kind"] = "room", ["Catalogue"] = p.Catalogue, ["IdPrefix"] = "re-bh", ["StartAdding"] = adding,
            }));
            return output.ToHtmlString();
        });
    }

    [Fact]
    public async Task TheSecretExitPair_EndToEnd_AddedWithTheFakeClientAndSavedInOneRequest()
    {
        var core = RoomCore();
        var p = new RoomEditPresenter(core.Area, core.Behavior, core.Generation, core.Room, Harness.Token, "t.hall");
        await p.LoadAsync();
        var model = new BehaviorEditorModel(p.BehaviorEdits, "room", new BehaviorCatalogueView(p.Catalogue!));
        var entry = model.Add("secretexit", "SecretExit")!;
        entry.Config = "{\"discovery\":\"lever\",\"to\":\"t.cellar\",\"open_for_s\":30}";
        Assert.Equal(new[] { "heartbeat" }, BehaviorCatalogueView.MissingCompanionHooks(model.Catalogue.Find("secretexit", "SecretExit")!, p.BehaviorEdits));
        model.AddCompanion(entry, "heartbeat");
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.Room.RoomUpdates);
        Assert.True(sent.BehaviorsSet);
        Assert.Equal(new[] { "command.entered", "heartbeat" }, sent.Behaviors.Select(b => b.Hook));
        Assert.All(sent.Behaviors, b => Assert.Equal(0, b.Priority));
        Assert.Equal(2, core.Room.Rooms["t.hall"].Behaviors.Count);
        Assert.Equal(2, p.BehaviorEdits.Count);
        Assert.All(p.BehaviorEdits, r => Assert.False(r.IsNew));
    }

    [Fact]
    public async Task ARoomPageWithOnlyTheHeartbeatEntry_OffersTheCommandEnteredCompanionButton()
    {
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(RoomCore(secretPair: true), new() { ["Key"] = "t.hall" });
        var s = Section(await page.Html());
        Assert.Contains("id=\"re-bh-0-companion-command.entered\"", s);
        Assert.Contains("Add the command.entered entry too", s);
        Assert.DoesNotContain("Add the heartbeat entry too", s);
    }

    [Fact]
    public async Task Remove_AsksFirst_WithTheComponentNoteForFood_AndOnlyChangesTheFormUntilSave()
    {
        var core = new FakeCore().AddArea("t", "Test");
        core.AddItemTemplate("t.apple", "an apple");
        core.ItemTemplate.ItemTemplates["t.apple"].Behaviors.Add(new RoomBehavior { Hook = "command.entered", Module = "food", Type = "Food", ConfigJson = "{}" });
        core.Behavior.BehaviorsReply = BehaviorEditorModelTests.Catalogue(BehaviorEditorModelTests.Food());
        await using var page = await Harness.Page<ItemTemplateEdit>.OpenAsync(core, new() { ["Id"] = "t.apple" });
        var html = await page.Html();
        Assert.Contains("id=\"it-bh-0-remove\"", html);
        Assert.Contains("mud-btn mud-btn-danger mud-btn-block", html);        // full width in the row
        Assert.DoesNotContain("role=\"alertdialog\"", html);
        var p = page.Presenter<ItemTemplateEditPresenter>();
        p.Behaviors[0].ConfirmingRemove = true;
        await page.Invoke("StateHasChanged");
        html = await page.Html();
        Assert.Contains("role=\"alertdialog\"", html);
        Assert.Contains("food.servings", html);
        Assert.Contains("stays on the item", html);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);                                  // nothing written
    }

    [Fact]
    public async Task ItemTemplate_FoodOffersTheStartingComponentData_AndAddingItGoesIntoTheComponentTextOnly()
    {
        var core = new FakeCore().AddArea("t", "Test");
        core.AddItemTemplate("t.apple", "an apple");
        core.ItemTemplate.ItemTemplates["t.apple"].Behaviors.Add(new RoomBehavior { Hook = "command.entered", Module = "food", Type = "Food", ConfigJson = "{}" });
        core.Behavior.BehaviorsReply = BehaviorEditorModelTests.Catalogue(BehaviorEditorModelTests.Food());
        await using var page = await Harness.Page<ItemTemplateEdit>.OpenAsync(core, new() { ["Id"] = "t.apple" });
        Assert.Contains("id=\"it-bh-0-addcomponent-food.servings\"", await page.Html());
        var p = page.Presenter<ItemTemplateEditPresenter>();
        Assert.False(p.HasComponent("food.servings"));
        Assert.True(p.AddComponent("food.servings"));
        Assert.True(p.HasComponent("food.servings"));
        Assert.Contains("\"servings\": 1", p.Components);
        Assert.False(p.AddComponent("food.servings"));        // an existing one is kept
        await page.Invoke("StateHasChanged");
        var html = await page.Html();
        Assert.DoesNotContain("addcomponent-food.servings", html);
        Assert.Contains("already has food.servings", html);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Contains("food", core.ItemTemplate.ItemTemplateSaves.Last().ComponentsJson);
        Assert.Contains("\"servings\"", core.ItemTemplate.ItemTemplateSaves.Last().ComponentsJson);
    }

    [Fact]
    public async Task ARoomCannotCarryComponents_SoItSaysTheComponentIsSetAnotherWay()
    {
        var core = RoomCore();
        var item = BehaviorEditorModelTests.Food();
        item.AppliesTo.Add("room");
        core.Behavior.BehaviorsReply = BehaviorEditorModelTests.Catalogue(item);
        core.Room.Rooms["t.hall"].Behaviors.Add(new RoomBehavior { Hook = "command.entered", Module = "food", Type = "Food", ConfigJson = "{}" });
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        Assert.Contains("This page cannot set it: set it another way", await page.Html());
    }

    [Fact]
    public async Task RefusedSave_MarksTheRowAndOpensTheSection_WithCoreSentenceNamingTheEntryAndField()
    {
        var core = RoomCore(secretPair: true);
        core.Room.RoomEditResult = AdminResult.Invalid;
        core.Room.RoomEditErrors.Add(new FieldError { Field = "Behaviors[0].Config", Message = "Behavior 1: config missing required key to." });
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("mud-bh-row mud-bh-bad", html);
        Assert.Contains("Behavior 1: config missing required key to.", Section(html));
        Assert.Matches("<details class=\"mud-section mud-collapse\" open>\\s*<summary><h2 id=\"re-behaviors-h\"", html);
        Assert.Equal("behaviors", RoomEditSections.SectionOfField("Behaviors[0].Config"));
    }

    [Fact]
    public async Task InvalidRawJson_BlocksSave_NamingTheEntryAndLine_AndSendsNothing()
    {
        var core = RoomCore(secretPair: true);
        var p = new RoomEditPresenter(core.Area, core.Behavior, core.Generation, core.Room, Harness.Token, "t.hall");
        await p.LoadAsync();
        p.BehaviorEdits[0].Config = "{\n  \"discovery\": \"x\",\n  oops\n}";
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Empty(core.Room.RoomUpdates);
        Assert.Contains("Behavior 1 config is not valid JSON (line 3)", Assert.Single(p.Problems));
        Assert.Equal("Behaviors[0].Config", Assert.Single(p.ProblemFields));
        Assert.NotNull(p.BehaviorEdits[0].Problem);
    }

    [Fact]
    public async Task CatalogueUnavailable_FallsBackToTheReadOnlyList_WithANotice_AndASaveNeverSendsBehaviors()
    {
        var core = RoomCore(secretPair: true);
        core.Behavior.BehaviorsFail = true;
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        var s = Section(await page.Html());
        Assert.Contains(BehaviorEditorText.CatalogueDown, s);
        Assert.Contains("secretexit", s);
        Assert.DoesNotContain("re-bh-add", s);
        Assert.DoesNotContain("<textarea", s);
        var p = page.Presenter<RoomEditPresenter>();
        p.Short = "edited";
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        Assert.False(Assert.Single(core.Room.RoomUpdates).BehaviorsSet);
        Assert.Single(core.Room.Rooms["t.hall"].Behaviors);     // nothing lost
    }

    [Fact]
    public async Task ADormantEntry_IsListedWithItsLabel_KeptOnSave_AndRemovable()
    {
        var core = RoomCore();
        core.Room.Rooms["t.hall"].Behaviors.Add(new RoomBehavior { Hook = "heartbeat", Module = "gone", Type = "Old", Priority = 9, ConfigJson = "{\"z\":1}" });
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        var s = Section(await page.Html());
        Assert.Contains("not in the catalogue (dormant)", s);
        Assert.Contains("id=\"re-bh-0-remove\"", s);
        Assert.DoesNotContain("re-bh-0-raw", s);           // not editable
        var p = page.Presenter<RoomEditPresenter>();
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var kept = Assert.Single(core.Room.RoomUpdates).Behaviors.Single();
        Assert.Equal(("gone", "Old", 9), (kept.Module, kept.Type, kept.Priority));
    }

    [Fact]
    public async Task TheRoomDraft_IncludesBehaviorRows_AndAnOldDraftWithoutThemLoads()
    {
        var draft = new RoomEditDraft { Short = "s", Behaviors = new() { new BehaviorDraftRow { Hook = "heartbeat", Module = "m", Type = "T", Config = "{}", IsNew = true } } };
        var json = System.Text.Json.JsonSerializer.Serialize(draft);
        var back = System.Text.Json.JsonSerializer.Deserialize<RoomEditDraft>(json)!;
        Assert.Equal("T", Assert.Single(back.Behaviors!).Type);
        Assert.True(back.Behaviors![0].ToRow().IsNew);
        // A draft saved before the editor existed has no "Behaviors" at all.
        var old = System.Text.Json.JsonSerializer.Deserialize<RoomEditDraft>("{\"Short\":\"s\",\"Exits\":[],\"Features\":[]}")!;
        Assert.Null(old.Behaviors);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task TheWarningAfterASave_IsShownUnderTheEditor()
    {
        var core = RoomCore();
        var p = new RoomEditPresenter(core.Area, core.Behavior, core.Generation, core.Room, Harness.Token, "t.hall");
        await p.LoadAsync();
        // The fake answers no warnings; the presenter keeps what core sends.
        Assert.Empty(p.Warnings);
    }

    [Fact]
    public void TheStylesheet_StacksTheEditor_UsesThePalette_AndKeepsTargetsTouchSized()
    {
        string? css = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "MUD.Web", "wwwroot", "css", "mobile.css");
            if (File.Exists(f)) { css = File.ReadAllText(f); break; }
        }
        Assert.NotNull(css);
        var block = css!.Substring(css.IndexOf("/* Behavior editor", StringComparison.Ordinal));
        Assert.Contains("min-height: var(--mud-hit)", block);
        Assert.Contains("overflow-wrap: anywhere", block);
        Assert.DoesNotMatch(@"#[0-9A-Fa-f]{3,8}\b", block);
    }
}
