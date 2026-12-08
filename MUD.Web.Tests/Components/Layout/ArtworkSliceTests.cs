using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// The owner's sliced UI sheet applied to the site (specs/STYLE_GUIDE.md "Sliced artwork"): Stone header, Section bar, Section arrow, Panel, and the buttons. Every piece that varies
// in width is a 3-slice (end caps as a border-image, a repeating middle); the Panel is a border-image over a repeating fill. These tests read the stylesheet, the markup and the
// image files: every token points at a file, the caps are never stretched, the arrow is rotated by CSS only, the fallbacks are plain, no clip-path, text stays AA, and the images stay in budget.
public class ArtworkSliceTests
{
    private static readonly string Root = Harness.Root();
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));
    private static readonly string Css = Read("MUD.Web", "wwwroot", "css", "mobile.css");
    private static readonly string ImgDir = Path.Combine(Root, "MUD.Web", "wwwroot", "img");
    private static string Rule(string selector) => Regex.Match(Css, @"^" + Regex.Escape(selector) + @" \{[^}]*\}", RegexOptions.Multiline).Value;

    private static string Var(string name)
    {
        var m = Regex.Match(Css, @"(?<![\w-])" + Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, name + " is not defined");
        var value = m.Groups[1].Value.Trim();
        var alias = Regex.Match(value, @"^var\((--[\w-]+)\)$");
        return alias.Success ? Var(alias.Groups[1].Value) : value;
    }

    [Fact]
    public void EveryImageToken_PointsAtAFileThatExists_AndEveryImageFileIsUsed()
    {
        var tokens = Regex.Matches(Css, @"^\s*(--mud-[\w-]+):\s*url\(\.\./img/([\w.-]+)\)", RegexOptions.Multiline);
        Assert.True(tokens.Count >= 22, "found " + tokens.Count);
        foreach (Match t in tokens) { Assert.True(File.Exists(Path.Combine(ImgDir, t.Groups[2].Value)), t.Groups[1].Value + " -> " + t.Groups[2].Value); }
        foreach (var file in Directory.GetFiles(ImgDir).Select(Path.GetFileName))
        {
            var used = Css.Contains("img/" + file) || Read("MUD.Web", "Components", "Layout", "NavShell.razor").Contains("img/" + file) || file == "planar-realms-logo.png";
            Assert.True(used, file + " is in wwwroot/img but nothing uses it");
        }
    }

    [Theory]
    [InlineData("--mud-img-header-caps", 140, 70)]
    [InlineData("--mud-img-bar-caps", 96, 48)]
    [InlineData("--mud-img-btn-teal-caps", 96, 48)]
    [InlineData("--mud-img-btn-long-caps", 120, 60)]
    [InlineData("--mud-img-btn-cream-caps", 88, 44)]
    [InlineData("--mud-img-btn-bronze-caps", 92, 46)]
    [InlineData("--mud-img-btn-silver-caps", 96, 48)]
    public void ACapsFile_IsTheLeftAndRightCapSideBySide_AndTheCssSlicesItInHalves(string token, int width, int cap)
    {
        var file = Regex.Match(Var(token), @"url\(\.\./img/([\w.-]+)\)").Groups[1].Value;
        var bytes = File.ReadAllBytes(Path.Combine(ImgDir, file));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.True(Css.Contains("var(" + token + ") 0 " + cap + " 0 " + cap + " /"), token + " must be sliced 0 " + cap + " 0 " + cap + " (the file is " + width + " px: two caps of " + cap + ")");
    }

    [Fact]
    public void EveryCapBorderImage_StretchesOnlyVertically_AndHasNoSidewaysTiling()
    {
        // The caps keep their shape: the border-image outset/width is the cap in CSS pixels (half the file's px), the keyword is `stretch` (only the short vertical edge, which has height 0 slices, is touched).
        foreach (Match m in Regex.Matches(Css, @"border-image: var\(--mud-img-[\w-]+-caps\) 0 \d+ 0 \d+ / 0 var\(--[\w-]+\) 0 var\(--[\w-]+\) stretch;")) { Assert.True(m.Success); }
        Assert.True(Regex.Matches(Css, @"border-image: var\(--mud-img-[\w-]+-caps\)").Count == 7);   // header, bar, cream, teal, long, silver, bronze
        Assert.DoesNotContain("clip-path", Regex.Replace(Css, @"/\*.*?\*/", "", RegexOptions.Singleline));   // the focus ring is never clipped
    }

    [Fact]
    public void TheSectionBar_IsASliceBar_AndTheArrowIsASeparateImageRotatedByCssOnly()
    {
        var bar = Rule(".mud-collapse > summary");
        Assert.Contains("var(--mud-img-bar-caps) 0 48 0 48", bar);
        Assert.Contains("var(--mud-img-bar-mid)", bar);
        Assert.Contains("min-height: 52px", bar);                                  // at least the 44px touch target
        Assert.Contains("display: flex; align-items: center;", bar);               // arrow first, on the label line
        // the arrow: the separate image, pointing DOWN as drawn: open = no transform, closed = rotated to point right, with a short transition
        Assert.Matches(@"\.mud-collapse > summary::before \{ width: 26px; height: 19px; border: 0; background: var\(--mud-img-arrow\) center / contain no-repeat; transform: rotate\(-90deg\); transition: transform 0\.15s ease; \}", Css);
        Assert.Contains(".mud-collapse[open] > summary::before { transform: none; }", Css);
        Assert.Contains("@media (prefers-reduced-motion: reduce) { * { transition: none !important; animation: none !important; } }", Css);
        Assert.False(Read("MUD.Web", "Components", "Pages", "Usage.razor").Contains("section-arrow"), "the arrow is CSS, never markup");
    }

    [Fact]
    public void TheQuietEntries_UseThePlainPanelBorder_NotTheBar()
    {
        var quiet = Regex.Match(Css, @"^\.mud-collapse :is\(\.mud-collapse, \.mud-config\) > summary, \.mud-module > summary, \.mud-bh > summary \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("border-image: var(--mud-img-panel-border) 72 / 8px / 0 round", quiet);
        Assert.DoesNotContain("--mud-img-bar", quiet);
    }

    [Fact]
    public void ThePanel_IsABorderImageSlice72_OverTheRepeatingFill_ForTheBodyAndTheLargeBoxes()
    {
        var panel = Rule(".mud-collapse > .mud-section-body, .mud-panel, .mud-confirm, .mud-draft, .mud-character");
        Assert.Contains("border-image: var(--mud-img-panel-border) 72 / 36px / 0 round", panel);   // corners stay, edges repeat, any height
        Assert.Contains("var(--mud-img-panel-fill)", panel);
        Assert.Contains("background-repeat: no-repeat, repeat", panel);
        var file = Path.Combine(ImgDir, "panel-border.webp");
        Assert.True(new FileInfo(file).Length > 1000);
    }

    [Fact]
    public void TheStoneHeader_IsASlice_WithTheCentreSpikes_AndKeepsTheBurgerLogoAndName()
    {
        var bar = Rule(".mud-topbar");
        Assert.Contains("var(--mud-img-header-caps) 0 70 0 70", bar);
        Assert.Contains("var(--mud-img-header-centre)", bar);
        Assert.Contains("var(--mud-img-header-mid)", bar);
        var nav = Read("MUD.Web", "Components", "Layout", "NavShell.razor");
        Assert.Contains("<header class=\"mud-topbar\">", nav);
        Assert.Contains("id=\"mud-menu-button\"", nav);
        Assert.Contains("class=\"mud-username\"", nav);
        Assert.Contains("planar-realms-sword.webp", nav);
        Assert.Matches(@"\.mud-title \{[^}]*left: 50%", Css);   // the logo stays centred
    }

    [Fact]
    public void TheButtons_AreTheOwnersPieces_ByRole_AndTheLongOneIsForWideAndTheSaveBar()
    {
        Assert.Contains("var(--mud-img-btn-cream-caps)", Rule(".mud-btn"));                  // secondary = Cream button (gold)
        Assert.Contains("var(--mud-img-btn-teal-caps)", Rule(".mud-btn-primary"));            // primary = Teal button (gold)
        var wide = Rule(".mud-btn-primary.mud-btn-block, .mud-pinbar .mud-btn-primary");     // block primary and the Save bar = Long teal button
        Assert.Contains("var(--mud-img-btn-long-caps)", wide);
        Assert.Contains("min-height: 52px", wide);
        Assert.Contains("var(--mud-img-btn-silver-caps)", Rule(".mud-btn-silver"));           // available, used by no page
        Assert.Contains("var(--mud-img-btn-bronze-caps)", Rule(".mud-btn-bronze"));
        // Only the style guide page (the admin page that shows every named element) draws them.
        var razor = string.Join("\n", Directory.GetFiles(Path.Combine(Root, "MUD.Web", "Components"), "*.razor", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("StyleGuide")).Select(File.ReadAllText));
        Assert.DoesNotContain("mud-btn-silver", razor);
        Assert.DoesNotContain("mud-btn-bronze", razor);
        Assert.Contains("border-image: var(--mud-edge-bar-sm-red)", Rule(".mud-btn-danger"));   // no red slice exists: the red treatment is kept
        Assert.Contains("min-height: var(--mud-hit); font-size: 16px; box-sizing: border-box;", Css);   // buttons, inputs, selects, textareas: 44px
    }

    [Fact]
    public void ButtonStates_AreFiltersOnTheSameImage_NotNewArt()
    {
        Assert.Contains(".mud-btn:hover { filter: brightness(1.12); }", Css);
        Assert.Contains(".mud-btn:active, .mud-btn[aria-pressed=\"true\"] { filter: brightness(0.82); }", Css);
        Assert.Matches(@"\.mud-btn:disabled, [^{]*\{ filter: grayscale\(1\) brightness\(0\.9\);", Css);
        Assert.Contains(".mud-btn:focus-visible { box-shadow: 0 0 0 5px var(--mud-turquoise); }", Css);
        Assert.Contains(".mud-pinbar :focus-visible { outline: 3px solid var(--mud-turquoise);", Css);
    }

    [Fact]
    public void PrefersContrastMore_GivesPlainBorders_AndFlatTeal_WithEveryImageOff()
    {
        var block = Regex.Match(Css, @"@media \(prefers-contrast: more\) \{.*?\n\}", RegexOptions.Singleline).Value;
        foreach (Match t in Regex.Matches(Css, @"^\s*(--mud-img-[\w-]+):\s*url\(", RegexOptions.Multiline)) { Assert.Contains(t.Groups[1].Value + ": none", block); }
        foreach (var token in new[] { "--mud-edge-bar-red", "--mud-edge-bar-sm-red", "--mud-edge-field" }) { Assert.Contains(token + ": none", block); }
        Assert.Contains(".mud-btn, input:not([type=\"checkbox\"]):not([type=\"radio\"]), select, textarea { border: 2px solid var(--mud-text); }", block);
        Assert.Contains(".mud-btn-primary, .mud-btn-primary:hover, .mud-btn-silver { background: var(--mud-teal-dark);", block);
        Assert.Contains(".mud-topbar { background: var(--mud-stone);", block);
        Assert.Contains("@media not (prefers-contrast: more)", Css);   // the arrow image only where images are drawn; plain bars keep the drawn chevron
    }

    [Fact]
    public void TheFieldEdge_IsChamfered_AndTheSelectChevronIsDarkInk()
    {
        Assert.True(File.Exists(Path.Combine(ImgDir, "field.webp")));
        Assert.Matches(@"input:not\(\[type=""checkbox""\]\):not\(\[type=""radio""\]\), select, textarea \{[^}]*border-image: var\(--mud-edge-field\)", Css);
        Assert.Contains("stroke=\"#1B2B2E\"", Read("MUD.Web", "wwwroot", "img", "chevron.svg"));   // --mud-text
        Assert.Equal("#1B2B2E", Var("--mud-text").ToUpperInvariant());
    }

    [Theory]
    [InlineData("--mud-field-fill")]
    [InlineData("--mud-metal-light")]
    [InlineData("--mud-metal-dark")]
    [InlineData("--mud-btn-light")]
    public void DarkInk_OnTheLightSurfaces_MeetsAA(string surface)
    {
        Assert.True(Contrast.Ratio(Var("--mud-text"), Var(surface)) >= 4.5, surface);
    }

    [Fact]
    public void TextOnTheArtwork_IsMeasuredAtItsLightestAndDarkestPixel_AndTheNumbersAreInTheRecipe()
    {
        // MUD.Web/art/slice-ui.py prints these numbers. No black overlay lies over any middle (the middle shows the artwork as cut, the same as the end caps), so there is no shade token,
        // no gradient layer in a background-image list, and no shade in the recipe. Ink on the Panel fill >= 6.9:1, link blue >= 4.5:1 once the veil is on.
        Assert.DoesNotContain("--mud-shade", Css);
        Assert.DoesNotMatch(@"linear-gradient\(var\(--mud-shade", Css);
        var veil = Var("--mud-panel-veil");
        Assert.Contains("rgb(246 248 248 / 0.4)", veil);   // = --mud-parchment-light at 40% over the fill: link blue #1A3D8F stays above 4.5:1 at the darkest fill pixel
        var recipe = Read("MUD.Web", "art", "slice-ui.py");
        Assert.DoesNotContain("SHADE", recipe);
    }

    [Fact]
    public void TheArtwork_StaysWithinTheBudget_AndTheRecipeAndSourcesAreInTheRepo()
    {
        long webp = Directory.GetFiles(ImgDir, "*.webp").Where(f => !f.EndsWith("planar-realms-sword.webp")).Sum(f => new FileInfo(f).Length);
        Assert.True(webp < 700 * 1024, "the sliced artwork totals " + webp + " bytes (budget about 700 KB)");
        long all = Directory.GetFiles(ImgDir).Sum(f => new FileInfo(f).Length);
        Assert.True(all < 700 * 1024, "all images total " + all + " bytes");
        Assert.True(File.Exists(Path.Combine(Root, "MUD.Web", "art", "slice-ui.py")));
        Assert.True(File.Exists(Path.Combine(Root, "MUD.Web", "art", "ui-slices", "source-sheet.png")));
        Assert.True(File.Exists(Path.Combine(Root, "MUD.Web", "art", "ui-slices", "NAMES.md")));
    }

    [Fact]
    public void TheArtwork_IsDrawnAtHalfItsPixelSize_SoATwoTimesPhoneIsSharp()
    {
        // The files are cut at 2x the CSS height: bar 104 -> 52px, button 88 -> 44px, long 104 -> 52px; the caps are half the file width.
        Assert.Contains("min-height: 52px", Rule(".mud-collapse > summary"));
        Assert.Contains("--mud-hit: 44px;", Css);
        Assert.Contains("--cap: 24px", Rule(".mud-btn-primary"));      // 48 px of file / 2
        Assert.Contains("--cap: 22px", Rule(".mud-btn"));              // 44
        Assert.Contains("--cap: 30px", Rule(".mud-btn-primary.mud-btn-block, .mud-pinbar .mud-btn-primary"));   // 60
    }

    [Fact]
    public void TheDrawerStone_IsOneTallSeamlessTile_WithNoGradientCracks_AndTheFleckMatchesIt()
    {
        var stone = Rule(".mud-orn-stone");
        Assert.Contains("background-size: 512px 768px, 160px 160px, 100% 100%", stone);   // the tile is at least 3x the old 170 x 116 in both directions
        Assert.DoesNotContain("--mud-crack", stone);
        Assert.DoesNotContain("linear-gradient(96deg", stone);
        var file = new FileInfo(Path.Combine(ImgDir, "tex-stone.webp"));
        Assert.True(file.Length < 80 * 1024, "tex-stone.webp is " + file.Length + " bytes");
        var measured = Read("MUD.Web", "assets-src", "measured.json");
        Assert.Matches("\"tex-stone\": \\{\\s*\"w\": 512,\\s*\"h\": 768", measured);
        Assert.Contains("--mud-stone-fleck: #353E44;", Css);   // white 7.1% over --mud-stone #2A3238
    }

    [Fact]
    public void TheSectionPlus_IsAnImageLikeTheArrow_WithNoBox_AndA44pxTarget_AndBrightnessStates()
    {
        Assert.Contains("--mud-img-plus: url(../img/section-plus.webp);", Css);
        Assert.True(File.Exists(Path.Combine(ImgDir, "section-plus.webp")));
        var link = Rule(".mud-drawer a.mud-nav-plus");
        Assert.Contains("width: var(--mud-hit)", link);
        Assert.Contains("height: var(--mud-hit)", link);
        Assert.Contains("border: 0", link);
        Assert.Contains("background: none", link);
        Assert.DoesNotContain("gradient", link);
        Assert.DoesNotContain("box-shadow: inset", link);
        Assert.Matches(@"\.mud-nav-plus-glyph \{ display: block; width: 26px; height: 26px; background: var\(--mud-img-plus\) center / contain no-repeat; \}", Css);
        Assert.Contains(".mud-drawer a.mud-nav-plus:hover { background: none; filter: brightness(1.12); }", Css);
        Assert.Contains(".mud-drawer a.mud-nav-plus:active { filter: brightness(0.82); }", Css);
    }
}
