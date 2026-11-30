using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The live filter changed nothing on screen (card behaviorspage2): the settled text was published into the page's own state, but only the filter
// component was re-rendered, never the page that owns the list. These tests drive the REAL LiveFilter component (typing, debounce, publish) inside a
// host that stands for a page, and check that the page's markup follows. They fail without the Applied callback and pass with it.
public class LiveFilterRerenderTests
{
    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    // A page: it shows a list narrowed by Filter, and its LiveFilter publishes the text into the page's state (as every page's Apply callback does).
    private sealed class PageHost : ComponentBase
    {
        public static readonly string[] All = { "alpha", "beta", "gamma" };
        public string Filter = string.Empty;
        [Parameter] public bool BindApplied { get; set; } = true;
        public LiveFilter? Box;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<LiveFilter>(0);
            b.AddAttribute(1, nameof(LiveFilter.Id), "f");
            b.AddAttribute(2, nameof(LiveFilter.Label), "Filter");
            b.AddAttribute(3, nameof(LiveFilter.Value), Filter);
            b.AddAttribute(4, nameof(LiveFilter.Apply), (Func<string, CancellationToken, Task<Action?>>)((text, _) => Task.FromResult<Action?>(() => Filter = text)));
            b.AddAttribute(5, nameof(LiveFilter.Delayer), (LiveFilterRunner.Delayer)((_, _) => Task.CompletedTask));
            if (BindApplied) { b.AddAttribute(6, nameof(LiveFilter.Applied), EventCallback.Factory.Create(this, () => { })); }
            b.AddComponentReferenceCapture(7, o => Box = (LiveFilter)o);
            b.CloseComponent();
            b.OpenElement(8, "ul");
            foreach (var item in All.Where(i => Filter.Length == 0 || i.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
            {
                b.OpenElement(9, "li");
                b.AddContent(10, item);
                b.CloseElement();
            }
            b.CloseElement();
        }
    }

    private static async Task<(string Before, string After)> Type(bool bindApplied, string text)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IJSRuntime>(new NoJs());
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        PageHost? host = null;
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<HostWrapper>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            ["BindApplied"] = bindApplied,
            ["Capture"] = (Action<PageHost>)(h => host = h),
        })));
        var before = await renderer.Dispatcher.InvokeAsync(() => root.ToHtmlString());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var onInput = typeof(LiveFilter).GetMethod("OnInput", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)onInput.Invoke(host!.Box, new object[] { new ChangeEventArgs { Value = text } })!;
        });
        var after = await renderer.Dispatcher.InvokeAsync(() => root.ToHtmlString());
        return (before, after);
    }

    private sealed class HostWrapper : ComponentBase
    {
        [Parameter] public bool BindApplied { get; set; }
        [Parameter] public Action<PageHost>? Capture { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<PageHost>(0);
            b.AddAttribute(1, nameof(PageHost.BindApplied), BindApplied);
            b.AddComponentReferenceCapture(2, o => Capture?.Invoke((PageHost)o));
            b.CloseComponent();
        }
    }

    private static string[] Items(string html) => Regex.Matches(html, "<li>(.*?)</li>").Select(m => m.Groups[1].Value).ToArray();

    [Fact]
    public async Task TypingInTheBox_ChangesTheListOfThePageThatOwnsIt()
    {
        var (before, after) = await Type(bindApplied: true, "ga");
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Items(before));
        Assert.Equal(new[] { "gamma" }, Items(after));
    }

    [Fact]
    public async Task WithoutTheAppliedCallback_ThePageStaysStale_ThisIsTheBugTheCallbackFixes()
    {
        var (_, after) = await Type(bindApplied: false, "ga");
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Items(after));   // the state changed, nothing re-rendered the page
    }

    [Fact]
    public async Task ATextThatMatchesNothing_EmptiesTheList()
    {
        var (_, after) = await Type(bindApplied: true, "zzz");
        Assert.Empty(Items(after));
    }

    // Every page that lists a LiveFilter must bind Applied (the parameter is EditorRequired, but that is only a warning): a page without it is the bug above.
    [Fact]
    public void EveryLiveFilterOnEveryPage_BindsApplied()
    {
        var root = Harness.Root();
        var files = Directory.GetFiles(Path.Combine(root, "MUD.Web", "Components"), "*.razor", SearchOption.AllDirectories).Where(f => !f.EndsWith("LiveFilter.razor"));
        var found = 0;
        foreach (var file in files)
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "<LiveFilter\\b[^>]*?/?>", RegexOptions.Singleline))
            {
                found++;
                Assert.True(m.Value.Contains("Applied=\""), Path.GetFileName(file) + " has a LiveFilter without Applied: " + m.Value);
            }
        }
        Assert.True(found >= 5, "expected the behaviors, items, players and terrain filters, found " + found);
    }
}
