using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle series, card 4 (sweep): ONE test that reads the whole stylesheet instead of a list of pairs somebody remembered.
//  1. RULES: every rule of mobile.css that sets BOTH a text `color` and a background (colour, or the colours of a gradient, both ends) is resolved through the
//     variables and measured, hover / active / disabled / selected / visited / error rules included (they are rules like any other). 4.5:1.
//  2. SURFACES: every text colour the theme uses is measured on every surface it can land on (a rule that sets only the colour inherits the surface of its
//     parent, so these pairs cannot be seen rule by rule). 4.5:1 for text.
//  3. TEXTURE: text over the grain and the stone's cracks at the worst pixel (the grain darkens by at most its alpha; the crack highlight lightens by its alpha).
// Colours come from the variables (never copied here), so changing one in :root re-runs everything. Text 4.5:1 (WCAG 2.x AA; large text is held to the same bar).
public class SweepContrastTests
{
    private static readonly string Css = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));

    private static string Raw(string name)
    {
        var m = Regex.Match(Css, @"(?<![\w-])" + Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, name + " is not defined");
        return m.Groups[1].Value.Trim();
    }

    private static string Var(string name)
    {
        var value = Raw(name);
        var alias = Regex.Match(value, @"^var\((--[\w-]+)\)$");
        return alias.Success ? Var(alias.Groups[1].Value) : value;
    }

    // Replaces var(--x) by its definition until none is left.
    private static string Expand(string value)
    {
        for (var i = 0; i < 8 && value.Contains("var(--"); i++)
        {
            value = Regex.Replace(value, @"var\((--[\w-]+)\)", m => Raw(m.Groups[1].Value));
        }
        return value;
    }

    // The opaque six-digit colours in a value, after variables are expanded; url(...) (the textures) and translucent rgb() are not colours of a surface.
    private static List<string> Colours(string value)
    {
        value = Regex.Replace(Expand(value), @"url\(""[^""]*""\)", "");
        return Regex.Matches(value, @"#[0-9A-Fa-f]{6}\b").Select(m => m.Value).Distinct().ToList();
    }

    private static string Decl(string body, string prop)
    {
        var m = Regex.Match(body, @"(?:^|[;\s])" + Regex.Escape(prop) + @":\s*([^;]+)");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static IEnumerable<(string Selector, string Body)> Rules() =>
        Regex.Matches(Regex.Replace(Css, @"/\*.*?\*/", "", RegexOptions.Singleline), @"([^{}]+)\{([^{}]*)\}")
            .Select(m => (Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim().TrimStart('}', ' '), m.Groups[2].Value))
            .Where(r => !r.Item1.StartsWith("@") && !r.Item1.StartsWith(":root"));

    private static void Fail(List<string> bad) => Assert.True(bad.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, bad));

    [Fact]
    public void EveryRuleThatSetsATextColourAndABackground_MeetsAA_AtBothEndsOfAnyGradient()
    {
        var bad = new List<string>();
        var checkedRules = 0;
        foreach (var (selector, body) in Rules())
        {
            var color = Decl(body, "color");
            var bgValue = Decl(body, "background-color");
            var shorthand = Decl(body, "background");
            if (color == "" || (bgValue == "" && shorthand == "")) { continue; }
            // background-image carrying a gradient: its colours are further surfaces under the text.
            var surfaces = Colours(bgValue + " " + shorthand + " " + Decl(body, "background-image"));
            var fgs = Colours(color);
            if (fgs.Count == 0 || surfaces.Count == 0) { continue; }
            checkedRules++;
            foreach (var fg in fgs)
            {
                foreach (var bg in surfaces)
                {
                    var ratio = Contrast.Ratio(fg, bg);
                    if (ratio < 4.5) { bad.Add($"{selector}: {fg} on {bg} = {ratio:0.00}"); }
                }
            }
        }
        Assert.True(checkedRules > 20, "the parser found only " + checkedRules + " rules: it no longer reads the stylesheet");
        Fail(bad);
    }

    // --mud-border-soft is a surface only for the quiet bar's hover (dark teal text on it, ControlContrastTests) and a hairline elsewhere, so it is not in the
    // light surfaces below; --mud-gold-light is trim (a 3:1 edge, tested below), never text.
    private static readonly string[] DarkSurfaces = { "--mud-stone", "--mud-stone-light", "--mud-stone-deep", "--mud-teal-dark", "--mud-teal", "--mud-cyan-ink", "--mud-red", "--mud-red-deep" };
    private static readonly string[] InkText = { "--mud-text", "--mud-text-soft", "--mud-link", "--mud-link-visited", "--mud-link-hover", "--mud-cyan-ink", "--mud-cyan-deep", "--mud-red", "--mud-ok", "--mud-teal-dark" };
    private static readonly string[] LightSurfaces = { "--mud-parchment-light", "--mud-parchment-mid", "--mud-parchment-dark", "--mud-warn-bg" };

    public static IEnumerable<object[]> InkOnLight() => from fg in InkText from bg in LightSurfaces select new object[] { fg, bg };

    // Only the pairs that occur: silver, gold-light and the dim border-soft are trim / secondary text on STONE and the drawer (not on the red bars); on-dark is everywhere.
    public static IEnumerable<object[]> LightOnDark() =>
        (from bg in DarkSurfaces select new object[] { "--mud-on-dark", bg })
        .Concat(from bg in new[] { "--mud-stone", "--mud-stone-deep", "--mud-teal-dark" } select new object[] { "--mud-silver", bg })
        .Concat(new[] { new object[] { "--mud-border-soft", "--mud-stone" }, new object[] { "--mud-border-soft", "--mud-stone-light" } });

    // Ink colours that are not meant for every surface: links, the ok / error colours and the cyan inks never sit on the warning wash or the dark parchment
    // only if they pass, so nothing is exempt here: the whole matrix has to pass.
    [Theory]
    [MemberData(nameof(InkOnLight))]
    public void EveryInkColour_MeetsAA_OnEveryLightSurface(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 4.5, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)).ToString("0.00"));

    [Theory]
    [MemberData(nameof(LightOnDark))]
    public void EveryLightColour_MeetsAA_OnTheDarkSurfaces(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 4.5, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)).ToString("0.00"));

    private static string Blend(string bg, double[] ink, double alpha)
    {
        string Ch(int i) => ((int)Math.Round(Convert.ToInt32(bg.Substring(1 + i * 2, 2), 16) * (1 - alpha) + ink[i] * alpha)).ToString("X2");
        return "#" + Ch(0) + Ch(1) + Ch(2);
    }

    private static double Alpha(string value) =>
        double.Parse(Regex.Match(value, @"([.\d]+)\)\s*$").Groups[1].Value, CultureInfo.InvariantCulture);

    // The grain is dark ink (rgb .16 .2 .22) at the alpha written in the SVG; the worst pixel for dark text is that ink fully over the surface.
    [Theory]
    [MemberData(nameof(InkOnLight))]
    public void DarkText_OnTheGrain_MeetsAA_AtTheWorstPixel(string fg, string bg)
    {
        var alpha = double.Parse(Regex.Match(Css, @"0 0 0 ([.\d]+) 0'").Groups[1].Value, CultureInfo.InvariantCulture);
        var worst = Blend(Var(bg), new[] { 0.16 * 255, 0.2 * 255, 0.22 * 255 }, alpha);
        // The grain sits on the page and on the quiet bars (parchment mid / dark and the wells); the lighter surfaces carry none, and the warning wash none.
        if (bg is "--mud-parchment-light" or "--mud-warn-bg") { return; }
        // The cyan inks sit on flat surfaces only (hook chips, the "new, not saved" row on the flat hover parchment, ghost links on the map), never on the grain.
        if (fg is "--mud-cyan-ink" or "--mud-cyan-deep" && bg == "--mud-parchment-dark") { return; }
        Assert.True(Contrast.Ratio(Var(fg), worst) >= 4.5, fg + " on grain over " + bg + " = " + Contrast.Ratio(Var(fg), worst).ToString("0.00"));
    }

    // The stone: cracks are dark lines (they only darken), the chisel highlight is white at its alpha (it lightens): light text at the lightest pixel.
    [Theory]
    [InlineData("--mud-on-dark")]
    [InlineData("--mud-silver")]
    [InlineData("--mud-border-soft")]
    public void LightText_OnTheStone_MeetsAA_AtTheLightestPixel(string fg)
    {
        var lightest = Blend(Var("--mud-stone"), new[] { 255.0, 255.0, 255.0 }, Alpha(Var("--mud-crack-light")));
        Assert.True(Contrast.Ratio(Var(fg), lightest) >= 4.5, fg + " on the lightest stone " + lightest + " = " + Contrast.Ratio(Var(fg), lightest).ToString("0.00"));
    }

    // Section bars, buttons and table heads: the teal gradient, both ends (the bevel is a 1px edge, never under the text), and the gold-light trim as a 3:1 edge.
    [Fact]
    public void LightText_OnTheTealBarFill_MeetsAA_AtBothEnds_AndTheGoldTrimIsAnEdge()
    {
        foreach (var bg in new[] { Var("--mud-teal"), Var("--mud-teal-dark"), Var("--mud-cyan-ink") })
        {
            Assert.True(Contrast.Ratio(Var("--mud-on-dark"), bg) >= 4.5, "on-dark on " + bg + " = " + Contrast.Ratio(Var("--mud-on-dark"), bg).ToString("0.00"));
        }
        foreach (var bg in new[] { "--mud-stone", "--mud-teal-dark", "--mud-red" })
        {
            Assert.True(Contrast.Ratio(Var("--mud-gold-light"), Var(bg)) >= 3.0, "gold-light on " + bg + " = " + Contrast.Ratio(Var("--mud-gold-light"), Var(bg)).ToString("0.00"));
        }
    }

    // Focus rings: the ring must read on every surface the controls sit on (3:1, WCAG 2.2 1.4.11): dark teal on the parchments, turquoise on the stone and the bars.
    [Theory]
    [InlineData("--mud-teal-dark", "--mud-parchment-light")]
    [InlineData("--mud-teal-dark", "--mud-parchment-mid")]
    [InlineData("--mud-teal-dark", "--mud-parchment-dark")]
    [InlineData("--mud-teal-dark", "--mud-border-soft")]
    [InlineData("--mud-teal-dark", "--mud-warn-bg")]
    [InlineData("--mud-turquoise", "--mud-stone")]
    [InlineData("--mud-turquoise", "--mud-stone-deep")]
    [InlineData("--mud-turquoise", "--mud-stone-light")]
    [InlineData("--mud-turquoise", "--mud-teal-dark")]
    [InlineData("--mud-turquoise", "--mud-teal")]
    [InlineData("--mud-turquoise", "--mud-red")]
    public void FocusRings_Meet3to1_OnEverySurface(string ring, string surface) =>
        Assert.True(Contrast.Ratio(Var(ring), Var(surface)) >= 3.0, ring + " on " + surface + " = " + Contrast.Ratio(Var(ring), Var(surface)).ToString("0.00"));

    // Borders and fills that carry meaning (control edges, the ok / error / warning edges, the bar fills of the usage page) need 3:1 against what they sit on.
    [Theory]
    [InlineData("--mud-border", "--mud-parchment-mid")]
    [InlineData("--mud-border", "--mud-parchment-light")]
    [InlineData("--mud-border", "--mud-parchment-dark")]
    [InlineData("--mud-steel", "--mud-parchment-light")]
    [InlineData("--mud-ok", "--mud-parchment-light")]
    [InlineData("--mud-red", "--mud-parchment-light")]
    [InlineData("--mud-gold", "--mud-parchment-light")]
    [InlineData("--mud-gold", "--mud-parchment-dark")]
    [InlineData("--mud-warn-border", "--mud-warn-bg")]
    [InlineData("--mud-warn-border", "--mud-parchment-light")]
    [InlineData("--mud-teal", "--mud-parchment-dark")]
    [InlineData("--mud-red", "--mud-parchment-dark")]
    [InlineData("--mud-cyan-ink", "--mud-parchment-light")]
    [InlineData("--mud-silver", "--mud-stone")]
    [InlineData("--mud-silver", "--mud-teal-dark")]
    public void MeaningfulEdgesAndFills_Meet3to1(string fg, string bg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var(bg)) >= 3.0, fg + " on " + bg + " = " + Contrast.Ratio(Var(fg), Var(bg)).ToString("0.00"));
}
