using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Owner rule (mud-rules.md, WEB_BLAZOR.md): the expand/collapse arrow is ALWAYS at the left, on the same line as the label, left aligned, never
// centred or on its own line. Counts may sit at the right end of the row. These tests read the markup and the stylesheet, so a new <details> or a
// new summary rule that breaks the rule fails here.
public class DisclosureArrowTests
{
    private static string Css() => File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));

    private static IEnumerable<(string File, string Tag)> Details()
    {
        var files = Directory.GetFiles(Path.Combine(Harness.Root(), "MUD.Web", "Components"), "*.razor", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "<details\\b[^>]*>", RegexOptions.Singleline)) { yield return (Path.GetFileName(file), m.Value); }
        }
    }

    // Every rule body of the stylesheet whose selector list mentions "summary".
    private static IEnumerable<(string Selector, string Body)> SummaryRules() =>
        Regex.Matches(Css(), "(?<sel>[^{}/]+)\\{(?<body>[^}]*)\\}").Cast<Match>()
            .Select(m => (Selector: m.Groups["sel"].Value.Trim(), Body: m.Groups["body"].Value))
            .Where(r => r.Selector.Contains("summary") && !r.Selector.Contains("::-webkit-details-marker") && !r.Selector.Contains("::before"));

    [Fact]
    public void EveryDetailsElement_IsAMudCollapseOrAMudConfig_WhichCarryTheLeftArrow()
    {
        var all = Details().ToList();
        Assert.True(all.Count >= 15, "found " + all.Count);
        foreach (var (file, tag) in all)
        {
            Assert.True(Regex.IsMatch(tag, "class=\"[^\"]*\\bmud-(collapse|config)\\b"), file + ": a <details> without the mud-collapse or mud-config class has no left arrow rule: " + tag);
        }
    }

    [Fact]
    public void TheArrowRule_IsABeforePseudoElement_FirstInARow_OnBothClasses()
    {
        var css = Css();
        Assert.Matches("\\.mud-collapse > summary \\{[^}]*display: flex;[^}]*align-items: [^;]+;", css);
        Assert.DoesNotMatch("\\.mud-collapse > summary \\{[^}]*flex-direction: column", css);
        Assert.Matches("\\.mud-collapse > summary::before, \\.mud-config > summary::before \\{ content: \"\";", css);
        Assert.Contains(".mud-collapse[open] > summary::before, .mud-config[open] > summary::before", css);
        Assert.Matches("\\.mud-config summary \\{[^}]*display: flex;[^}]*list-style: none;", css);   // display:flex drops the native marker: the ::before arrow replaces it
        Assert.DoesNotMatch("(?<![-\\w])order:", string.Join("\n", SummaryRules().Select(r => r.Body)));      // nothing moves the arrow behind the label
    }

    [Fact]
    public void NoSummaryRule_StacksTheContentInAColumn_CentresIt_OrPutsTheArrowAfterTheLabel()
    {
        foreach (var (selector, body) in SummaryRules())
        {
            Assert.DoesNotMatch("flex-direction:\\s*column", body);        // an arrow on its own line (the old .mud-bh > summary)
            Assert.DoesNotMatch("justify-content:\\s*center", body);       // a centred arrow
            Assert.DoesNotMatch("text-align:\\s*center", body);
            Assert.DoesNotMatch("flex-direction:\\s*row-reverse", body);   // an arrow at the right
            // space-between is allowed only for the count row (.mud-itemgroup), whose title grows (tested below); it would otherwise push the arrow off the left
            if (!selector.Contains(".mud-itemgroup")) { Assert.DoesNotMatch("justify-content:\\s*space-(between|around|evenly)", body); }
        }
    }

    [Fact]
    public void TheBarCount_IsABoldNumberInTheBarColour_AndTheBarState_IsPlainSmallerText()
    {
        var css = Css();
        Assert.Matches("\\.mud-collapse > summary \\.mud-itemgroup-count \\{[^}]*color: inherit;[^}]*background: none;[^}]*border: 0;[^}]*font-weight: 700;", css);
        Assert.Matches("\\.mud-itemgroup-title > \\.mud-badge, \\.mud-module > summary > \\.mud-badge \\{[^}]*border: 0;[^}]*border-radius: 0;[^}]*background: none;[^}]*color: inherit;[^}]*font-size: 0\\.9rem;", css);
        Assert.DoesNotContain("var(--mud-metal)", css.Substring(css.IndexOf(".mud-collapse > summary .mud-itemgroup-count", StringComparison.Ordinal), 300));
    }

    [Fact]
    public void TheSpaceBetweenSummary_KeepsItsTitleGrowing_SoTheArrowStaysLeftAndTheCountRight()
    {
        var css = Css();
        // arrow, title, count: with space-between the title must take the free room, or the arrow would be in the middle of the row.
        Assert.Contains(".mud-itemgroup > summary { justify-content: space-between; }", css);
        Assert.Matches("\\.mud-itemgroup-title \\{[^}]*flex: 1 1 auto;[^}]*text-align: left;", css);
        Assert.Matches("\\.mud-itemgroup-count \\{[^}]*flex: 0 0 auto;[^}]*text-align: right;", css);
        // and the markup keeps the order: title first, count last
        foreach (var page in new[] { "ItemTemplateList", "NpcTemplateList", "Behaviors" })
        {
            var src = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Pages", page + ".razor"));
            Assert.True(src.IndexOf("mud-itemgroup-title", StringComparison.Ordinal) < src.IndexOf("mud-itemgroup-count", StringComparison.Ordinal), page);
        }
    }

    [Fact]
    public void TheBehaviorSummary_IsARow_ArrowThenOneColumn_NotAColumnWithTheArrowOnItsOwnLine()
    {
        var css = Css();
        Assert.Matches("\\.mud-bh > summary \\{[^}]*align-items: flex-start;", css);
        Assert.DoesNotMatch("\\.mud-bh > summary \\{[^}]*flex-direction", css);
        Assert.Matches("\\.mud-bh-main \\{[^}]*flex-direction: column;[^}]*flex: 1 1 auto;", css);
        var razor = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Pages", "Behaviors.razor"));
        var summary = Regex.Match(razor, "<summary>\\s*@\\*.*?\\*@\\s*<span class=\"mud-bh-main\">", RegexOptions.Singleline);
        Assert.True(summary.Success, "the behavior summary holds one .mud-bh-main column (title line, path, text, chips) right after the arrow");
    }

    [Fact]
    public void TheSideNav_HasNoDisclosureAtAll_EachAreaIsAPlainLink()
    {
        var shell = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Layout", "NavShell.razor"));
        Assert.DoesNotContain("mud-nav-arrow", shell);
        Assert.DoesNotContain("aria-expanded=\"@(open", shell);
        Assert.Contains("class=\"mud-nav-arealink", shell);
        Assert.DoesNotContain("mud-nav-arrow", Css());
    }
}
