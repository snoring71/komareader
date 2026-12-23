using System.Text.Json.Nodes;
using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class PageLookTests
{
    static byte[] Page(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        return px;
    }

    static (byte R, byte G, byte B) At(byte[] px, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (px[i + 2], px[i + 1], px[i]);
    }

    [Fact]
    public void NoneChangesNothing()
    {
        var px = Page(8, 8, 120, 60, 30);
        var before = (byte[])px.Clone();
        PageFilter.Apply(px, 8, 8, PageAdjustments.None);
        Assert.Equal(before, px);
    }

    [Fact]
    public void BrightnessLightensAndContrastSpreads()
    {
        var px = Page(4, 4, 128, 128, 128);
        PageFilter.Apply(px, 4, 4, PageAdjustments.None with { Brightness = 0.5 });
        Assert.True(At(px, 4, 0, 0).R > 140);

        var dark = Page(4, 4, 60, 60, 60);
        PageFilter.Apply(dark, 4, 4, PageAdjustments.None with { Contrast = 1 });
        Assert.True(At(dark, 4, 0, 0).R < 60, "punchier: darks get darker");
    }

    [Fact]
    public void BlackAndWhiteDrainsColourUnlessKept()
    {
        // A page that is grey but for one coloured block is a colour page.
        var px = Page(40, 40, 200, 40, 40);
        PageFilter.Apply(px, 40, 40, PageAdjustments.None with { Mono = true, KeepColor = false });
        var (r, g, b) = At(px, 40, 5, 5);
        Assert.True(Math.Abs(r - g) <= 1 && Math.Abs(g - b) <= 1, "grey");

        var kept = Page(40, 40, 200, 40, 40);
        PageFilter.Apply(kept, 40, 40, PageAdjustments.None with { Mono = true, KeepColor = true });
        Assert.True(At(kept, 40, 5, 5).R > 150, "colour page kept its colour");
    }

    [Fact]
    public void AutoFixWhitensYellowedPaper()
    {
        var px = Page(60, 60, 238, 230, 208);
        for (var y = 20; y < 40; y++)
            for (var x = 20; x < 40; x++) { var i = (y * 60 + x) * 4; px[i] = px[i + 1] = px[i + 2] = 40; }
        PageFilter.Apply(px, 60, 60, PageAdjustments.None with { AutoFix = true, KeepColor = false });
        var (r, g, b) = At(px, 60, 2, 2);
        Assert.True(r > 245 && g > 245 && b > 240, $"paper {r},{g},{b}");
        Assert.True(At(px, 60, 30, 30).R < 20, "ink darker");
    }

    [Fact]
    public void PaperGrainOnlyDarkensAndDiffersByPage()
    {
        var a = Page(64, 64, 255, 255, 255);
        PageFilter.Apply(a, 64, 64, PageAdjustments.None with { Grain = 1 }, seed: 1);
        Assert.Contains(Enumerable.Range(0, 64 * 64).Select(i => a[i * 4 + 2]), v => v < 255);
        var b = Page(64, 64, 255, 255, 255);
        PageFilter.Apply(b, 64, 64, PageAdjustments.None with { Grain = 1 }, seed: 2);
        Assert.NotEqual(a, b);
        var again = Page(64, 64, 255, 255, 255);
        PageFilter.Apply(again, 64, 64, PageAdjustments.None with { Grain = 1 }, seed: 1);
        Assert.Equal(a, again);
        var black = Page(16, 16, 0, 0, 0);
        PageFilter.Apply(black, 16, 16, PageAdjustments.None with { Grain = 1 }, seed: 1);
        Assert.Equal(0, At(black, 16, 3, 3).R);
    }

    [Fact]
    public void CleanUpTurnsHaloNextToInkWhite()
    {
        const int w = 60, h = 60;
        var px = Page(w, h, 255, 255, 255);
        // A black line with a light grey halo beside it.
        for (var y = 0; y < h; y++)
        {
            for (var x = 28; x < 32; x++) { var i = (y * w + x) * 4; px[i] = px[i + 1] = px[i + 2] = 0; }
            var halo = (y * w + 33) * 4;
            px[halo] = px[halo + 1] = px[halo + 2] = 225;
        }
        PageFilter.Apply(px, w, h, PageAdjustments.None with { Cleanup = 1 });
        Assert.True(At(px, w, 33, 30).R > 245);
        Assert.Equal(0, At(px, w, 30, 30).R);
    }

    [Fact]
    public void FindsPlainMargins()
    {
        const int w = 200, h = 300;
        var px = Page(w, h, 255, 255, 255);
        for (var y = 30; y < 270; y++)
            for (var x = 20; x < 180; x++) { var i = (y * w + x) * 4; px[i] = px[i + 1] = px[i + 2] = (byte)((x * 7 + y * 3) % 200); }
        var bounds = PageFilter.ContentBounds(px, w, h);
        Assert.InRange(bounds[0], 0.08, 0.1);
        Assert.InRange(bounds[1], 0.09, 0.1);
        Assert.InRange(bounds[0] + bounds[2], 0.9, 0.92);
        var trim = PageFilter.AutoTrim(px, w, h);
        Assert.NotNull(trim);
        Assert.Null(PageFilter.AutoTrim(Page(50, 50, 10, 200, 30), 50, 50) is { } t && t[2] < 0.99 ? t : null);
    }

    [Fact]
    public void LanczosKeepsFlatColourAndSize()
    {
        var px = Page(40, 60, 90, 120, 200);
        var small = PageFilter.Lanczos(px, 40, 60, 17, 25);
        Assert.Equal(17 * 25 * 4, small.Length);
        Assert.Equal((90, 120, 200), ((int)At(small, 17, 8, 12).R, (int)At(small, 17, 8, 12).G, (int)At(small, 17, 8, 12).B));
        var large = PageFilter.Lanczos(px, 40, 60, 81, 119);
        Assert.Equal((byte)200, At(large, 81, 0, 0).B);
    }

    [Fact]
    public void UpscaleDoublesSmallPagesAndSharpensEdges()
    {
        Assert.Null(PageFilter.Upscale(Page(1800, 20, 255, 255, 255), 1800, 20));
        // Light grey paper with a darker grey bar down the middle (a soft scan's edge).
        var px = Page(40, 40, 180, 180, 180);
        for (var y = 0; y < 40; y++)
            for (var x = 18; x < 22; x++) { var i = (y * 40 + x) * 4; px[i] = px[i + 1] = px[i + 2] = 100; }
        var up = PageFilter.Upscale(px, 40, 40);
        Assert.NotNull(up);
        var (pixels, w, h) = up.Value;
        Assert.Equal((80, 80), (w, h));
        Assert.Equal(80 * 80 * 4, pixels.Length);
        // Flat paper is left alone.
        Assert.Equal(180, At(pixels, 80, 5, 40).G);
        // Across the edge the step is steeper than plain Lanczos makes it.
        var plain = PageFilter.Lanczos(px, 40, 40, 80, 80);
        int Step(byte[] p) => At(p, 80, 34, 40).G - At(p, 80, 37, 40).G;
        Assert.True(Step(pixels) > Step(plain), $"{Step(pixels)} vs {Step(plain)}");
    }

    [Fact]
    public void BookValuesWinOverDefaultsAndOnlyChangesAreWritten()
    {
        var defaults = new ReaderDefaults(JsonNode.Parse("""{"direction":"rtl","contrast":0.25,"nightMode":"dim","future":1}"""));
        Assert.Equal("rtl", defaults.Direction);
        Assert.Equal("double", defaults.LandscapeLayout);
        var look = PageLook.From(new ReaderOptions { Contrast = 0.5 }, defaults.Look);
        Assert.Equal(0.5, look.Contrast);
        Assert.Equal("dim", look.NightMode);
        Assert.True(look.KeepColorPages);

        var options = new ReaderOptions();
        (look with { Gamma = 0.3 }).WriteChanges(look, options);
        Assert.Equal(0.3, options.Gamma);
        Assert.Null(options.Contrast);

        var json = defaults.Adopt(new ReaderOptions { Fit = "width", Crop = new PageCrop() });
        Assert.Equal("width", json["fit"]!.GetValue<string>());
        Assert.Equal("rtl", json["direction"]!.GetValue<string>());
        Assert.Equal("single", json["portraitLayout"]!.GetValue<string>());
        Assert.Equal(1, json["future"]!.GetValue<int>());
        Assert.Null(json["crop"]);
    }

    [Fact]
    public void NightOnlyInDarkFollowsAppearance()
    {
        var look = new PageLook { NightMode = "invert", NightOnlyInDark = true };
        Assert.Equal("off", look.ActiveNightMode);
        Assert.Equal("invert", (look with { DarkAppearance = true }).ActiveNightMode);
        Assert.True(new PageLook { NightMode = "invert" }.Adjustments.Night == "invert");
        Assert.Equal("off", PageLook.From(new ReaderOptions { NightMode = "laser" }, new PageLook()).NightMode == "off" ? "off" : "x");
    }

    [Fact]
    public void NamedLooksRoundTripAsTheIPadWritesThem()
    {
        var ipad = JsonNode.Parse("""
            [{"id":"6F1D2C3B-0000-4000-8000-000000000001","name":"1980s tankobon",
              "options":{"contrast":0.3,"paperStock":"newsprint","paperGrain":0.5,"updatedAt":-63114076800,"newKey":true}}]
            """);
        var looks = NamedLook.Parse(ipad);
        Assert.Single(looks);
        var look = looks[0].Look(darkAppearance: false);
        Assert.Equal(0.3, look.Contrast);
        Assert.Equal("newsprint", look.PaperStock);

        var saved = NamedLook.Saving(looks, "1980S TANKOBON", look with { Contrast = 0.6 });
        Assert.Single(saved);
        Assert.Equal("1980s tankobon", saved[0].Name);
        Assert.Equal(0.6, saved[0].Options["contrast"]!.GetValue<double>());
        Assert.True(saved[0].Options["newKey"]!.GetValue<bool>());

        var added = NamedLook.Saving(saved, "Clean", new PageLook { Sharpness = 0.4 });
        Assert.Equal(2, added.Count);
        var json = NamedLook.ToJson(added);
        Assert.Equal(-63114076800, json[1]!["options"]!["updatedAt"]!.GetValue<double>());
        Assert.Equal(added[1].Id, json[1]!["id"]!.GetValue<string>());
    }
}

public class UpscaleOnlyTests
{
    [Fact]
    public void UpscaleAloneIsNotAFilter()
    {
        var upscale = default(PageAdjustments) with { Night = "off", Stock = "matte", Upscale = true };
        Assert.False(upscale.IsNone);
        Assert.False(upscale.HasFilters);
        Assert.True((upscale with { Contrast = 0.5 }).HasFilters);
        Assert.True((upscale with { Night = "dim" }).HasFilters);

        var pixels = Enumerable.Range(0, 20 * 20 * 4).Select(i => (byte)(i * 7)).ToArray();
        var before = (byte[])pixels.Clone();
        PageFilter.Apply(pixels, 20, 20, upscale);
        Assert.Equal(before, pixels);
    }

    [Fact]
    public void KeptSortKeysOrderLikeFreshOnes()
    {
        string[] names = ["Vol 10", "Vol 2", "カ", "か", "a b", "a", "Ａ", "", "é", "e"];
        var fresh = names.OrderBy(n => new NaturalSortKey(n)).ToList();
        Assert.Equal(fresh, names.Order(NaturalSortKey.Comparer).ToList());
        Assert.Same(NaturalSortKey.For("Vol 2"), NaturalSortKey.For("Vol 2"));
    }
}
