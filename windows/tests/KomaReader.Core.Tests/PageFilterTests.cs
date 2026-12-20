using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class PageFilterTests
{
    static byte[] Pixel(byte r, byte g, byte b) => [b, g, r, 255];

    [Fact]
    public void DimKeepsBlackAndGreysWhitePaper()
    {
        var white = Pixel(255, 255, 255);
        PageFilter.Apply(white, "dim");
        Assert.InRange(white[0], 150, 162); // about 60% in sRGB
        var black = Pixel(0, 0, 0);
        PageFilter.Apply(black, "dim");
        Assert.Equal(0, black[2]);
    }

    [Fact]
    public void SepiaWarmsGreyAndKeepsBlack()
    {
        var grey = Pixel(128, 128, 128);
        PageFilter.Apply(grey, "sepia", keepColorPages: false);
        Assert.True(grey[2] > grey[1] && grey[1] > grey[0], "red > green > blue");
        var black = Pixel(0, 0, 0);
        PageFilter.Apply(black, "sepia", keepColorPages: false);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, black);
    }

    [Fact]
    public void InvertGivesDarkPaperLightInkAndKeepsHue()
    {
        var white = Pixel(255, 255, 255);
        PageFilter.Apply(white, "invert");
        Assert.Equal(0, white[2]);
        var black = Pixel(0, 0, 0);
        PageFilter.Apply(black, "invert");
        Assert.InRange(black[2], 212, 222); // 70% in linear light, not glaring white
        var red = Pixel(200, 40, 40);
        PageFilter.Apply(red, "invert");
        Assert.True(red[2] > red[1] && red[2] > red[0], "still red, not cyan");
    }

    [Fact]
    public void OffChangesNothing()
    {
        var px = Pixel(10, 20, 30);
        PageFilter.Apply(px, "off");
        Assert.Equal(Pixel(10, 20, 30), px);
    }

    [Fact]
    public void ColorPagesAreTold()
    {
        var grey = new byte[100 * 100 * 4];
        for (var i = 0; i < grey.Length; i += 4) { var v = (byte)(i / 4 % 256); grey[i] = grey[i + 1] = grey[i + 2] = v; grey[i + 3] = 255; }
        Assert.False(PageFilter.IsColor(grey));
        var colour = (byte[])grey.Clone();
        for (var i = 0; i < colour.Length; i += 4) { colour[i] = 40; colour[i + 1] = 60; colour[i + 2] = 200; }
        colour[0] = colour[1] = colour[2] = 255;
        Assert.True(PageFilter.IsColor(colour));
    }
}
