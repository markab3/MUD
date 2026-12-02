using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle correction 3 (specs/STYLE_GUIDE.md "Restyle correction 3"): the section bars, the Save bar, the chamfered buttons and the inset fields are nine-slice RASTER slices
// of the owner's mockup (border-image, named by --mud-edge-* tokens), cut by MUD.Web/assets-src/slice.py. These tests read the stylesheet, the WebP headers and
// assets-src/measured.json: every token points at a file of the size its slice numbers assume, nothing is clipped by clip-path (so the focus ring survives), the raster fills meet AA at their
// lightest point, the fallbacks are plain, and the assets stay in budget.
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

    // assets-src/measured.json is written by assets-src/slice.py: the real alpha maxima of the texture overlays and the real size of every slice.
    private static readonly string Measured = Read("MUD.Web", "assets-src", "measured.json");
    private static double TexMax(string texture, string which) => double.Parse(Regex.Match(Measured, "\"" + texture + "\": \\{[^}]*\"" + which + "\": ([.\\d]+)", RegexOptions.Singleline).Groups[1].Value, CultureInfo.InvariantCulture);
    private static string Img(string name) => Path.Combine(Root, "MUD.Web", "wwwroot", "img", name);
    private static (int W, int H) WebpSize(string name)
    {
        // VP8X (extended, has alpha) header: canvas width-1 and height-1 as 24-bit little endian at bytes 24 and 27.
        var b = File.ReadAllBytes(Img(name));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(b, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(b, 8, 4));
        if (System.Text.Encoding.ASCII.GetString(b, 12, 4) == "VP8X") { return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16)); }
        if (System.Text.Encoding.ASCII.GetString(b, 12, 4) == "VP8L") { var bits = b[21] | b[22] << 8 | b[23] << 16 | b[24] << 24; return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF)); }
        throw new InvalidOperationException(name + ": unexpected WebP chunk");
    }

    [Fact]
    public void EveryEdgeToken_PointsAtAFileThatExists()
    {
        var tokens = Regex.Matches(Css, @"^\s*(--mud-(?:edge-[\w-]+|chevron-[\w]+|select-chevron|tex-[\w]+)):\s*url\(\.\./img/([\w.-]+)\)", RegexOptions.Multiline);
        Assert.True(tokens.Count >= 14, "found " + tokens.Count);
        foreach (Match t in tokens) { Assert.True(File.Exists(Img(t.Groups[2].Value)), t.Groups[1].Value + " -> " + t.Groups[2].Value); }
    }

    [Fact]
    public void TheBar_IsARasterSliceOfTheMockup_WithTheSliceNumbersOfItsFile()
    {
        // A nine-slice: 64 px caps (the bracket and gem corners) left and right, 39 px top and bottom of the 136x79 source (the mockup's 103 px bar with the plain rows between its two brackets taken out); shown at 0.72.
        var (w, h) = WebpSize("bar.webp");
        Assert.Equal((136, 79), (w, h));
        Assert.Equal((w, h), WebpSize("bar-red.webp"));
        Assert.Contains("--mud-edge-bar: url(../img/bar.webp) 39 64 39 64 / var(--mud-bar-edge) / 4px stretch;", Css);
        Assert.Contains("--mud-edge-bar-red: url(../img/bar-red.webp) 39 64 39 64 / var(--mud-bar-edge) / 4px stretch;", Css);
        Assert.Equal("28px 46px", Var("--mud-bar-edge"));   // 0.72 css px per source px: a 28px edge (12px rail plus the bracket) top and bottom inside a 56px bar, brackets 46px wide
        Assert.DoesNotMatch(@"--mud-bar-edge: 31px", Css);   // the bar stays 44-56px high at every width, so its image is never scaled up
        Assert.True(39 + 39 < h && 64 + 64 < w);   // a middle slice exists in both directions
    }

    [Fact]
    public void TheQuietBar_IsOneRailOfTheSameMaterial_AndNoBrackets()
    {
        var (w, h) = WebpSize("quiet.webp");
        Assert.Equal((40, 40), (w, h));
        Assert.True(new FileInfo(Img("quiet.webp")).Length < new FileInfo(Img("bar.webp")).Length / 4);
        Assert.Contains("--mud-edge-quiet: url(../img/quiet.webp) 16 / 5px / 0 stretch;", Css);
    }

    [Fact]
    public void TheSaveBar_HasPointedFinialsFromTheMockup_BothEnds()
    {
        var (w, h) = WebpSize("save.webp");
        Assert.Equal((208, 140), (w, h));
        Assert.Contains("--mud-edge-save: url(../img/save.webp) 0 100 0 100 fill / 0 46px 0 46px / 0 stretch;", Css);   // 100 px finials, mirrored, a stretchable middle
        var rule = Regex.Match(Css, @"^\.mud-pinbar \.mud-btn-primary \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("border-image: var(--mud-edge-save)", rule);
        Assert.Contains("min-height: 64px", rule);
    }

    [Fact]
    public void TheSecondaryButton_AndTheField_AreTheMockupsChamferedEdges()
    {
        Assert.Equal((32, 32), WebpSize("btn.webp"));
        Assert.Equal((32, 32), WebpSize("field.webp"));
        Assert.Contains("--mud-edge-btn: url(../img/btn.webp) 12 / 6px / 0 stretch;", Css);
        Assert.Contains("--mud-edge-field: url(../img/field.webp) 12 / 6px / 0 stretch;", Css);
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
    public void TheChevron_SitsInADiamondHolder_BuiltFromTheBarsRail_AtTheLeft()
    {
        Assert.Equal((64, 64), WebpSize("holder.webp"));
        Assert.Contains("--mud-holder: url(../img/holder.webp);", Css);
        Assert.Matches(@"\.mud-collapse > summary::before \{ width: 36px; height: 36px;[^}]*var\(--mud-chevron-closed\)[^}]*var\(--mud-holder\)", Css);
        Assert.Matches(@"\.mud-collapse\[open\] > summary::before \{[^}]*var\(--mud-chevron-open\), var\(--mud-holder\)", Css);
        Assert.Contains("--mud-holder: none;", Regex.Match(Css, @"@media \(prefers-contrast: more\) \{.*?\n\}", RegexOptions.Singleline).Value);
        // the holder is the first thing in the summary (the arrow stays at the left, on the label line): ::before, and the summary is a row
        Assert.Matches(@"\.mud-collapse > summary \{ display: flex; align-items: center;", Css);
    }

    [Fact]
    public void TheChevron_IsTheMockupsOwn_AtTheLeft_PointingRightWhenClosedAndDownWhenOpen()
    {
        Assert.Matches(@"\.mud-collapse > summary::before \{ width: 36px; height: 36px;[^}]*var\(--mud-chevron-closed\) center / 12px 16px", Css);   // the chevron, on the holder
        Assert.Matches(@"\.mud-collapse\[open\] > summary::before \{[^}]*var\(--mud-chevron-open\)", Css);
        Assert.True(File.Exists(Img("chevron-closed.webp")) && File.Exists(Img("chevron-open.webp")));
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
    [InlineData("--mud-cyan-deep", "--mud-teal-dark")]     // the bar fill, light end and dark end (--mud-bar-raster)
    [InlineData("--mud-cyan-deep", "--mud-cyan-deep")]     // hover (flat deep cyan: lighter than the dark end of the resting fill, white text stays AA under the texture)
    [InlineData("--mud-red", "--mud-red-deep")]            // danger (--mud-bar-raster-red)
    public void WhiteText_OnTheTexturedBar_MeetsAA_AtTheLightestPixelOfTheTexture(string light, string dark)
    {
        // img/tex-teal.webp is a luminance overlay: its lightest pixel is the tint (190,240,240) at the measured maximum alpha over the fill's lighter end.
        var white = TexMax("tex-teal", "white_max");
        Assert.True(white > 0 && white <= 0.20, "tex-teal white alpha " + white);
        var lightest = Blend(Var(light), new[] { 190 / 255.0, 240 / 255.0, 240 / 255.0 }, white);
        Assert.True(Contrast.Ratio(Var("--mud-on-dark"), lightest) >= 4.5, "white on " + lightest + " = " + Contrast.Ratio(Var("--mud-on-dark"), lightest).ToString("0.00"));
        Assert.True(Contrast.Ratio(Var("--mud-on-dark"), Var(dark)) >= 4.5);
    }

    [Theory]
    [InlineData("--mud-parchment-light")]
    [InlineData("--mud-parchment-mid")]
    [InlineData("--mud-parchment-dark")]
    [InlineData("--mud-btn-dark")]
    [InlineData("--mud-field-fill")]
    public void DarkInk_OnTheParchmentTexture_MeetsAA_AtTheDarkestPixelOfTheTexture(string surface)
    {
        // img/tex-parchment.webp: black at most `black_max` over the surface (the dark crack lines); soft ink is carried on the wells only.
        var black = TexMax("tex-parchment", "black_max");
        var darkest = Blend(Var(surface), new[] { 0.0, 0.0, 0.0 }, black);
        var worst = Blend(darkest, new[] { 0.16, 0.2, 0.22 }, double.Parse(Regex.Match(Css, @"0 0 0 ([.\d]+) 0'").Groups[1].Value, CultureInfo.InvariantCulture));   // and the grain on top
        Assert.True(Contrast.Ratio(Var("--mud-text"), worst) >= 4.5, "ink on " + surface + " darkest = " + Contrast.Ratio(Var("--mud-text"), worst).ToString("0.00"));
        if (surface == "--mud-parchment-dark") { Assert.True(Contrast.Ratio(Var("--mud-text-soft"), worst) >= 4.5, "soft ink on the darkest well"); }
    }

    [Theory]
    [InlineData("--mud-page", "tex-ground")]
    [InlineData("--mud-panel", "tex-parchment")]
    public void EveryInk_OnTheGreyPageAndPanel_MeetsAA_AtTheDarkestPixelOfTheirTexture(string surface, string texture)
    {
        // Round 3: the page and the open panel are the mockup's grey, not near-white. The darkest pixel is the surface under the texture's black at its measured maximum
        // (assets-src/measured.json), then the grain, then (page only) the vignette's ink at its alpha.
        var black = TexMax(texture, "black_max");
        var worst = Blend(Var(surface), new[] { 0.0, 0.0, 0.0 }, black);
        worst = Blend(worst, new[] { 0.16, 0.2, 0.22 }, double.Parse(Regex.Match(Css, @"0 0 0 ([.\d]+) 0'").Groups[1].Value, CultureInfo.InvariantCulture));
        if (surface == "--mud-page") { worst = Blend(worst, new[] { 20 / 255.0, 28 / 255.0, 32 / 255.0 }, 0.05); }
        foreach (var ink in new[] { "--mud-text", "--mud-text-soft", "--mud-link", "--mud-link-visited", "--mud-link-hover", "--mud-red", "--mud-ok", "--mud-teal-dark" })
        {
            Assert.True(Contrast.Ratio(Var(ink), worst) >= 4.5, ink + " on the darkest " + surface + " pixel " + worst + " = " + Contrast.Ratio(Var(ink), worst).ToString("0.00"));
        }
        Assert.True(TexMax(texture, "white_max") <= 0.20);
    }

    [Fact]
    public void ThePageAndThePanel_AreGrey_NotNearWhite()
    {
        // The mockup's page is about #B0B1B0 and its panel #C6C5C3; the real page is lighter only as far as AA under the texture needs. The old near-white was #E8ECEC / #F6F8F8.
        int Lum(string hex) => (Convert.ToInt32(hex.Substring(1, 2), 16) + Convert.ToInt32(hex.Substring(3, 2), 16) + Convert.ToInt32(hex.Substring(5, 2), 16)) / 3;
        Assert.True(Lum(Var("--mud-page")) <= 222, "page " + Var("--mud-page"));
        Assert.True(Lum(Var("--mud-panel")) <= 224, "panel " + Var("--mud-panel"));
        Assert.Matches(@"\.mud-collapse > \.mud-section-body \{[^}]*background: var\(--mud-panel\)", Css);
        Assert.Matches(@"body \{[^}]*var\(--mud-mottle\)", Css);
        Assert.Contains("--mud-mottle: var(--mud-tex-ground);", Css);
    }

    [Fact]
    public void TheSaveBar_IsAsWideAsTheContentColumn_OnThePageGround_WithNoDarkBand()
    {
        var bar = Regex.Match(Css, @"^\.mud-pinbar \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("background-color: var(--mud-page)", bar);
        Assert.DoesNotContain("--mud-stone", bar);
        Assert.Contains("--mud-tex-ground", bar);
    }

    [Fact]
    public void TheTextureOverlays_AreNoStrongerThanTheContrastTestsAssume()
    {
        Assert.True(TexMax("tex-teal", "white_max") <= 0.20);
        Assert.True(TexMax("tex-parchment", "black_max") <= 0.12);
        Assert.True(TexMax("tex-ground", "black_max") <= 0.12);
        Assert.True(TexMax("tex-stone", "white_max") <= 0.20);   // white-on-stone is measured in FrameAndHeaderTests
    }

    [Fact]
    public void TheChevronOfASelect_IsDarkInkOnTheField_AndTheFocusRingStillShows()
    {
        Assert.Contains("stroke=\"#1B2B2E\"", Read("MUD.Web", "wwwroot", "img", "chevron.svg"));   // --mud-text
        Assert.Equal(Var("--mud-text").ToUpperInvariant(), "#1B2B2E");
        Assert.Contains(":is(input, select, textarea):focus-visible { box-shadow: 0 0 0 5px var(--mud-turquoise); }", Css);
    }

    [Fact]
    public void PrefersContrastMore_GivesPlainBorders_AndFlatTeal()
    {
        var block = Regex.Match(Css, @"@media \(prefers-contrast: more\) \{.*?\n\}", RegexOptions.Singleline).Value;
        foreach (var token in new[] { "--mud-edge-bar", "--mud-edge-bar-red", "--mud-edge-bar-sm", "--mud-edge-bar-sm-red", "--mud-edge-quiet", "--mud-edge-btn", "--mud-edge-btn-off", "--mud-edge-field", "--mud-edge-save", "--mud-edge-panel", "--mud-chevron-closed", "--mud-chevron-open", "--mud-tex-teal", "--mud-tex-parchment", "--mud-tex-ground", "--mud-tex-stone" })
        {
            Assert.Contains(token + ": none", block);
        }
        Assert.Contains(".mud-btn, input:not([type=\"checkbox\"]):not([type=\"radio\"]), select, textarea { border: 2px solid var(--mud-text); }", block);
        Assert.Contains("@media not (prefers-contrast: more)", Css);   // the chevron image only where it is drawn
    }

    [Fact]
    public void TheBarAndButtonHeights_KeepTheTouchTarget_AndTheAssetsStayWithinTheBudget()
    {
        Assert.Matches(@"\.mud-btn \{ min-width: var\(--mud-hit\);", Css);
        Assert.Matches(@"min-height: var\(--mud-hit\); font-size: 16px; box-sizing: border-box;", Css);   // buttons, inputs, selects, textareas: 44px
        var dir = Path.Combine(Root, "MUD.Web", "wwwroot", "img");
        long raster = Directory.GetFiles(dir, "*.webp").Where(f => !f.EndsWith("planar-realms-sword.webp")).Sum(f => new FileInfo(f).Length);
        Assert.True(raster < 400 * 1024, "the mockup slices total " + raster + " bytes");
        long all = Directory.GetFiles(dir).Sum(f => new FileInfo(f).Length);
        Assert.True(all < 700 * 1024, "all images total " + all + " bytes (budget about 700 KB for ALL image assets)");
        Assert.True(File.Exists(Path.Combine(Root, "MUD.Web", "assets-src", "style-mockup-area-editor.png")) && File.Exists(Path.Combine(Root, "MUD.Web", "assets-src", "slice.py")) && File.Exists(Path.Combine(Root, "MUD.Web", "assets-src", "slices.json")), "the slice recipe and the mockup live in the repo");
    }
}
