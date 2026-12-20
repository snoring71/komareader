namespace KomaReader.Core;

/// <summary>
/// Night Mode on a decoded page, the same as the iPad's (PageLook.swift): Sepia tones the page
/// and lowers it to 78% (colour pages keep their colour when "keep colour pages" is on), Dim
/// takes white paper down to a soft grey, and Invert gives dark paper and light ink with the
/// colours kept. Black ink stays black in Sepia and Dim. Works on BGRA pixels in place.
/// </summary>
public static class PageFilter
{
    public static bool Changes(string nightMode) => nightMode is "sepia" or "dim" or "invert";

    static readonly float[] ToLinear = BuildToLinear();
    static readonly byte[] ToSrgb = BuildToSrgb();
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

    static byte Srgb(float linear) => ToSrgb[(int)(Math.Clamp(linear, 0f, 1f) * SrgbSteps + 0.5f)];

    /// <summary>Applies <paramref name="nightMode"/> (off, sepia, dim or invert) to BGRA pixels.</summary>
    public static void Apply(byte[] bgra, string nightMode, bool keepColorPages = true)
    {
        switch (nightMode)
        {
            case "sepia":
                Sepia(bgra, toned: !(keepColorPages && IsColor(bgra)));
                break;
            case "dim":
                Multiply(bgra, 0.33f);
                break;
            case "invert":
                Invert(bgra);
                break;
        }
    }

    static void Multiply(byte[] px, float factor)
    {
        // A lookup per channel value: multiplying in linear light, as Core Image does.
        var table = new byte[256];
        for (var i = 0; i < 256; i++) table[i] = Srgb(ToLinear[i] * factor);
        for (var i = 0; i + 3 < px.Length; i += 4)
        {
            px[i] = table[px[i]];
            px[i + 1] = table[px[i + 1]];
            px[i + 2] = table[px[i + 2]];
        }
    }

    static void Sepia(byte[] px, bool toned)
    {
        if (!toned) { Multiply(px, 0.78f); return; }
        const float amount = 0.9f, keep = 1 - amount, dim = 0.78f;
        for (var i = 0; i + 3 < px.Length; i += 4)
        {
            var b = ToLinear[px[i]];
            var g = ToLinear[px[i + 1]];
            var r = ToLinear[px[i + 2]];
            var sr = 0.393f * r + 0.769f * g + 0.189f * b;
            var sg = 0.349f * r + 0.686f * g + 0.168f * b;
            var sb = 0.272f * r + 0.534f * g + 0.131f * b;
            px[i + 2] = Srgb((keep * r + amount * sr) * dim);
            px[i + 1] = Srgb((keep * g + amount * sg) * dim);
            px[i] = Srgb((keep * b + amount * sb) * dim);
        }
    }

    /// <summary>
    /// Inverts in sRGB, turns the hue back (a half turn about the grey axis), then lowers the
    /// result to 70% in linear light, so ink is not a glaring white.
    /// </summary>
    static void Invert(byte[] px)
    {
        for (var i = 0; i + 3 < px.Length; i += 4)
        {
            float b = px[i] / 255f, g = px[i + 1] / 255f, r = px[i + 2] / 255f;
            var mean = (r + g + b) / 3;
            // 1 - c inverted; a half turn about grey of x is 2·mean(x) - x.
            px[i + 2] = Dimmed(1 - 2 * mean + r);
            px[i + 1] = Dimmed(1 - 2 * mean + g);
            px[i] = Dimmed(1 - 2 * mean + b);
        }
    }

    static byte Dimmed(float srgb)
    {
        var index = (int)(Math.Clamp(srgb, 0f, 1f) * 255 + 0.5f);
        return Srgb(ToLinear[index] * 0.7f);
    }

    /// <summary>A colour page (as the iPad's PageStats.isColor): over 4% of mid-tone pixels away from grey once the paper's cast is taken out.</summary>
    public static bool IsColor(byte[] bgra)
    {
        var count = bgra.Length / 4;
        if (count == 0) return false;
        var step = Math.Max(1, (int)Math.Sqrt(count / 25600.0));
        var samples = new List<(float R, float G, float B, float L)>();
        for (var p = 0; p < count; p += step * step)
        {
            var i = p * 4;
            float b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            samples.Add((r, g, b, (0.299f * r + 0.587f * g + 0.114f * b) / 255));
        }
        var sorted = samples.Select(s => s.L).Order().ToList();
        var white = sorted[Math.Min(sorted.Count - 1, (int)((sorted.Count - 1) * 0.97))];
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
        return colourful / (double)samples.Count > 0.04;
    }
}
