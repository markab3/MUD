using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle series, card 2 (site chrome): the text / background pairs of the carved-stone bar, the pull-out menu and the update strip, read from the
// variables in mobile.css. Text needs 4.5:1, UI components 3:1 (WCAG 2.x AA). The stone carries cracks, so text is also checked on the LIGHTEST pixel
// the stone can have: --mud-stone with the chisel highlight (--mud-crack-light, white at its alpha) on top. (The grain is dark ink: it only darkens.)
public class ChromeContrastTests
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

    private static string LightestStone()
    {
        var alpha = double.Parse(Regex.Match(Var("--mud-crack-light"), @"/\s*([.\d]+)\)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var stone = Var("--mud-stone");
        string Ch(int i) => ((int)Math.Round(Convert.ToInt32(stone.Substring(1 + i * 2, 2), 16) * (1 - alpha) + 255 * alpha)).ToString("X2");
        return "#" + Ch(0) + Ch(1) + Ch(2);
    }

    private static string Resolve(string name) => name == "lightest-stone" ? LightestStone() : Var(name);

    [Theory]
    [InlineData("--mud-on-dark", "lightest-stone")]      // bar: user name, burger glyph; drawer links, area names
    [InlineData("--mud-silver", "lightest-stone")]       // drawer section headings
    [InlineData("--mud-turquoise", "lightest-stone")]    // user name hover, focus ring
    [InlineData("--mud-border-soft", "lightest-stone")]  // area id (dimmer text beside the name)
    [InlineData("--mud-on-dark", "--mud-stone-light")]   // link hover, menu button gradient top
    [InlineData("--mud-border-soft", "--mud-stone-light")] // area id on the hovered row
    [InlineData("--mud-on-dark", "--mud-teal")]          // update strip (light end), menu button hover, plus button (light end)
    [InlineData("--mud-on-dark", "--mud-teal-dark")]     // update strip (dark end), plus button (dark end)
    public void ChromeText_MeetsAA(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Resolve(bg)) >= 4.5, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Resolve(bg)));

    [Theory]
    [InlineData("--mud-silver", "lightest-stone")]       // trim line under the bar, the plus and menu button edges
    [InlineData("--mud-gold-light", "lightest-stone")]   // current-page bar in the drawer
    [InlineData("--mud-gold-light", "--mud-teal-dark")]  // update strip bottom edge
    [InlineData("--mud-silver", "--mud-teal")]           // plus button edge on its gradient
    [InlineData("--mud-turquoise", "--mud-stone-light")] // focus ring on the hovered link and button
    public void ChromeEdges_AndFocusRings_Meet3to1(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Resolve(bg)) >= 3.0, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Resolve(bg)));

    [Fact]
    public void TheStone_IsDefinedOnce_AndTheBarAndDrawerUseIt_WithoutAnyHexColour()
    {
        Assert.Single(Regex.Matches(Css, @"^\.mud-orn-stone \{", RegexOptions.Multiline));
        Assert.Matches(@"@media \(prefers-contrast: more\) \{ \.mud-orn-stone \{ background-image: none; \} \}", Css);
        var nav = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Layout", "NavShell.razor"));
        Assert.Contains("class=\"mud-topbar mud-orn-stone mud-orn-bevel\"", nav);
        Assert.Contains("class=\"mud-drawer mud-orn-stone\"", nav);
    }
}
