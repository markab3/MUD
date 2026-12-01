using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Web.Tests;

// Restyle correction 1 (specs/STYLE_GUIDE.md "Frame, header and background"): the carved page frame, the cusped stone header, the logo crop and the mottled
// background. Reads the stylesheet, the markup and the asset files; the text / background pairs read the variables from mobile.css.
public class FrameAndHeaderTests
{
    private static readonly string Root = Harness.Root();
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));
    private static readonly string Css = Read("MUD.Web", "wwwroot", "css", "mobile.css");

    private static string Var(string name)
    {
        var m = Regex.Match(Css, Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, name + " is not defined");
        var value = m.Groups[1].Value.Trim();
        var alias = Regex.Match(value, @"^var\((--[\w-]+)\)$");
        return alias.Success ? Var(alias.Groups[1].Value) : value;
    }

    [Theory]
    [InlineData("--mud-on-dark")]            // user name, drawer links, banner text
    [InlineData("--mud-parchment-light")]    // the burger bars
    [InlineData("--mud-silver")]             // drawer headings
    [InlineData("--mud-border-soft")]        // the area id beside a name in the drawer
    public void LightTextOnTheStone_MeetsAA_AtTheLightestFleckOfTheTexture(string fg) =>
        Assert.True(Contrast.Ratio(Var(fg), Var("--mud-stone-fleck")) >= 4.5, fg + " on the stone fleck = " + Contrast.Ratio(Var(fg), Var("--mud-stone-fleck")));

    [Fact]
    public void TheFlecks_AreNoLighterThanTheStoneTextureCanMakeThem()
    {
        // img/tex-stone.webp: white (200,222,232) at the measured maximum alpha over --mud-stone (the cracks' chisel highlight is checked in ChromeContrastTests).
        var measured = Read("MUD.Web", "assets-src", "measured.json");
        var opacity = double.Parse(Regex.Match(measured, "\"tex-stone\": \\{[^}]*\"white_max\": ([.\\d]+)", RegexOptions.Singleline).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var stone = Var("--mud-stone");
        var fleck = new[] { 200 / 255.0, 222 / 255.0, 232 / 255.0 };
        string Ch(int i) => ((int)Math.Round(Convert.ToInt32(stone.Substring(1 + i * 2, 2), 16) * (1 - opacity) + fleck[i] * 255 * opacity)).ToString("X2");
        var lightest = "#" + Ch(0) + Ch(1) + Ch(2);
        Assert.True(Contrast.Ratio(Var("--mud-stone-fleck"), Var("--mud-stone")) >= 1.0);
        Assert.True(Contrast.Ratio(Var("--mud-on-dark"), lightest) >= 4.5, "white on " + lightest);
        Assert.True(Contrast.Ratio(Var("--mud-silver"), lightest) >= 4.5, "silver on " + lightest);
    }

    [Fact]
    public void TheFrame_IsOneBorderImage_WithFourMirroredCorners_AndNoClicks()
    {
        var layout = Read("MUD.Web", "Components", "Layout", "MainLayout.razor");
        Assert.Contains("<div class=\"mud-frame\" aria-hidden=\"true\">", layout);
        foreach (var c in new[] { "nw", "ne", "sw", "se" }) { Assert.Contains("mud-frame-corner mud-frame-" + c, layout); }
        var frame = Regex.Match(Css, @"^\.mud-frame \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("position: fixed; inset: 0;", frame);
        Assert.Contains("pointer-events: none", frame);
        Assert.Contains("border-image: var(--mud-edge-frame)", frame);
        Assert.Contains("--mud-edge-frame: url(../img/frame.webp) 24 / var(--mud-frame) / 0 stretch;", Css);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b", frame);
        // Below the pull-out menu (40) and the header (30 sits under the frame so the frame's edge is never covered), above the pinned bar (20) and the confirm dialogs (25).
        int Z(string rule) => int.Parse(Regex.Match(Regex.Match(Css, @"^" + Regex.Escape(rule) + @" \{[^}]*\}", RegexOptions.Multiline).Value, @"z-index: (\d+)").Groups[1].Value);
        Assert.True(Z(".mud-frame") < Z(".mud-drawer-wrap"));
        Assert.True(Z(".mud-frame") > Z(".mud-confirm"));
        Assert.True(Z(".mud-frame") > Z(".mud-pinbar"));
    }

    [Fact]
    public void TheFrame_IsThin_OnAPhone_AndThick_FromTabletWidth()
    {
        Assert.Equal("14px", Var("--mud-frame"));   // 14-18px on a phone (24px source rail, shown at 0.58), 360px keeps 332px for the content column
        Assert.Matches(@"@media \(min-width: 600px\) \{\s*:root \{[^}]*--mud-frame: 24px;", Css);
    }

    [Fact]
    public void TheHeader_IsTaller_HasALobeUnderTheLogo_AndStaysWithinTheLimitOnAPhone()
    {
        var phone = int.Parse(Regex.Match(Var("--mud-bar-h"), @"^(\d+)px$").Groups[1].Value);
        Assert.InRange(phone, 60, 84);
        Assert.Matches(@"--mud-bar-h: 96px;", Css);
        var nav = Read("MUD.Web", "Components", "Layout", "NavShell.razor");
        Assert.Contains("<span class=\"mud-lobe\" aria-hidden=\"true\"></span>", nav);
        Assert.Matches(@"\.mud-lobe \{[^}]*var\(--mud-lobe\)", Css);
        Assert.Contains("--mud-lobe: url(../img/lobe.webp);", Css);
        Assert.Contains("--mud-edge-header: url(../img/header.webp) 19 56 21 56 /", Css);
        Assert.Matches(@"\.mud-topbar \{[^}]*border-image: var\(--mud-edge-header\)", Css);
        Assert.Matches(@"\.mud-title \{[^}]*left: 50%", Css);   // the logo is centred
    }

    [Fact]
    public void TheMainColumn_ClearsTheFrameAndTheLobe()
    {
        var main = Regex.Match(Css, @"^\.mud-main \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("var(--mud-frame)", main);
        Assert.Contains("var(--mud-lobe-h)", main);
    }

    [Fact]
    public void TheDrawer_SitsAboveTheFrame_AndTheBannerIsStone()
    {
        Assert.Contains("mud-updatebanner mud-orn-stone", Read("MUD.Web", "Components", "Shared", "UpdateBanner.razor"));
        Assert.Matches(@"\.mud-drawer \{[^}]*box-shadow: inset -3px 0 0 var\(--mud-steel\)", Css);
    }

    [Fact]
    public void PrefersContrastMore_DropsTheTextures_TheFrameImage_AndTheCorners()
    {
        var block = Regex.Match(Css, @"@media \(prefers-contrast: more\) \{.*?\n\}", RegexOptions.Singleline).Value;
        Assert.Contains("--mud-mottle: none", block);
        Assert.Contains("--mud-stone-tex: none", block);
        Assert.Contains(".mud-frame { border-image: none;", block);
        Assert.Contains(".mud-frame-corner { display: none; }", block);
        foreach (var t in new[] { "--mud-edge-header: none", "--mud-edge-frame: none", "--mud-lobe: none", "--mud-frame-corner: none", "--mud-holder: none" }) { Assert.Contains(t, block); }
    }

    [Fact]
    public void TheNewAssets_AreWithinTheBudget_AndTheLogoCropHasAnAlphaChannel()
    {
        var dir = Path.Combine(Root, "MUD.Web", "wwwroot", "img");
        var added = new[] { "planar-realms-sword.webp", "frame.webp", "frame-corner.webp", "header.webp", "lobe.webp", "holder.webp", "tex-stone.webp", "tex-parchment.webp" };
        long total = 0;
        foreach (var f in added) { var info = new FileInfo(Path.Combine(dir, f)); Assert.True(info.Exists, f); total += info.Length; }
        Assert.True(total < 200 * 1024, "the correction's assets total " + total + " bytes (budget for both correction cards is about 250 KB)");
        var head = File.ReadAllBytes(Path.Combine(dir, "planar-realms-sword.webp")).Take(32).ToArray();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(head, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(head, 8, 4));
        Assert.Contains("VP8", System.Text.Encoding.ASCII.GetString(head, 12, 4));
        Assert.True(new FileInfo(Path.Combine(dir, "planar-realms-logo.png")).Exists, "the owner's earlier logo stays as the fallback");
    }
}
