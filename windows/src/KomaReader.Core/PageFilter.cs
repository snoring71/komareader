namespace KomaReader.Core;

/// <summary>
/// The reader's image adjustments on a decoded page, ported from the iPad's PageFilter
/// (PageLook.swift), which runs them with Core Image on the GPU. Here they run on the CPU over
/// BGRA pixels, in the same order and in linear light like Core Image: Clean Up JPEG, Descreen,
/// Auto-Fix, brightness / contrast / saturation / black and white, gamma, sharpening, paper tone,
/// paper grain and the night modes. Black ink stays black in Sepia and Dim; Invert keeps colours.
/// </summary>
public static class PageFilter
{
    public static bool Changes(string nightMode) => nightMode is "sepia" or "dim" or "invert";

    static readonly float[] ToLinear = BuildToLinear();
    static readonly byte[] ToSrgbTable = BuildToSrgb();
    const int SrgbSteps = 4096;

    static float[] BuildToLinear()
    {
        var table = new float[256];
        for (var i = 0; i < 256; i++)
        {
            var c = i / 255.0;
            table[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
        }
        return table;
    }

    static byte[] BuildToSrgb()
    {
        var table = new byte[SrgbSteps + 1];
        for (var i = 0; i <= SrgbSteps; i++)
        {
            var l = i / (double)SrgbSteps;
            var c = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
            table[i] = (byte)Math.Clamp(Math.Round(c * 255), 0, 255);
        }
        return table;
    }

    static byte Srgb(float linear) => ToSrgbTable[(int)(Math.Clamp(linear, 0f, 1f) * SrgbSteps + 0.5f)];

    static float LinearToSrgb(float l)
    {
        l = Math.Clamp(l, 0f, 1f);
        return l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;
    }

    static float SrgbToLinear(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>Applies <paramref name="nightMode"/> (off, sepia, dim or invert) to BGRA pixels.</summary>
    public static void Apply(byte[] bgra, string nightMode, bool keepColorPages = true)
    {
        var count = bgra.Length / 4;
        if (!Changes(nightMode) || count == 0) return;
        Apply(bgra, count, 1, PageAdjustments.NightOnly(nightMode, keepColorPages));
    }

    /// <summary>
    /// Applies <paramref name="a"/> to a page's BGRA pixels in place. <paramref name="seed"/>
    /// (the page number) gives each page its own sheet of paper.
    /// </summary>
    public static void Apply(byte[] bgra, int width, int height, PageAdjustments a, int seed = 0)
    {
        if (!a.HasFilters || width <= 0 || height <= 0 || bgra.Length < width * height * 4) return;
        var n = width * height;
        // How big the art is, for filters that work on detail: from the page's height, so an
        // image holding two pages is not blurred and sharpened twice as hard.
        var detail = (float)Math.Clamp(height / 2400.0, 0.5, 3);

        var needsStats = a.AutoFix || (a.KeepColor && a.DrainsColor);
        var stats = needsStats ? Measure(bgra, n) : null;
        var spareColor = a.KeepColor && stats?.IsColor == true;

        var r = new float[n];
        var g = new float[n];
        var b = new float[n];
        Parallel.For(0, height, y =>
        {
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                b[i] = ToLinear[bgra[i * 4]];
                g[i] = ToLinear[bgra[i * 4 + 1]];
                r[i] = ToLinear[bgra[i * 4 + 2]];
            }
        });

        if (a.Cleanup >= 0.005) CleanUpJpeg(r, g, b, width, height, a.Cleanup, detail);
        if (a.Descreen >= 0.005) Descreen(r, g, b, width, height, a.Descreen, detail);
        if (a.AutoFix && stats is not null) AutoLevels(r, g, b, stats, keepTint: spareColor);

        double contrast = a.Contrast, saturation = a.Saturation, brightness = a.Brightness;
        if (a.Stock == "glossy" && a.Grain >= 0.005)
        {
            // Glossy paper: deeper blacks and richer colour.
            contrast += 0.12 * a.Grain;
            saturation += 0.15 * a.Grain;
        }
        var mono = a.Mono && !spareColor;
        if (Math.Abs(contrast) >= 0.005 || Math.Abs(saturation) >= 0.005 || Math.Abs(brightness) >= 0.005 || mono)
        {
            // 0.6× to 1.6×: the low end softens harsh scans, the high end deepens faded blacks.
            var k = (float)(1 + contrast * (contrast < 0 ? 0.4 : 0.6));
            var s = mono ? 0f : (float)Math.Max(0, 1 + saturation);
            var add = (float)(brightness * 0.25);
            ForEach(n, i =>
            {
                // Core Image's colour controls: saturation about the luma, then brightness, then contrast about mid-grey.
                var luma = 0.2125f * r[i] + 0.7154f * g[i] + 0.0721f * b[i];
                r[i] = ((luma + (r[i] - luma) * s + add) - 0.5f) * k + 0.5f;
                g[i] = ((luma + (g[i] - luma) * s + add) - 0.5f) * k + 0.5f;
                b[i] = ((luma + (b[i] - luma) * s + add) - 0.5f) * k + 0.5f;
            });
        }
        if (Math.Abs(a.Gamma) >= 0.005)
        {
            // Lighter midtones for a positive value; black and white stay where they are.
            var power = (float)Math.Pow(2, -a.Gamma * 0.8);
            ForEach(n, i =>
            {
                r[i] = MathF.Pow(Math.Max(0, r[i]), power);
                g[i] = MathF.Pow(Math.Max(0, g[i]), power);
                b[i] = MathF.Pow(Math.Max(0, b[i]), power);
            });
        }
        if (a.Sharpness >= 0.005) SharpenLuminance(r, g, b, width, height, (float)(a.Sharpness * 1.5), 1.6f * detail);
        if (a.Tint >= 0.005)
        {
            // Multiplies the page by a warm cream: white paper yellows, black ink stays black.
            var t = (float)a.Tint;
            Multiply(r, g, b, 1, 1 - 0.07f * t, 1 - 0.3f * t);
        }
        if (a.Grain >= 0.005) PaperGrain.Apply(r, g, b, width, height, a.Grain, seed, a.Stock);

        switch (a.Night)
        {
            case "sepia":
                if (!(a.KeepColor && spareColor)) Sepia(r, g, b);
                Multiply(r, g, b, 0.78f, 0.78f, 0.78f);
                break;
            case "dim":
                // White paper down to a soft grey (about 60% in sRGB); black ink stays black.
                Multiply(r, g, b, 0.33f, 0.33f, 0.33f);
                break;
            case "invert":
                InvertLightness(r, g, b);
                break;
        }

        Parallel.For(0, height, y =>
        {
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                bgra[i * 4] = Srgb(b[i]);
                bgra[i * 4 + 1] = Srgb(g[i]);
                bgra[i * 4 + 2] = Srgb(r[i]);
            }
        });
    }

    static void ForEach(int n, Action<int> body)
    {
        const int chunk = 65536;
        Parallel.For(0, (n + chunk - 1) / chunk, c =>
        {
            var end = Math.Min(n, (c + 1) * chunk);
            for (var i = c * chunk; i < end; i++) body(i);
        });
    }

    static void Multiply(float[] r, float[] g, float[] b, float mr, float mg, float mb, float bias = 0)
    {
        ForEach(r.Length, i =>
        {
            r[i] = r[i] * mr + bias;
            g[i] = g[i] * mg + bias;
            b[i] = b[i] * mb + bias;
        });
    }

    static void Sepia(float[] r, float[] g, float[] b)
    {
        const float amount = 0.9f, keep = 1 - amount;
        ForEach(r.Length, i =>
        {
            float rr = r[i], gg = g[i], bb = b[i];
            var sr = 0.393f * rr + 0.769f * gg + 0.189f * bb;
            var sg = 0.349f * rr + 0.686f * gg + 0.168f * bb;
            var sb = 0.272f * rr + 0.534f * gg + 0.131f * bb;
            r[i] = keep * rr + amount * sr;
            g[i] = keep * gg + amount * sg;
            b[i] = keep * bb + amount * sb;
        });
    }

    /// <summary>
    /// Inverts in sRGB, turns the hue back (a half turn about the grey axis), then lowers the
    /// result to 70% in linear light, so ink is not a glaring white.
    /// </summary>
    static void InvertLightness(float[] r, float[] g, float[] b)
    {
        ForEach(r.Length, i =>
        {
            float rr = LinearToSrgb(r[i]), gg = LinearToSrgb(g[i]), bb = LinearToSrgb(b[i]);
            var mean = (rr + gg + bb) / 3;
            // 1 - c inverted; a half turn about grey of x is 2·mean(x) - x.
            r[i] = SrgbToLinear(1 - 2 * mean + rr) * 0.7f;
            g[i] = SrgbToLinear(1 - 2 * mean + gg) * 0.7f;
            b[i] = SrgbToLinear(1 - 2 * mean + bb) * 0.7f;
        });
    }

    /// <summary>
    /// Auto-Fix: the paper becomes white (its cast removed, unless <paramref name="keepTint"/>)
    /// and the darkest ink black, held back where the measurement is unsure.
    /// </summary>
    static void AutoLevels(float[] r, float[] g, float[] b, PageStats stats, bool keepTint)
    {
        var paperLightness = 0.299 * stats.Paper.R + 0.587 * stats.Paper.G + 0.114 * stats.Paper.B;
        // A mostly dark page (a black splash): no reliable paper to set white from.
        var usePaper = paperLightness >= 0.5;
        var paper = usePaper ? stats.Paper : (R: 1.0, G: 1.0, B: 1.0);
        if (keepTint) paper = (paperLightness, paperLightness, paperLightness);
        if (!usePaper) paper = (1, 1, 1);
        // Never brighten a channel more than 1.6×.
        var pr = Math.Max(Linear(paper.R), 0.62);
        var pg = Math.Max(Linear(paper.G), 0.62);
        var pb = Math.Max(Linear(paper.B), 0.62);
        var blackPoint = Math.Min(Linear(stats.Black), Linear(0.32));
        var range = Math.Max(1 - blackPoint, 0.5);
        var bias = (float)(-blackPoint / range);
        float mr = (float)(1 / (pr * range)), mg = (float)(1 / (pg * range)), mb = (float)(1 / (pb * range));
        ForEach(r.Length, i =>
        {
            r[i] = Math.Clamp(r[i] * mr + bias, 0, 1);
            g[i] = Math.Clamp(g[i] * mg + bias, 0, 1);
            b[i] = Math.Clamp(b[i] * mb + bias, 0, 1);
        });
    }

    /// <summary>
    /// Clean Up JPEG: clears the light grey halo and specks JPEG leaves in the paper around lines
    /// and text, keeping the page's grey shading. The strong clean-up applies only where ink and
    /// plain paper are both close by; elsewhere only the faintest specks in the paper go.
    /// </summary>
    static void CleanUpJpeg(float[] r, float[] g, float[] b, int w, int h, double amount, float unit)
    {
        var a = (float)Math.Clamp(amount, 0, 1);
        var n = w * h;
        // In sRGB, as the iPad works it.
        var lightness = new float[n];
        ForEach(n, i =>
        {
            r[i] = LinearToSrgb(r[i]);
            g[i] = LinearToSrgb(g[i]);
            b[i] = LinearToSrgb(b[i]);
            lightness[i] = 0.299f * r[i] + 0.587f * g[i] + 0.114f * b[i];
        });
        var radius = (int)Math.Round(Math.Max(2, 3.5 * unit));
        var darkest = Morphology(lightness, w, h, radius, max: false);
        var lightest = Morphology(lightness, w, h, radius, max: true);
        var mask = new float[n];
        ForEach(n, i =>
        {
            var nearInk = Math.Clamp(-4 * darkest[i] + 2.2f, 0, 1);
            var nearPaper = Math.Clamp(12.5f * lightest[i] - 11, 0, 1);
            mask[i] = nearInk * nearPaper;
        });
        mask = Blur.Gaussian(mask, w, h, unit);
        float strongScale = 1 / ((1 - 0.25f * a) - 0.06f * a), strongBias = -0.06f * a * strongScale;
        var gentleScale = 1 / (1 - 0.06f * a);
        ForEach(n, i =>
        {
            var m = Math.Clamp(mask[i], 0, 1);
            float Mix(float c) => m * Math.Clamp(c * strongScale + strongBias, 0, 1) + (1 - m) * Math.Clamp(c * gentleScale, 0, 1);
            r[i] = SrgbToLinear(Mix(r[i]));
            g[i] = SrgbToLinear(Mix(g[i]));
            b[i] = SrgbToLinear(Mix(b[i]));
        });
    }

    /// <summary>The darkest (or lightest) value in a square around each pixel.</summary>
    static float[] Morphology(float[] src, int w, int h, int radius, bool max)
    {
        var tmp = new float[src.Length];
        var dst = new float[src.Length];
        Parallel.For(0, h, y =>
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                var v = src[row + x];
                for (int k = Math.Max(0, x - radius), end = Math.Min(w - 1, x + radius); k <= end; k++)
                    v = max ? Math.Max(v, src[row + k]) : Math.Min(v, src[row + k]);
                tmp[row + x] = v;
            }
        });
        Parallel.For(0, w, x =>
        {
            for (var y = 0; y < h; y++)
            {
                var v = tmp[y * w + x];
                for (int k = Math.Max(0, y - radius), end = Math.Min(h - 1, y + radius); k <= end; k++)
                    v = max ? Math.Max(v, tmp[k * w + x]) : Math.Min(v, tmp[k * w + x]);
                dst[y * w + x] = v;
            }
        });
        return dst;
    }

    /// <summary>
    /// Descreen: blurs away halftone dots and JPEG blocks, then brings the line art's edges back
    /// with a gentle unsharp mask, so lines stay crisp while flat areas smooth out.
    /// </summary>
    static void Descreen(float[] r, float[] g, float[] b, int w, int h, double amount, float unit)
    {
        var a = (float)Math.Clamp(amount, 0, 1);
        var sigma = unit * (0.3f + 0.9f * a);
        var intensity = 0.15f + 0.2f * a;
        foreach (var channel in new[] { r, g, b })
        {
            var smooth = Blur.Gaussian(channel, w, h, sigma);
            var soft = Blur.Gaussian(smooth, w, h, unit * 2);
            ForEach(channel.Length, i => channel[i] = smooth[i] + intensity * (smooth[i] - soft[i]));
        }
    }

    /// <summary>Sharpens detail in the lightness only, so colour edges don't fringe.</summary>
    static void SharpenLuminance(float[] r, float[] g, float[] b, int w, int h, float sharpness, float radius)
    {
        var n = w * h;
        var luma = new float[n];
        ForEach(n, i => luma[i] = 0.2125f * r[i] + 0.7154f * g[i] + 0.0721f * b[i]);
        var blurred = Blur.Gaussian(luma, w, h, radius);
        ForEach(n, i =>
        {
            var d = sharpness * (luma[i] - blurred[i]);
            r[i] += d;
            g[i] += d;
            b[i] += d;
        });
    }

    // MARK: Measuring pages

    /// <summary>What a quick look at a page finds: its paper colour (sRGB 0 to 1), how dark its ink is, and whether it is in colour.</summary>
    public sealed record PageStats((double R, double G, double B) Paper, double Black, bool IsColor);

    /// <summary>Measures a page from about 25,000 of its pixels.</summary>
    public static PageStats? Measure(byte[] bgra, int count)
    {
        if (count <= 0) return null;
        var step = Math.Max(1, (int)Math.Sqrt(count / 25600.0));
        var samples = new List<(float R, float G, float B, float L)>();
        for (var p = 0; p < count; p += step * step)
        {
            var i = p * 4;
            float b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            samples.Add((r, g, b, (0.299f * r + 0.587f * g + 0.114f * b) / 255));
        }
        var sorted = samples.Select(s => s.L).Order().ToList();
        double Percentile(double p) => sorted[Math.Min(sorted.Count - 1, Math.Max(0, (int)((sorted.Count - 1) * p)))];
        var white = Percentile(0.97);
        var black = Percentile(0.02);
        double pr = 0, pg = 0, pb = 0, n = 0;
        foreach (var s in samples.Where(s => s.L >= white * 0.97)) { pr += s.R; pg += s.G; pb += s.B; n++; }
        var paper = n > 0 ? (R: pr / n / 255, G: pg / n / 255, B: pb / n / 255) : (R: 1.0, G: 1.0, B: 1.0);
        var colourful = 0;
        foreach (var s in samples)
        {
            if (s.L <= 0.12 || s.L >= 0.92) continue;
            var r = s.R / 255 / Math.Max(paper.R, 0.3);
            var g = s.G / 255 / Math.Max(paper.G, 0.3);
            var b = s.B / 255 / Math.Max(paper.B, 0.3);
            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 0.16) colourful++;
        }
        return new PageStats(paper, black, colourful / (double)samples.Count > 0.04);
    }

    /// <summary>A colour page (as the iPad's PageStats.isColor): over 4% of mid-tone pixels away from grey once the paper's cast is taken out.</summary>
    public static bool IsColor(byte[] bgra) => Measure(bgra, bgra.Length / 4)?.IsColor ?? false;

    /// <summary>
    /// The page's content inside its plain margins, as fractions <c>[x, y, width, height]</c>
    /// (the iPad's ImageAnalysis.contentBounds): the margin colour is the corners' average, and
    /// a line counts as margin with up to 1% stray pixels. The whole page when less than half is left.
    /// </summary>
    public static double[] ContentBounds(byte[] bgra, int imageWidth, int imageHeight)
    {
        double[] whole = [0, 0, 1, 1];
        if (imageWidth <= 0 || imageHeight <= 0) return whole;
        const double longest = 320;
        var scale = Math.Min(1, longest / Math.Max(imageWidth, imageHeight));
        var width = Math.Max(8, (int)Math.Round(imageWidth * scale));
        var height = Math.Max(8, (int)Math.Round(imageHeight * scale));
        // A box-sampled small copy.
        var px = new int[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            int y0 = y * imageHeight / height, y1 = Math.Max(y0 + 1, (y + 1) * imageHeight / height);
            for (var x = 0; x < width; x++)
            {
                int x0 = x * imageWidth / width, x1 = Math.Max(x0 + 1, (x + 1) * imageWidth / width);
                long sr = 0, sg = 0, sb = 0, c = 0;
                for (var yy = y0; yy < y1; yy++)
                {
                    for (var xx = x0; xx < x1; xx++)
                    {
                        var i = (yy * imageWidth + xx) * 4;
                        sb += bgra[i]; sg += bgra[i + 1]; sr += bgra[i + 2]; c++;
                    }
                }
                var o = (y * width + x) * 3;
                px[o] = (int)(sr / c); px[o + 1] = (int)(sg / c); px[o + 2] = (int)(sb / c);
            }
        }
        (int R, int G, int B) Pixel(int x, int y) { var o = (y * width + x) * 3; return (px[o], px[o + 1], px[o + 2]); }
        var corners = new[] { Pixel(0, 0), Pixel(width - 1, 0), Pixel(0, height - 1), Pixel(width - 1, height - 1) };
        var reference = (R: corners.Sum(c => c.R) / 4, G: corners.Sum(c => c.G) / 4, B: corners.Sum(c => c.B) / 4);
        bool IsMargin((int R, int G, int B) p) => Math.Abs(p.R - reference.R) + Math.Abs(p.G - reference.G) + Math.Abs(p.B - reference.B) <= 60;
        bool RowIsMargin(int y)
        {
            var misses = 0;
            for (var x = 0; x < width; x++)
                if (!IsMargin(Pixel(x, y)) && ++misses > width / 100 + 1) return false;
            return true;
        }
        bool ColumnIsMargin(int x)
        {
            var misses = 0;
            for (var y = 0; y < height; y++)
                if (!IsMargin(Pixel(x, y)) && ++misses > height / 100 + 1) return false;
            return true;
        }
        int top = 0, bottom = height - 1, left = 0, right = width - 1;
        while (top < bottom && RowIsMargin(top)) top++;
        while (bottom > top && RowIsMargin(bottom)) bottom--;
        while (left < right && ColumnIsMargin(left)) left++;
        while (right > left && ColumnIsMargin(right)) right--;
        // Back off a pixel so the art's own edge is kept.
        top = Math.Max(0, top - 1); left = Math.Max(0, left - 1);
        bottom = Math.Min(height - 1, bottom + 1); right = Math.Min(width - 1, right + 1);
        double w = (right - left + 1) / (double)width, h = (bottom - top + 1) / (double)height;
        if (w < 0.5 || h < 0.5) return whole;
        return [left / (double)width, top / (double)height, w, h];
    }

    /// <summary>
    /// Auto Trim's crop for a page (the iPad's PageImageCache.trim): real margins only, never
    /// more than a fifth off any side; null when there is nothing to trim.
    /// </summary>
    public static double[]? AutoTrim(byte[] bgra, int width, int height)
    {
        var bounds = ContentBounds(bgra, width, height);
        var minX = Math.Min(bounds[0], 0.2);
        var minY = Math.Min(bounds[1], 0.2);
        var maxX = Math.Max(bounds[0] + bounds[2], 0.8);
        var maxY = Math.Max(bounds[1] + bounds[3], 0.8);
        if (maxX - minX > 0.995 && maxY - minY > 0.995) return null;
        return [minX, minY, maxX - minX, maxY - minY];
    }

    // MARK: Upscale Small Scans

    /// <summary>Pages whose long side is smaller than this are upscaled, as on the iPad.</summary>
    public const int SmallPage = 1800;

    /// <summary>
    /// Upscale Small Scans (#121): twice the pixels for a page under <see cref="SmallPage"/>, or
    /// null when it is big enough. The iPad uses MetalFX's spatial scaler (FSR-like: edge-aware
    /// resampling, then sharpening); here, Lanczos to twice the size and then contrast-adaptive
    /// sharpening, which crisps ink edges without ringing on flat paper.
    /// </summary>
    public static (byte[] Pixels, int Width, int Height)? Upscale(byte[] bgra, int width, int height)
    {
        if (Math.Max(width, height) >= SmallPage || width < 16 || height < 16) return null;
        var w = width * 2;
        var h = height * 2;
        var larger = Lanczos(bgra, width, height, w, h);
        return (AdaptiveSharpen(larger, w, h, 0.6), w, h);
    }

    /// <summary>
    /// Contrast-adaptive sharpening (AMD CAS, as FSR's RCAS pass): a cross-shaped sharpen whose
    /// strength drops where the neighbourhood already spans the full range, so edges get
    /// crisper but never overshoot. <paramref name="sharpness"/> 0 to 1.
    /// </summary>
    public static byte[] AdaptiveSharpen(byte[] bgra, int width, int height, double sharpness)
    {
        var result = new byte[bgra.Length];
        var peak = -1.0f / (float)(8 - 3 * Math.Clamp(sharpness, 0, 1));
        Parallel.For(0, height, y =>
        {
            var up = Math.Max(0, y - 1) * width;
            var down = Math.Min(height - 1, y + 1) * width;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var left = row + Math.Max(0, x - 1);
                var right = row + Math.Min(width - 1, x + 1);
                var i = (row + x) * 4;
                int a = (up + x) * 4, b = left * 4, d = right * 4, e = (down + x) * 4;
                // How much room there is, from the green channel (closest to brightness).
                int g0 = bgra[i + 1], ga = bgra[a + 1], gb = bgra[b + 1], gd = bgra[d + 1], ge = bgra[e + 1];
                var mn = Math.Min(g0, Math.Min(Math.Min(ga, gb), Math.Min(gd, ge)));
                var mx = Math.Max(g0, Math.Max(Math.Max(ga, gb), Math.Max(gd, ge)));
                var amp = mx == 0 ? 0 : MathF.Sqrt(Math.Clamp(Math.Min(mn, 255 - mx) / (float)mx, 0, 1));
                var wgt = amp * peak;
                var norm = 1 / (1 + 4 * wgt);
                for (var c = 0; c < 3; c++)
                {
                    var v = (bgra[i + c] + wgt * (bgra[a + c] + bgra[b + c] + bgra[d + c] + bgra[e + c])) * norm;
                    result[i + c] = (byte)Math.Clamp(v + 0.5f, 0, 255);
                }
                result[i + 3] = bgra[i + 3];
            }
        });
        return result;
    }

    // MARK: Sharper Scaling

    /// <summary>Resizes BGRA pixels with Lanczos (a = 3) resampling, the iPad's Sharper Scaling.</summary>
    public static byte[] Lanczos(byte[] bgra, int width, int height, int targetWidth, int targetHeight)
    {
        targetWidth = Math.Max(1, targetWidth);
        targetHeight = Math.Max(1, targetHeight);
        // Across, then down.
        var across = new float[targetWidth * height * 4];
        var xs = Weights(width, targetWidth);
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < targetWidth; x++)
            {
                var (start, weights) = xs[x];
                float b = 0, g = 0, r = 0, al = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = (y * width + start + k) * 4;
                    var wk = weights[k];
                    b += bgra[i] * wk; g += bgra[i + 1] * wk; r += bgra[i + 2] * wk; al += bgra[i + 3] * wk;
                }
                var o = (y * targetWidth + x) * 4;
                across[o] = b; across[o + 1] = g; across[o + 2] = r; across[o + 3] = al;
            }
        });
        var result = new byte[targetWidth * targetHeight * 4];
        var ys = Weights(height, targetHeight);
        Parallel.For(0, targetHeight, y =>
        {
            var (start, weights) = ys[y];
            for (var x = 0; x < targetWidth; x++)
            {
                float b = 0, g = 0, r = 0, al = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = ((start + k) * targetWidth + x) * 4;
                    var wk = weights[k];
                    b += across[i] * wk; g += across[i + 1] * wk; r += across[i + 2] * wk; al += across[i + 3] * wk;
                }
                var o = (y * targetWidth + x) * 4;
                result[o] = (byte)Math.Clamp(b + 0.5f, 0, 255);
                result[o + 1] = (byte)Math.Clamp(g + 0.5f, 0, 255);
                result[o + 2] = (byte)Math.Clamp(r + 0.5f, 0, 255);
                result[o + 3] = (byte)Math.Clamp(al + 0.5f, 0, 255);
            }
        });
        return result;
    }

    /// <summary>For each output position, the first source index and the normalised Lanczos weights from there.</summary>
    static (int Start, float[] Weights)[] Weights(int source, int target)
    {
        const double a = 3;
        var scale = (double)target / source;
        // Shrinking widens the kernel, so every source pixel counts.
        var support = scale < 1 ? a / scale : a;
        var stretch = scale < 1 ? scale : 1;
        var result = new (int, float[])[target];
        for (var i = 0; i < target; i++)
        {
            var center = (i + 0.5) / scale - 0.5;
            var start = Math.Max(0, (int)Math.Floor(center - support) + 1);
            var end = Math.Min(source - 1, (int)Math.Ceiling(center + support) - 1);
            if (end < start) end = start = Math.Clamp((int)Math.Round(center), 0, source - 1);
            var weights = new float[end - start + 1];
            double sum = 0;
            for (var k = start; k <= end; k++)
            {
                var v = Sinc((k - center) * stretch) * Sinc((k - center) * stretch / a);
                weights[k - start] = (float)v;
                sum += v;
            }
            if (Math.Abs(sum) < 1e-9) { Array.Fill(weights, 0f); weights[Math.Clamp((int)Math.Round(center) - start, 0, weights.Length - 1)] = 1; }
            else for (var k = 0; k < weights.Length; k++) weights[k] = (float)(weights[k] / sum);
            result[i] = (start, weights);
        }
        return result;
    }

    static double Sinc(double x) => Math.Abs(x) < 1e-8 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
}

/// <summary>Gaussian blur on one plane of floats, edges clamped.</summary>
static class Blur
{
    public static float[] Gaussian(float[] src, int w, int h, float sigma)
    {
        if (sigma < 0.2f) return (float[])src.Clone();
        var radius = (int)Math.Ceiling(sigma * 3);
        if (radius > 24)
        {
            // Wide blurs: three box blurs, which come close to a Gaussian.
            var size = BoxSizes(sigma);
            var a = src;
            foreach (var s in size) a = Box(a, w, h, (s - 1) / 2);
            return a;
        }
        var kernel = new float[radius * 2 + 1];
        float sum = 0;
        for (var i = -radius; i <= radius; i++) sum += kernel[i + radius] = MathF.Exp(-i * i / (2 * sigma * sigma));
        for (var i = 0; i < kernel.Length; i++) kernel[i] /= sum;

        var tmp = new float[src.Length];
        var dst = new float[src.Length];
        Parallel.For(0, h, y =>
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                float v = 0;
                for (var k = -radius; k <= radius; k++) v += src[row + Math.Clamp(x + k, 0, w - 1)] * kernel[k + radius];
                tmp[row + x] = v;
            }
        });
        Parallel.For(0, h, y =>
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                float v = 0;
                for (var k = -radius; k <= radius; k++) v += tmp[Math.Clamp(y + k, 0, h - 1) * w + x] * kernel[k + radius];
                dst[row + x] = v;
            }
        });
        return dst;
    }

    static int[] BoxSizes(float sigma)
    {
        const int n = 3;
        var ideal = Math.Sqrt(12 * sigma * sigma / n + 1);
        var wl = (int)Math.Floor(ideal);
        if (wl % 2 == 0) wl--;
        var wu = wl + 2;
        var m = (int)Math.Round((12 * sigma * sigma - n * wl * wl - 4 * n * wl - 3 * n) / (-4.0 * wl - 4));
        return Enumerable.Range(0, n).Select(i => i < m ? wl : wu).ToArray();
    }

    static float[] Box(float[] src, int w, int h, int r)
    {
        if (r < 1) return src;
        var tmp = new float[src.Length];
        var dst = new float[src.Length];
        var norm = 1f / (2 * r + 1);
        Parallel.For(0, h, y =>
        {
            var row = y * w;
            float acc = 0;
            for (var k = -r; k <= r; k++) acc += src[row + Math.Clamp(k, 0, w - 1)];
            for (var x = 0; x < w; x++)
            {
                tmp[row + x] = acc * norm;
                acc += src[row + Math.Min(w - 1, x + r + 1)] - src[row + Math.Max(0, x - r)];
            }
        });
        Parallel.For(0, w, x =>
        {
            float acc = 0;
            for (var k = -r; k <= r; k++) acc += tmp[Math.Clamp(k, 0, h - 1) * w + x];
            for (var y = 0; y < h; y++)
            {
                dst[y * w + x] = acc * norm;
                acc += tmp[Math.Min(h - 1, y + r + 1) * w + x] - tmp[Math.Max(0, y - r) * w + x];
            }
        });
        return dst;
    }
}

/// <summary>
/// Printed paper, made fresh for each page so it never repeats (the iPad's PaperGrain): fine
/// speckle from the paper's fibres, a softer mottle where the ink took unevenly, and a broad,
/// faint unevenness of tone. Each layer only darkens, so white paper turns a little grey and
/// uneven and black ink stays black. Each paper stock has its own layers and colour.
/// </summary>
static class PaperGrain
{
    readonly record struct Layer(double Scale, double Blur, double Gain, double Strength);

    static Layer[] Layers(string stock) => stock switch
    {
        // Coarse, cheap paper: heavier fibres and blotchy, uneven ink.
        "newsprint" => [new(1.4, 0.7, 1.8, 0.28), new(5, 2.4, 2.6, 0.24), new(60, 40, 3.0, 0.14)],
        // Fine book paper: faint fibres, barely any mottle.
        "cream" => [new(1, 0.5, 1.4, 0.10), new(120, 80, 2.4, 0.05)],
        // Coated magazine paper: almost no texture.
        "glossy" => [new(1, 0.5, 1.2, 0.04)],
        // Fibres, mottle and broad unevenness of tone.
        _ => [new(1, 0.55, 1.6, 0.22), new(3.5, 1.6, 2.4, 0.18), new(90, 60, 3.0, 0.10)],
    };

    public static void Apply(float[] r, float[] g, float[] b, int w, int h, double amount, int seed, string stock)
    {
        // Sizes are set for a page about as tall as the screen, and scale with the image.
        var unit = Math.Max(w, h) / 2400.0;
        var a = (float)Math.Clamp(amount, 0, 1);
        switch (stock)
        {
            case "newsprint":
            {
                // Grey-yellow, and the ink a little short of black.
                var lift = 0.012f * a;
                Tint(r, g, b, 1 - 0.14f * a - lift, 1 - 0.17f * a - lift, 1 - 0.30f * a - lift, lift);
                break;
            }
            case "cream":
                Tint(r, g, b, 1, 1 - 0.05f * a, 1 - 0.18f * a, 0);
                break;
        }
        var layers = Layers(stock);
        for (var index = 0; index < layers.Length; index++)
        {
            var layer = layers[index];
            var scale = Math.Max(1, layer.Scale * unit);
            // The noise is made on a coarse grid (one value per grain), blurred there, then
            // stretched over the page: the same as Core Image's scaled, blurred random image.
            var gw = (int)Math.Ceiling(w / scale) + 2;
            var gh = (int)Math.Ceiling(h / scale) + 2;
            var random = new Random(unchecked(seed * 7919 + index * 1013 + 17));
            var grid = new float[gw * gh];
            for (var i = 0; i < grid.Length; i++) grid[i] = (float)random.NextDouble();
            grid = Blur.Gaussian(grid, gw, gh, (float)(layer.Blur * unit / scale));
            var k = (float)(layer.Strength * a);
            var gain = (float)layer.Gain;
            var inv = (float)(1 / scale);
            Parallel.For(0, h, y =>
            {
                var gy = y * inv;
                var y0 = Math.Min(gh - 2, (int)gy);
                var fy = gy - y0;
                for (int x = 0, i = y * w; x < w; x++, i++)
                {
                    var gx = x * inv;
                    var x0 = Math.Min(gw - 2, (int)gx);
                    var fx = gx - x0;
                    var top = grid[y0 * gw + x0] * (1 - fx) + grid[y0 * gw + x0 + 1] * fx;
                    var bottom = grid[(y0 + 1) * gw + x0] * (1 - fx) + grid[(y0 + 1) * gw + x0 + 1] * fx;
                    var v = 0.5f + gain * (top * (1 - fy) + bottom * fy - 0.5f);
                    var m = Math.Clamp(1 - k * v, 1 - k, 1);
                    r[i] *= m;
                    g[i] *= m;
                    b[i] *= m;
                }
            });
        }
        if (stock == "glossy") Sheen(r, g, b, w, h, a);
    }

    static void Tint(float[] r, float[] g, float[] b, float mr, float mg, float mb, float lift)
    {
        for (var i = 0; i < r.Length; i++)
        {
            r[i] = r[i] * mr + lift;
            g[i] = g[i] * mg + lift;
            b[i] = b[i] * mb + lift;
        }
    }

    /// <summary>A soft diagonal sheen from the top left, as light catches coated paper.</summary>
    static void Sheen(float[] r, float[] g, float[] b, int w, int h, float amount)
    {
        // A smooth gradient from the top-left corner (10% white) to the middle (none), screened on.
        double dx = w / 2.0, dy = h / 2.0, length2 = dx * dx + dy * dy;
        Parallel.For(0, h, y =>
        {
            for (int x = 0, i = y * w; x < w; x++, i++)
            {
                var t = Math.Clamp((x * dx + y * dy) / length2, 0, 1);
                var smooth = t * t * (3 - 2 * t);
                var alpha = (float)(0.10 * amount * (1 - smooth));
                if (alpha <= 0) continue;
                r[i] = alpha + r[i] - alpha * r[i];
                g[i] = alpha + g[i] - alpha * g[i];
                b[i] = alpha + b[i] - alpha * b[i];
            }
        });
    }
}
