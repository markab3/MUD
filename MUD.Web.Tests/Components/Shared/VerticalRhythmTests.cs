using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// "Website UI guidelines" (specs/WEB_BLAZOR.md): the space between top-level blocks of a page is 20px, the same as between two sections. The measured
// gaps come from the e2e spacing phase (scripts/e2e/driver.mjs); these tests read the markup and the stylesheet, so a page that puts a block button
// (or any block) directly above a section fails here unless the sibling rule that gives it the 20px is in place.
public class VerticalRhythmTests
{
    private static string Css() => File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));

    [Fact]
    public void ASectionHas20pxBelow_AndWhateverPrecedesItGets20pxAbove_ExceptAHeading()
    {
        var css = Css();
        Assert.Contains(".mud-section { margin: 0 0 20px; }", css);
        // The first section of a page (or of a form) touches the block above it unless that block's space is added here; a heading keeps its own margin.
        Assert.Contains(":not(.mud-section):not(h1) + .mud-section, :not(h1) + form > .mud-section:first-child { margin-top: 20px; }", css);
    }

    [Fact]
    public void ABlockButtonOrActionRow_AtTheTopLevel_HasSpaceBelow_ExceptAboveThePinnedBarSpacer()
    {
        var css = Css();
        Assert.Contains(".mud-main > :is(.mud-btn-block, .mud-actions):not(:has(+ .mud-pinbar-space)) { margin-bottom: 20px; }", css);
        Assert.Contains(".mud-main > :is(.mud-scope, .mud-filter) { margin-bottom: 20px; }", css);
    }

    [Fact]
    public void TheGroupsOfOneList_StayCloseTogether_AndTheBlockAfterThemIs20pxAway()
    {
        var css = Css();
        Assert.Contains(".mud-itemgroup { margin-bottom: 20px; }", css);
        Assert.Contains(".mud-itemgroup + :not(.mud-itemgroup) { margin-top: 20px; }", css);
    }

    [Fact]
    public void ThePageContainerAndTheForms_AreBlockContainers_SoSiblingMarginsCollapseInsteadOfAdding()
    {
        // Margins collapse between block siblings only: a flex or grid .mud-main or form would make section above section 40px.
        foreach (Match m in Regex.Matches(Css(), "(?<sel>[^{}/]+)\\{(?<body>[^}]*)\\}"))
        {
            var sel = m.Groups["sel"].Value;
            if (Regex.IsMatch(sel, @"(^|,)\s*(\.mud-main|form)\s*($|,)")) { Assert.DoesNotMatch(@"display:\s*(flex|grid|inline-flex|inline-grid)", m.Groups["body"].Value); }
        }
    }

    [Fact]
    public void ABlockButton_DirectlyAboveASection_IsCoveredByTheSiblingRule()
    {
        // Every page whose markup has a .mud-btn-block (or a bare .mud-actions row) directly followed by a section relies on the rule tested above;
        // if that rule is ever dropped this fails by name, listing the page.
        var css = Css();
        var rule = css.Contains(":not(.mud-section):not(h1) + .mud-section");
        var found = new List<string>();
        var files = Directory.GetFiles(Path.Combine(Harness.Root(), "MUD.Web", "Components"), "*.razor", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var src = File.ReadAllText(file);
            src = src.Substring(0, src.IndexOf("@code", StringComparison.Ordinal) is var i and >= 0 ? i : src.Length);
            // a block button (button or a) closed, then only code lines, braces and one-line paragraphs (the branches of an @if), then the opening of a section
            foreach (Match m in Regex.Matches(src, "<(button|a)\\b[^>]*mud-btn-block[^>]*>[^<]*</\\1>(\\s|@[^\\n]*\\n|\\{|\\}|else[^\\n]*\\n|<p\\b[^>]*>[^<]*</p>)*<(details|section)\\b[^>]*mud-section"))
            {
                found.Add(Path.GetFileName(file));
            }
        }
        Assert.True(found.Count > 0, "the sweep found no block button above a section: the Usage page's Refresh button was expected");
        Assert.True(rule, "a block button sits directly above a section in " + string.Join(", ", found.Distinct()) + " and the sibling rule is missing");
    }
}
