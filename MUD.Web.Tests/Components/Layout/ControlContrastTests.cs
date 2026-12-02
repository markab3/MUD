using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle series, card 3 (panels and controls): every text / background and UI / background pair the section bars, buttons, fields, tables, notices, badges,
// code boxes, bars and charts introduce. The colours are read from the variables in mobile.css (not copied here). Text needs 4.5:1, UI components 3:1 (WCAG 2.x AA).
// Text on the grain is checked at the worst pixel: the grain only darkens (dark ink at <= 7% alpha), so light text on a dark bar only gains; dark text on parchment
// is covered by ThemeContrastTests.TextOnTheGrain_StillMeetsAA_AtTheWorstPixel and the quiet bar test below.
public class ControlContrastTests
{
    private static readonly string Css = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));

    private static string Var(string name)
    {
        var m = Regex.Match(Css, Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, name + " is not defined");
        var value = m.Groups[1].Value.Trim();
        var alias = Regex.Match(value, @"^var\((--[\w-]+)\)$");
        return alias.Success ? Var(alias.Groups[1].Value) : value;
    }

    private static void AtLeast(double min, string fg, string bg)
    {
        var ratio = Contrast.Ratio(Var(fg), Var(bg));
        Assert.True(ratio >= min, fg + " on " + bg + " = " + ratio.ToString("0.00"));
    }

    [Theory]
    [InlineData("--mud-on-dark", "--mud-teal")]               // section bar and primary button (light end of the gradient), table head
    [InlineData("--mud-on-dark", "--mud-teal-dark")]          // section bar (dark end), pressed primary button
    [InlineData("--mud-on-dark", "--mud-cyan-ink")]           // section bar and primary button on hover (light end)
    [InlineData("--mud-on-dark", "--mud-red")]                // danger button and danger section bar
    [InlineData("--mud-on-dark", "--mud-red-deep")]           // danger on hover / pressed, danger bar (dark end)
    [InlineData("--mud-silver", "--mud-teal-dark")]          // silver trim text on a bar
    [InlineData("--mud-silver", "--mud-stone")]
    [InlineData("--mud-on-dark", "--mud-stone-light")]
    public void LightText_OnTheDarkControls_MeetsAA(string fg, string bg) => AtLeast(4.5, fg, bg);

    [Theory]
    [InlineData("--mud-teal-dark", "--mud-parchment-dark")]   // quiet section bar
    [InlineData("--mud-teal-dark", "--mud-border-soft")]      // quiet section bar on hover
    [InlineData("--mud-text", "--mud-parchment-dark")]        // code and log boxes, chips, table rows
    [InlineData("--mud-text-soft", "--mud-parchment-dark")]   // disabled secondary button and field, hints on the wells, placeholders
    [InlineData("--mud-text", "--mud-border-soft")]
    [InlineData("--mud-ok", "--mud-parchment-light")]         // ok notice and badge
    [InlineData("--mud-red", "--mud-parchment-light")]        // error notice and badge
    [InlineData("--mud-ok", "--mud-parchment-mid")]
    [InlineData("--mud-red", "--mud-parchment-mid")]
    [InlineData("--mud-cyan-ink", "--mud-parchment-light")]   // hook chips
    [InlineData("--mud-text", "--mud-warn-bg")]               // draft, confirm and link warning
    [InlineData("--mud-teal-dark", "--mud-parchment-light")]  // the Save button's text colour where used, labels
    [InlineData("--mud-text", "--mud-parchment-mid")]         // zebra rows of the tables
    public void DarkText_OnTheParchmentControls_MeetsAA(string fg, string bg) => AtLeast(4.5, fg, bg);

    [Theory]
    [InlineData("--mud-text-soft", "--mud-parchment-dark")]   // edge of the code and log boxes
    [InlineData("--mud-border", "--mud-parchment-light")]     // field edges
    [InlineData("--mud-steel", "--mud-parchment-light")]      // panel edge
    [InlineData("--mud-gold", "--mud-parchment-light")]       // gold rule under an open bar, map sheet edge, warning left edge
    [InlineData("--mud-gold", "--mud-parchment-dark")]        // usage warn fill on the track
    [InlineData("--mud-teal", "--mud-parchment-dark")]        // usage fill and chart line on the track / chart
    [InlineData("--mud-teal", "--mud-parchment-light")]
    [InlineData("--mud-red", "--mud-parchment-dark")]         // usage high fill on the track
    [InlineData("--mud-ok", "--mud-parchment-light")]         // ok notice left edge
    [InlineData("--mud-turquoise", "--mud-stone-deep")]       // focus ring on the pinned strip
    [InlineData("--mud-turquoise", "--mud-teal-dark")]        // focus ring on the bars
    [InlineData("--mud-silver", "--mud-stone")]               // pinned strip edge, primary button edge on it
    [InlineData("--mud-cyan-ink", "--mud-parchment-light")]   // checkbox and radio accent
    public void UiComponents_Meet3to1(string fg, string bg) => AtLeast(3.0, fg, bg);

    // The same pairs the grid and the chart use: the grid is decoration (steel hairlines), the line and the dot are data and need 3:1 on the chart's parchment.
    [Fact]
    public void TheChartLineAndDot_Meet3to1_OnTheCardParchment()
    {
        AtLeast(3.0, "--mud-teal", "--mud-parchment-light");
        AtLeast(3.0, "--mud-gold", "--mud-parchment-light");
    }

    [Fact]
    public void TheSectionBar_IsAtLeastTheHitArea_AboutFiftySixPx_AndTheArrowStaysFirst()
    {
        // Correction 2: the bar grows to what the ornament needs (56px) and stays a flex row with the arrow first; the touch target is never below 44px.
        Assert.Contains(".mud-collapse > summary { display: flex; align-items: center; gap: 12px; min-height: var(--mud-bar-min);", Css);
        Assert.Equal("56px", Var("--mud-bar-min"));   // 56px on a phone (the same from 600px: the bar is 44-56px at every width): never below the 44px hit area
        Assert.True(56 >= 44);
        Assert.Matches(@"\.mud-collapse > summary::before, \.mud-config > summary::before \{ content: """"; flex: 0 0 auto;", Css);
    }

    [Fact]
    public void ThePrefersContrastMoreBlock_DropsTheBarsGemsAndGradientToFlatColour()
    {
        // The gems live in the bar edge images now: every edge token is none and the fill is flat teal.
        Assert.Matches(@"@media \(prefers-contrast: more\) \{[^@]*--mud-edge-bar: none;[^@]*--mud-edge-save: none;[^@]*--mud-bar-fill: linear-gradient\(var\(--mud-teal-dark\), var\(--mud-teal-dark\)\);", Css);
    }

    [Fact]
    public void NoNewInlineTexture_WasAdded()
    {
        // One inline texture is left (the grain); the gem moved into img/bar.svg with the rest of the corner ornament (restyle correction 2).
        Assert.Equal(1, Regex.Matches(Css, @"url\(""data:image/svg\+xml,").Count);
        Assert.DoesNotContain("@import", Css);
        Assert.DoesNotContain("@font-face", Css);
    }
}
