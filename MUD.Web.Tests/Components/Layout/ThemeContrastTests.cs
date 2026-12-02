using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle series, card 1 (specs/STYLE_GUIDE.md, WEB_BLAZOR.md 5.5): every text / background pair the theme introduces is read from the variables in
// mobile.css (not copied here), so changing a colour in :root re-runs the check. Text needs 4.5:1, UI components 3:1 (WCAG 2.x AA).
public class ThemeContrastTests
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

    // Surfaces text can sit on, by variable name.
    private static readonly string[] Parchments = { "--mud-parchment-light", "--mud-parchment-mid", "--mud-parchment-dark" };

    public static IEnumerable<object[]> TextOnParchment() =>
        from fg in new[] { "--mud-text", "--mud-text-soft", "--mud-link", "--mud-link-visited", "--mud-link-hover", "--mud-cyan-ink", "--mud-red", "--mud-ok", "--mud-teal-dark" }
        from bg in Parchments
        select new object[] { fg, bg };

    [Theory]
    [MemberData(nameof(TextOnParchment))]
    public void TextAndLinks_MeetAA_OnEveryParchment(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 4.5, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)));

    [Theory]
    [InlineData("--mud-on-dark", "--mud-stone")]            // header and stone surfaces (card 2)
    [InlineData("--mud-on-dark", "--mud-stone-light")]
    [InlineData("--mud-silver", "--mud-stone")]             // silver lettering and trim on stone
    [InlineData("--mud-silver", "--mud-teal-dark")]
    [InlineData("--mud-gold-light", "--mud-stone")]
    [InlineData("--mud-on-dark", "--mud-teal")]             // primary button gradient, light end
    [InlineData("--mud-on-dark", "--mud-teal-dark")]        // primary button gradient, dark end; the bar and drawer
    public void LightText_MeetsAA_OnDarkSurfaces(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 4.5, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)));

    [Theory]
    [InlineData("--mud-gold", "--mud-parchment-light")]     // gold trim is decoration, but it is kept at 3:1 so it reads as an edge
    [InlineData("--mud-gold", "--mud-parchment-mid")]
    [InlineData("--mud-border", "--mud-parchment-mid")]     // control borders
    [InlineData("--mud-border", "--mud-parchment-light")]
    [InlineData("--mud-silver", "--mud-teal-dark")]         // primary button edge
    [InlineData("--mud-teal-dark", "--mud-parchment-light")] // focus ring on a light surface
    [InlineData("--mud-teal-dark", "--mud-parchment-dark")]
    [InlineData("--mud-turquoise", "--mud-teal-dark")]      // focus ring on the bar and drawer
    [InlineData("--mud-turquoise", "--mud-stone")]
    public void UiComponents_Meet3to1(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 3.0, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)));

    // The grain is dark ink at (at most) this alpha over the parchment: the darkest possible pixel must still carry the text.
    [Theory]
    [InlineData("--mud-parchment-mid")]
    [InlineData("--mud-parchment-light")]
    public void TextOnTheGrain_StillMeetsAA_AtTheWorstPixel(string bgVar)
    {
        var alpha = double.Parse(Regex.Match(Css, @"0 0 0 ([.\d]+) 0'").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(alpha <= 0.1, "the grain must stay faint");
        var ink = new[] { 0.16, 0.2, 0.22 }.Select(v => v * 255).ToArray();
        var bg = Var(bgVar);
        string Blend(int i) => ((int)Math.Round(Convert.ToInt32(bg.Substring(1 + i * 2, 2), 16) * (1 - alpha) + ink[i] * alpha)).ToString("X2");
        var worst = "#" + Blend(0) + Blend(1) + Blend(2);
        foreach (var fg in new[] { "--mud-text", "--mud-text-soft", "--mud-link", "--mud-link-visited", "--mud-red" })
        {
            Assert.True(Contrast.Ratio(Var(fg), worst) >= 4.5, fg + " on grain over " + bgVar + " = " + Contrast.Ratio(Var(fg), worst));
        }
    }

    [Fact]
    public void TheParchment_IsCool_NotYellowOrSepia()
    {
        foreach (var name in Parchments)
        {
            var hex = Var(name);
            int R = Convert.ToInt32(hex.Substring(1, 2), 16), G = Convert.ToInt32(hex.Substring(3, 2), 16), B = Convert.ToInt32(hex.Substring(5, 2), 16);
            Assert.True(B >= R && B >= G - 2, name + " " + hex + " has a warm cast");
            Assert.True(Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B)) <= 16, name + " is too saturated for a gray-beige");
        }
    }

    [Fact]
    public void TheOriginalPaletteVariables_AreStillThere_WithTheirValues()
    {
        foreach (var (name, hex) in new[] { ("--mud-red", "#931621"), ("--mud-teal-dark", "#28464B"), ("--mud-teal", "#326771"), ("--mud-cyan", "#2C8C99"), ("--mud-turquoise", "#42D9C8"), ("--mud-cyan-ink", "#216E79"), ("--mud-cyan-deep", "#1B5C66") })
        {
            Assert.Equal(hex, Var(name), ignoreCase: true);
        }
    }

    [Fact]
    public void TheTextures_AreTwoSmallInlineSvgs_AndAreSwitchedOffForPrefersContrastMore()
    {
        var uris = Regex.Matches(Css, @"url\(""data:image/svg\+xml,[^""]+""\)");
        Assert.Single(uris);   // the grain; the gem is part of img/bar.svg since restyle correction 2
        Assert.All(uris.Select(u => u.Length), len => Assert.True(len < 2048));
        Assert.Matches(@"@media \(prefers-contrast: more\) \{[^@]*--mud-grain: none;[^@]*body \{ background-image: none; \}", Css);
        Assert.DoesNotContain("@import", Css);
        Assert.DoesNotContain("http://fonts", Css);
        Assert.DoesNotContain("@font-face", Css);
    }

    [Fact]
    public void TheTypeface_IsASerifStackOfSystemFonts_WithMonospaceKeptForCode()
    {
        Assert.Contains("--mud-serif: Georgia, \"Palatino Linotype\", \"Book Antiqua\", Palatino, \"Times New Roman\", serif;", Css);
        Assert.Contains("font-family: var(--mud-serif)", Css);
        Assert.Contains(".mud-code { font-family: monospace; }", Css);
        Assert.Contains(".mud-hint, .mud-empty { font-style: italic; }", Css);
    }

    [Fact]
    public void TheOrnamentPrimitives_AreDefinedOnce_AndOnlyTheChromeUsesThemSoFar()
    {
        foreach (var cls in new[] { ".mud-orn-bevel", ".mud-orn-divider" })
        {
            Assert.Single(Regex.Matches(Css, Regex.Escape(cls) + @" \{"));
        }
        var pages = Path.Combine(Harness.Root(), "MUD.Web", "Components");
        foreach (var f in Directory.EnumerateFiles(pages, "*.razor", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(f) is "NavShell.razor" or "UpdateBanner.razor" or "StyleGuide.razor") { continue; }   // StyleGuide: its Drawer menu sample wears the drawer's stone   // restyle card 2 and correction 1: the bar, the menu and the update banner are stone
            Assert.DoesNotContain("mud-orn-", File.ReadAllText(f));
        }
    }
}
