using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle correction 2 (specs/STYLE_GUIDE.md "Restyle correction 2"): the gem-cornered section bars, the pointed Save bar, the chamfered buttons and the inset fields are
// nine-slice SVG edges (border-image) named by --mud-edge-* tokens. These tests read the stylesheet and the SVG files: every token points at a file, the corners are mirrored
// copies of one drawing, nothing is clipped by clip-path (so the focus ring survives), the new fills meet AA, the fallbacks are plain, and the assets stay in budget.
public class ShapesTests
{
    private static readonly string Root = Harness.Root();
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));
    private static readonly string Css = Read("MUD.Web", "wwwroot", "css", "mobile.css");
    private static string Svg(string name) => Read("MUD.Web", "wwwroot", "img", name);

    private static string Var(string name)
    {
        var m = Regex.Match(Css, @"(?<![\w-])" + Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, name + " is not defined");
        var value = m.Groups[1].Value.Trim();
        var alias = Regex.Match(value, @"^var\((--[\w-]+)\)$");
        return alias.Success ? Var(alias.Groups[1].Value) : value;
    }

    private static string Blend(string bg, double[] ink, double alpha)
    {
        string Ch(int i) => ((int)Math.Round(Convert.ToInt32(bg.Substring(1 + i * 2, 2), 16) * (1 - alpha) + ink[i] * 255 * alpha)).ToString("X2");
        return "#" + Ch(0) + Ch(1) + Ch(2);
    }

    private static double MarbleOpacity() => double.Parse(Regex.Match(Svg("marble.svg"), @"opacity=""([.\d]+)""").Groups[1].Value, CultureInfo.InvariantCulture);

    [Fact]
    public void EveryEdgeToken_PointsAtAFileThatExists()
    {
        var tokens = Regex.Matches(Css, @"^\s*(--mud-(?:edge-[\w-]+|holder|select-chevron|marble)):\s*url\(\.\./img/([\w.-]+)\)", RegexOptions.Multiline);
        Assert.True(tokens.Count >= 11, "found " + tokens.Count);
        foreach (Match t in tokens) { Assert.True(File.Exists(Path.Combine(Root, "MUD.Web", "wwwroot", "img", t.Groups[2].Value)), t.Groups[1].Value + " -> " + t.Groups[2].Value); }
    }

    [Fact]
    public void TheBar_HasThreeLayersAndAGemBracketAtEachCornerByMirroringOneDrawing()
    {
        foreach (var file in new[] { "bar.svg", "bar-red.svg" })
        {
            var svg = Svg(file);
            Assert.Equal(1, Regex.Matches(svg, @"<g id=""k""").Count);                // one corner drawing ...
            Assert.Equal(4, Regex.Matches(svg, @"<use xlink:href=""#k""").Count);     // ... used four times,
            Assert.Equal(3, Regex.Matches(svg, @"scale\(-1 ?-?1\)|scale\(1 -1\)").Count);   // three of them mirrored
            Assert.Equal(3, Regex.Matches(svg, @"<path fill-rule=""evenodd""").Count); // very dark outer, silver bevel, inner dark teal / red
            Assert.Contains("url(#v)", svg);                                          // the bevel is a gradient (light to dark metal)
        }
        Assert.Contains("--mud-edge-bar: url(../img/bar.svg) 20 / 20px / 8px stretch;", Css);   // the corner pieces stand 8px out of the box
    }

    [Fact]
    public void TheQuietBar_HasOneEdgeLayer_SmallBrackets_AndNoGem()
    {
        var svg = Svg("bar-quiet.svg");
        Assert.Equal(1, Regex.Matches(svg, @"<path fill-rule=""evenodd""").Count);
        Assert.Equal(4, Regex.Matches(svg, @"<use xlink:href=""#k""").Count);
        Assert.DoesNotContain("M8 1 15 8", svg);     // the big bar's diamond gem
        Assert.True(Svg("bar-quiet.svg").Length < Svg("bar.svg").Length / 2);
    }

    [Fact]
    public void TheSaveBar_HasPointedFinials_BothEnds_AndAGemInEach()
    {
        var svg = Svg("save.svg");
        Assert.Matches(@"d=""M0 26 ", svg);                                   // the left tip is at the middle of the end,
        Assert.Matches(@" L100 26 ", svg);                                    // the right tip too: an arrowhead-like taper
        Assert.Equal(2, Regex.Matches(svg, @"<use xlink:href=""#g""").Count);
        Assert.Contains("--mud-edge-save: url(../img/save.svg) 0 32 0 32 fill / 0 32px 0 32px / 0 stretch;", Css);
        var rule = Regex.Match(Css, @"^\.mud-pinbar \.mud-btn-primary \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("border-image: var(--mud-edge-save)", rule);
    }

    [Fact]
    public void TheSecondaryButton_IsChamfered45Degrees_AndTheFieldToo()
    {
        Assert.Contains("M8 0H24L32 8V24L24 32H8L0 24V8Z", Svg("btn.svg"));       // equal x and y step at every corner: 45 degrees
        Assert.Contains("M6 0H14L20 6V14L14 20H6L0 14V6Z", Svg("field.svg"));
        Assert.Matches(@"\.mud-btn \{[^}]*border-image: var\(--mud-edge-btn\)", Css);
        Assert.Matches(@"input:not\(\[type=""checkbox""\]\):not\(\[type=""radio""\]\), select, textarea \{[^}]*border-image: var\(--mud-edge-field\)", Css);
    }

    [Fact]
    public void NoClipPath_IsUsedOnAControl_SoTheFocusRingIsNeverClipped()
    {
        Assert.DoesNotContain("clip-path", Regex.Replace(Css, @"/\*.*?\*/", "", RegexOptions.Singleline));
        Assert.Contains(".mud-btn:focus-visible { box-shadow: 0 0 0 5px var(--mud-turquoise); }", Css);
        Assert.Contains(".mud-pinbar :focus-visible { outline: 3px solid var(--mud-turquoise);", Css);
    }

    [Fact]
    public void TheChevron_SitsInADiamondHolderAtTheLeft_PointingRightWhenClosedAndDownWhenOpen()
    {
        Assert.Contains("M14 1 27 14 14 27 1 14Z", Svg("holder.svg"));
        Assert.Matches(@"\.mud-collapse > summary::before \{ width: 28px; height: 28px;[^}]*var\(--mud-holder\)", Css);
        Assert.Contains(".mud-collapse[open] > summary::before { transform: rotate(90deg); }", Css);
    }

    [Theory]
    [InlineData("--mud-btn-light")]
    [InlineData("--mud-btn-dark")]
    [InlineData("--mud-btn-hover-light")]
    [InlineData("--mud-btn-hover-dark")]
    [InlineData("--mud-field-fill")]
    [InlineData("--mud-metal-light")]
    [InlineData("--mud-metal-dark")]
    public void DarkInk_OnTheNewLightSurfaces_MeetsAA_EvenUnderTheGrain(string surface)
    {
        // ink, link and the soft hint colour on the button, input and count-plate fills; the grain darkens a pixel by at most its alpha
        var grain = double.Parse(Regex.Match(Css, @"0 0 0 ([.\d]+) 0'").Groups[1].Value, CultureInfo.InvariantCulture);
        var worst = Blend(Var(surface), new[] { 0.16, 0.2, 0.22 }, grain);
        foreach (var ink in new[] { "--mud-text", "--mud-text-soft" })
        {
            if (surface.StartsWith("--mud-metal") && ink == "--mud-text-soft") { continue; }   // the count plate carries --mud-text only
            if (surface.StartsWith("--mud-btn") && ink == "--mud-text-soft") { continue; }     // buttons carry --mud-text only (soft text is the disabled state, on parchment-dark)
            Assert.True(Contrast.Ratio(Var(ink), worst) >= 4.5, ink + " on " + surface + " + grain = " + Contrast.Ratio(Var(ink), worst).ToString("0.00"));
        }
        Assert.True(Contrast.Ratio(Var("--mud-text"), Var(surface)) >= 4.5);
    }

    [Theory]
    [InlineData("--mud-teal", "--mud-teal-dark")]
    [InlineData("--mud-cyan-ink", "--mud-teal")]
    [InlineData("--mud-red", "--mud-red-deep")]
    public void WhiteText_OnTheMarbledBar_MeetsAA_AtTheLightestVein(string a, string b)
    {
        // img/marble.svg: pale veins rgb(.55,.88,.9) at the file's opacity over the fill; the lightest pixel of the bar is the pale vein over the lighter gradient end
        var vein = Blend(Var(a), new[] { 0.55, 0.88, 0.9 }, MarbleOpacity());
        Assert.True(Contrast.Ratio(Var("--mud-on-dark"), vein) >= 4.5, "white on " + vein + " = " + Contrast.Ratio(Var("--mud-on-dark"), vein).ToString("0.00"));
        Assert.True(Contrast.Ratio(Var("--mud-on-dark"), Var(b)) >= 4.5);
    }

    [Fact]
    public void TheChevronOfASelect_IsDarkInkOnTheField_AndTheFocusRingStillShows()
    {
        Assert.Contains("stroke=\"#1B2B2E\"", Svg("chevron.svg"));   // --mud-text
        Assert.Equal(Var("--mud-text").ToUpperInvariant(), "#1B2B2E");
        Assert.Contains(":is(input, select, textarea):focus-visible { box-shadow: var(--mud-inset), 0 0 0 5px var(--mud-turquoise); }", Css);
    }

    [Fact]
    public void PrefersContrastMore_GivesPlainBorders_AndFlatTeal()
    {
        var block = Regex.Match(Css, @"@media \(prefers-contrast: more\) \{.*?\n\}", RegexOptions.Singleline).Value;
        foreach (var token in new[] { "--mud-edge-bar", "--mud-edge-bar-red", "--mud-edge-bar-sm", "--mud-edge-bar-sm-red", "--mud-edge-quiet", "--mud-edge-btn", "--mud-edge-btn-off", "--mud-edge-field", "--mud-edge-save", "--mud-holder", "--mud-marble" })
        {
            Assert.Contains(token + ": none", block);
        }
        Assert.Contains(".mud-btn, input:not([type=\"checkbox\"]):not([type=\"radio\"]), select, textarea { border: 2px solid var(--mud-text); }", block);
        Assert.Contains("@media not (prefers-contrast: more)", Css);   // the holder glyph only where the image is drawn
    }

    [Fact]
    public void TheBarAndButtonHeights_KeepTheTouchTarget_AndTheAssetsStayWithinTheBudget()
    {
        Assert.Matches(@"\.mud-btn \{ min-width: var\(--mud-hit\);", Css);
        Assert.Matches(@"min-height: var\(--mud-hit\); font-size: 16px; box-sizing: border-box;", Css);   // buttons, inputs, selects, textareas: 44px
        var dir = Path.Combine(Root, "MUD.Web", "wwwroot", "img");
        var added = new[] { "bar.svg", "bar-red.svg", "bar-sm.svg", "bar-sm-red.svg", "bar-quiet.svg", "btn.svg", "btn-off.svg", "field.svg", "save.svg", "holder.svg", "chevron.svg", "marble.svg" };
        long total = 0;
        foreach (var f in added) { total += new FileInfo(Path.Combine(dir, f)).Length; }
        Assert.True(total < 40 * 1024, "correction 2 assets total " + total + " bytes");
        long all = Directory.GetFiles(dir).Sum(f => new FileInfo(f).Length);
        Assert.True(all < 250 * 1024, "all images total " + all + " bytes (budget for both corrections about 250 KB)");
    }
}
