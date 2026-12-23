using System.Globalization;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// How the reader draws pages: levels, colour, sharpness, night modes and a printed-paper look,
/// as the iPad's PageLook (PageLook.swift). Every value at its default leaves the page as it is.
/// </summary>
public sealed record PageLook
{
    /// <summary>-1 (flatter) to 1 (punchier).</summary>
    public double Contrast { get; init; }
    /// <summary>0 to 1.</summary>
    public double Sharpness { get; init; }
    /// <summary>A paper texture over the page, 0 to 1.</summary>
    public double PaperGrain { get; init; }
    /// <summary>A warm paper colour, 0 to 1.</summary>
    public double PaperTint { get; init; }
    /// <summary>-1 (darker) to 1 (lighter).</summary>
    public double Brightness { get; init; }
    /// <summary>Midtones, -1 (darker) to 1 (lighter).</summary>
    public double Gamma { get; init; }
    /// <summary>-1 (grey) to 1 (stronger colour).</summary>
    public double Saturation { get; init; }
    public bool BlackAndWhite { get; init; }
    public bool AutoFix { get; init; }
    /// <summary>off, sepia, dim or invert.</summary>
    public string NightMode { get; init; } = "off";
    public bool NightOnlyInDark { get; init; }
    public double Descreen { get; init; }
    public double JpegCleanup { get; init; }
    public bool SharperScaling { get; init; }
    public bool KeepColorPages { get; init; } = true;
    /// <summary>plain, newsprint, cream or glossy.</summary>
    public string PaperStock { get; init; } = "plain";
    public bool Upscale { get; init; }
    /// <summary>Whether Windows is in dark mode now, for <see cref="NightOnlyInDark"/>. Not saved.</summary>
    public bool DarkAppearance { get; init; }

    public static readonly string[] NightModes = ["off", "sepia", "dim", "invert"];
    public static readonly string[] PaperStocks = ["plain", "newsprint", "cream", "glossy"];

    /// <summary>The night mode in effect now.</summary>
    public string ActiveNightMode => NightOnlyInDark && !DarkAppearance ? "off" : NightMode;

    /// <summary>Everything that is baked into the page image when it is decoded.</summary>
    public PageAdjustments Adjustments => new(Contrast, Sharpness, PaperTint, PaperGrain, Brightness, Gamma, Saturation,
        BlackAndWhite, AutoFix, ActiveNightMode, Descreen, JpegCleanup, KeepColorPages, PaperStock, Upscale);

    public bool IsNone => Adjustments.IsNone && !SharperScaling;

    /// <summary>The look <paramref name="options"/> sets, falling back on <paramref name="baseLook"/> for anything it leaves out.</summary>
    public static PageLook From(ReaderOptions? options, PageLook baseLook) => options is null ? baseLook : baseLook with
    {
        Contrast = options.Contrast ?? baseLook.Contrast,
        Sharpness = options.Sharpness ?? baseLook.Sharpness,
        PaperGrain = options.PaperGrain ?? baseLook.PaperGrain,
        PaperTint = options.PaperTint ?? baseLook.PaperTint,
        Brightness = options.Brightness ?? baseLook.Brightness,
        Gamma = options.Gamma ?? baseLook.Gamma,
        Saturation = options.Saturation ?? baseLook.Saturation,
        BlackAndWhite = options.BlackAndWhite ?? baseLook.BlackAndWhite,
        AutoFix = options.AutoFix ?? baseLook.AutoFix,
        NightMode = Known(options.NightMode, NightModes) ?? baseLook.NightMode,
        NightOnlyInDark = options.NightOnlyInDark ?? baseLook.NightOnlyInDark,
        Descreen = options.Descreen ?? baseLook.Descreen,
        JpegCleanup = options.JpegCleanup ?? baseLook.JpegCleanup,
        SharperScaling = options.SharperScaling ?? baseLook.SharperScaling,
        KeepColorPages = options.KeepColorPages ?? baseLook.KeepColorPages,
        PaperStock = Known(options.PaperStock, PaperStocks) ?? baseLook.PaperStock,
        Upscale = options.Upscale ?? baseLook.Upscale,
    };

    /// <summary>A value from a newer version reads as the first (off, plain), as on the iPad.</summary>
    static string? Known(string? value, string[] known) => value is null ? null : known.Contains(value) ? value : known[0];

    /// <summary>Writes into <paramref name="options"/> the values that differ from <paramref name="saved"/>.</summary>
    public void WriteChanges(PageLook saved, ReaderOptions options)
    {
        if (Contrast != saved.Contrast) options.Contrast = Contrast;
        if (Sharpness != saved.Sharpness) options.Sharpness = Sharpness;
        if (PaperGrain != saved.PaperGrain) options.PaperGrain = PaperGrain;
        if (PaperTint != saved.PaperTint) options.PaperTint = PaperTint;
        if (Brightness != saved.Brightness) options.Brightness = Brightness;
        if (Gamma != saved.Gamma) options.Gamma = Gamma;
        if (Saturation != saved.Saturation) options.Saturation = Saturation;
        if (BlackAndWhite != saved.BlackAndWhite) options.BlackAndWhite = BlackAndWhite;
        if (AutoFix != saved.AutoFix) options.AutoFix = AutoFix;
        if (NightMode != saved.NightMode) options.NightMode = NightMode;
        if (NightOnlyInDark != saved.NightOnlyInDark) options.NightOnlyInDark = NightOnlyInDark;
        if (Descreen != saved.Descreen) options.Descreen = Descreen;
        if (JpegCleanup != saved.JpegCleanup) options.JpegCleanup = JpegCleanup;
        if (SharperScaling != saved.SharperScaling) options.SharperScaling = SharperScaling;
        if (KeepColorPages != saved.KeepColorPages) options.KeepColorPages = KeepColorPages;
        if (PaperStock != saved.PaperStock) options.PaperStock = PaperStock;
        if (Upscale != saved.Upscale) options.Upscale = Upscale;
    }

    /// <summary>Every image setting, set or not, as a book saves them (for named looks and Use as Defaults).</summary>
    public void WriteAll(ReaderOptions options)
    {
        options.Contrast = Contrast;
        options.Sharpness = Sharpness;
        options.PaperGrain = PaperGrain;
        options.PaperTint = PaperTint;
        options.Brightness = Brightness;
        options.Gamma = Gamma;
        options.Saturation = Saturation;
        options.BlackAndWhite = BlackAndWhite;
        options.AutoFix = AutoFix;
        options.NightMode = NightMode;
        options.NightOnlyInDark = NightOnlyInDark;
        options.Descreen = Descreen;
        options.JpegCleanup = JpegCleanup;
        options.SharperScaling = SharperScaling;
        options.KeepColorPages = KeepColorPages;
        options.PaperStock = PaperStock;
        options.Upscale = Upscale;
    }

    /// <summary>Clears every image setting from <paramref name="options"/>, so the book follows the defaults for them.</summary>
    public static void Clear(ReaderOptions options)
    {
        options.Contrast = null;
        options.Sharpness = null;
        options.PaperGrain = null;
        options.PaperTint = null;
        options.Brightness = null;
        options.Gamma = null;
        options.Saturation = null;
        options.BlackAndWhite = null;
        options.AutoFix = null;
        options.NightMode = null;
        options.NightOnlyInDark = null;
        options.Descreen = null;
        options.JpegCleanup = null;
        options.SharperScaling = null;
        options.KeepColorPages = null;
        options.PaperStock = null;
        options.Upscale = null;
    }

    /// <summary>Whether a book's own options set anything at all (crop aside), like the iPad's ReaderOptions.isEmpty.</summary>
    public static bool HasAnySetting(ReaderOptions? o, bool countCrop) => o is not null && (
        o.Direction is not null || o.PortraitLayout is not null || o.LandscapeLayout is not null || o.Fit is not null
        || o.Background is not null || o.BindingShadow is not null || o.SplitDoublePages is not null
        || (countCrop && o.Crop is not null)
        || o.Contrast is not null || o.Sharpness is not null || o.PaperGrain is not null || o.PaperTint is not null
        || o.Brightness is not null || o.Gamma is not null || o.Saturation is not null || o.BlackAndWhite is not null
        || o.AutoFix is not null || o.NightMode is not null || o.NightOnlyInDark is not null || o.Descreen is not null
        || o.JpegCleanup is not null || o.SharperScaling is not null || o.KeepColorPages is not null
        || o.PaperStock is not null || o.Upscale is not null || o.AutoTrim is not null || o.PageTurn is not null
        || o.PageEdges is not null);

    public static string NightTitle(string mode) => mode switch
    {
        "sepia" => "Sepia",
        "dim" => "Dim",
        "invert" => "Invert",
        _ => "Off",
    };

    public static string PaperTitle(string stock) => stock switch
    {
        "newsprint" => "Newsprint",
        "cream" => "Cream",
        "glossy" => "Glossy",
        _ => "Plain",
    };

    public static string PaperNote(string stock) => stock switch
    {
        "newsprint" => "Newsprint: grey-yellow, coarse paper with uneven ink. Paper Grain sets how strong it is.",
        "cream" => "Cream: warm, fine book paper. Paper Grain sets how strong it is.",
        "glossy" => "Glossy: bright coated paper with rich colour and a soft sheen. Paper Grain sets how strong it is.",
        _ => "Paper Grain lays a scanned-paper texture over pages; Paper Tone warms white paper.",
    };
}

/// <summary>The filters applied to a decoded page image (the iPad's PageAdjustments).</summary>
public readonly record struct PageAdjustments(
    double Contrast, double Sharpness, double Tint, double Grain, double Brightness, double Gamma, double Saturation,
    bool Mono, bool AutoFix, string Night, double Descreen, double Cleanup, bool KeepColor, string Stock, bool Upscale)
{
    public bool IsNone =>
        Math.Abs(Contrast) < 0.005 && Sharpness < 0.005 && Tint < 0.005 && Grain < 0.005
        && Math.Abs(Brightness) < 0.005 && Math.Abs(Gamma) < 0.005 && Math.Abs(Saturation) < 0.005
        && !Mono && !AutoFix && Night == "off" && Descreen < 0.005 && Cleanup < 0.005 && !Upscale;

    /// <summary>Whether any filter changes the pixels. <see cref="Upscale"/> is not one: it runs on its own, before them.</summary>
    public bool HasFilters => !(this with { Upscale = false }).IsNone;

    /// <summary>A fix that drains colour, which colour pages are spared when <see cref="KeepColor"/> is on.</summary>
    public bool DrainsColor => Mono || AutoFix || Night == "sepia";

    /// <summary>Identifies the result in the page cache (to two decimals, as the sliders step).</summary>
    public string Key => string.Format(CultureInfo.InvariantCulture,
        "{0:0.00}|{1:0.00}|{2:0.00}|{3:0.00}|{4:0.00}|{5:0.00}|{6:0.00}|{7:0.00}|{8:0.00}|{9}{10}{11}{12}|{13}|{14}",
        Contrast, Sharpness, Tint, Grain, Brightness, Gamma, Saturation, Descreen, Cleanup,
        Mono ? 1 : 0, AutoFix ? 1 : 0, KeepColor ? 1 : 0, Upscale ? 1 : 0, Night, Stock);

    public static readonly PageAdjustments None = new(0, 0, 0, 0, 0, 0, 0, false, false, "off", 0, 0, true, "plain", false);

    /// <summary>Only a night mode (for the old two-argument filter).</summary>
    public static PageAdjustments NightOnly(string night, bool keepColor) => None with { Night = night, KeepColor = keepColor };
}

/// <summary>
/// The reader settings every book starts with (Settings › Book Defaults), as the iPad keeps them
/// in settings.json › bookDefaults › readerDefaults (ReaderDefaults.swift's Stored). Values left
/// out read as the iPad's built-in defaults.
/// </summary>
public sealed class ReaderDefaults
{
    readonly JsonObject values;

    public ReaderDefaults(JsonNode? readerDefaults)
    {
        values = readerDefaults is JsonObject obj ? (JsonObject)obj.DeepClone() : new JsonObject();
    }

    string? Text(string key) => values[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    double? Number(string key) => values[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    bool? Flag(string key) => values[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public string Direction => Text("direction") is "rtl" ? "rtl" : "ltr";
    public string PortraitLayout => Text("portraitLayout") is "double" ? "double" : "single";
    public string LandscapeLayout => Text("landscapeLayout") is "single" ? "single" : "double";
    public string Fit => Text("fit") is "width" or "height" ? Text("fit")! : "screen";
    public string Background => Text("background") ?? "black";
    public double BindingShadow => Number("bindingShadow") ?? 0;
    public bool SplitDoublePages => Flag("splitDoublePages") ?? false;
    public bool AutoTrim => Flag("autoTrim") ?? false;
    public string PageTurn => Text("pageTurn") is "fade" or "instant" ? Text("pageTurn")! : "slide";
    public bool PageEdges => Flag("pageEdges") ?? false;

    /// <summary>How pages are drawn for a book that sets nothing itself.</summary>
    public PageLook Look => new()
    {
        Contrast = Number("contrast") ?? 0,
        Sharpness = Number("sharpness") ?? 0,
        PaperGrain = Number("paperGrain") ?? 0,
        PaperTint = Number("paperTint") ?? 0,
        Brightness = Number("brightness") ?? 0,
        Gamma = Number("gamma") ?? 0,
        Saturation = Number("saturation") ?? 0,
        BlackAndWhite = Flag("blackAndWhite") ?? false,
        AutoFix = Flag("autoFix") ?? false,
        NightMode = Text("nightMode") is { } night && PageLook.NightModes.Contains(night) ? night : "off",
        NightOnlyInDark = Flag("nightOnlyInDark") ?? false,
        Descreen = Number("descreen") ?? 0,
        JpegCleanup = Number("jpegCleanup") ?? 0,
        SharperScaling = Flag("sharperScaling") ?? false,
        KeepColorPages = Flag("keepColorPages") ?? true,
        PaperStock = Text("paperStock") is { } stock && PageLook.PaperStocks.Contains(stock) ? stock : "plain",
        Upscale = Flag("upscale") ?? false,
    };

    /// <summary>
    /// Every default, written out in full (the iPad needs direction, layouts, fit, background,
    /// binding shadow and split to read the set), with unknown keys kept.
    /// </summary>
    public JsonObject ToJson()
    {
        var look = Look;
        var json = (JsonObject)values.DeepClone();
        json["direction"] = Direction;
        json["portraitLayout"] = PortraitLayout;
        json["landscapeLayout"] = LandscapeLayout;
        json["fit"] = Fit;
        json["background"] = Background;
        json["bindingShadow"] = BindingShadow;
        json["splitDoublePages"] = SplitDoublePages;
        json["contrast"] = look.Contrast;
        json["sharpness"] = look.Sharpness;
        json["paperGrain"] = look.PaperGrain;
        json["paperTint"] = look.PaperTint;
        json["brightness"] = look.Brightness;
        json["gamma"] = look.Gamma;
        json["saturation"] = look.Saturation;
        json["blackAndWhite"] = look.BlackAndWhite;
        json["autoFix"] = look.AutoFix;
        json["nightMode"] = look.NightMode;
        json["nightOnlyInDark"] = look.NightOnlyInDark;
        json["descreen"] = look.Descreen;
        json["jpegCleanup"] = look.JpegCleanup;
        json["sharperScaling"] = look.SharperScaling;
        json["keepColorPages"] = look.KeepColorPages;
        json["paperStock"] = look.PaperStock;
        json["upscale"] = look.Upscale;
        json["autoTrim"] = AutoTrim;
        json["pageTurn"] = PageTurn;
        json["pageEdges"] = PageEdges;
        return json;
    }

    /// <summary>
    /// The defaults with every value <paramref name="options"/> sets taken in (the iPad's
    /// ReaderDefaults.adopt). Crop is left out: margins belong to one book.
    /// </summary>
    public JsonObject Adopt(ReaderOptions options)
    {
        var json = ToJson();
        void Put(string key, JsonNode? value) { if (value is not null) json[key] = value; }
        Put("direction", options.Direction);
        Put("portraitLayout", options.PortraitLayout);
        Put("landscapeLayout", options.LandscapeLayout);
        Put("fit", options.Fit);
        Put("background", options.Background);
        Put("bindingShadow", options.BindingShadow);
        Put("splitDoublePages", options.SplitDoublePages);
        Put("contrast", options.Contrast);
        Put("sharpness", options.Sharpness);
        Put("paperGrain", options.PaperGrain);
        Put("paperTint", options.PaperTint);
        Put("brightness", options.Brightness);
        Put("gamma", options.Gamma);
        Put("saturation", options.Saturation);
        Put("blackAndWhite", options.BlackAndWhite);
        Put("autoFix", options.AutoFix);
        Put("nightMode", options.NightMode);
        Put("nightOnlyInDark", options.NightOnlyInDark);
        Put("descreen", options.Descreen);
        Put("jpegCleanup", options.JpegCleanup);
        Put("sharperScaling", options.SharperScaling);
        Put("keepColorPages", options.KeepColorPages);
        Put("paperStock", options.PaperStock);
        Put("upscale", options.Upscale);
        Put("autoTrim", options.AutoTrim);
        Put("pageTurn", options.PageTurn);
        Put("pageEdges", options.PageEdges);
        return json;
    }

    /// <summary>The defaults with one value changed (Settings › Book Defaults).</summary>
    public JsonObject With(string key, JsonNode? value)
    {
        var json = ToJson();
        json[key] = value;
        return json;
    }
}

/// <summary>
/// A named set of image adjustments, such as "1980s tankobon" (the iPad's NamedLook), kept in
/// settings.json › bookDefaults › namedLooks. Its options are kept as JSON so keys a newer
/// version adds survive; the iPad writes their <c>updatedAt</c> as a number.
/// </summary>
public sealed class NamedLook
{
    /// <summary>The iPad's Date.distantPast, in seconds from 2001 (how its JSONEncoder writes dates).</summary>
    const double DistantPast = -63114076800;

    public string Id { get; init; } = Guid.NewGuid().ToString().ToUpperInvariant();
    public string Name { get; set; } = "";
    public JsonObject Options { get; set; } = new();

    /// <summary>The look the named look sets, over the plain page.</summary>
    public PageLook Look(bool darkAppearance)
    {
        var o = Options;
        string? Text(string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        double? Number(string key) => o[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        bool? Flag(string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        var options = new ReaderOptions
        {
            Contrast = Number("contrast"),
            Sharpness = Number("sharpness"),
            PaperGrain = Number("paperGrain"),
            PaperTint = Number("paperTint"),
            Brightness = Number("brightness"),
            Gamma = Number("gamma"),
            Saturation = Number("saturation"),
            BlackAndWhite = Flag("blackAndWhite"),
            AutoFix = Flag("autoFix"),
            NightMode = Text("nightMode"),
            NightOnlyInDark = Flag("nightOnlyInDark"),
            Descreen = Number("descreen"),
            JpegCleanup = Number("jpegCleanup"),
            SharperScaling = Flag("sharperScaling"),
            KeepColorPages = Flag("keepColorPages"),
            PaperStock = Text("paperStock"),
            Upscale = Flag("upscale"),
        };
        return PageLook.From(options, new PageLook { DarkAppearance = darkAppearance });
    }

    /// <summary>The options JSON for <paramref name="look"/>: every image value, as the iPad's PageLook.options.</summary>
    public static JsonObject OptionsFor(PageLook look, JsonObject? keep = null)
    {
        var json = keep is null ? new JsonObject() : (JsonObject)keep.DeepClone();
        json["contrast"] = look.Contrast;
        json["sharpness"] = look.Sharpness;
        json["paperGrain"] = look.PaperGrain;
        json["paperTint"] = look.PaperTint;
        json["brightness"] = look.Brightness;
        json["gamma"] = look.Gamma;
        json["saturation"] = look.Saturation;
        json["blackAndWhite"] = look.BlackAndWhite;
        json["autoFix"] = look.AutoFix;
        json["nightMode"] = look.NightMode;
        json["nightOnlyInDark"] = look.NightOnlyInDark;
        json["descreen"] = look.Descreen;
        json["jpegCleanup"] = look.JpegCleanup;
        json["sharperScaling"] = look.SharperScaling;
        json["keepColorPages"] = look.KeepColorPages;
        json["paperStock"] = look.PaperStock;
        json["upscale"] = look.Upscale;
        if (json["updatedAt"] is null) json["updatedAt"] = DistantPast;
        return json;
    }

    public static List<NamedLook> Parse(JsonNode? node)
    {
        var list = new List<NamedLook>();
        if (node is not JsonArray array) return list;
        foreach (var item in array)
        {
            if (item is not JsonObject obj) continue;
            var id = obj["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var s) ? s : null;
            var name = obj["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var n) ? n : null;
            if (id is null || name is null) continue;
            list.Add(new NamedLook { Id = id, Name = name, Options = obj["options"] as JsonObject is { } o ? (JsonObject)o.DeepClone() : new JsonObject() });
        }
        return list;
    }

    public static JsonArray ToJson(IEnumerable<NamedLook> looks) =>
        new(looks.Select(l => (JsonNode)new JsonObject
        {
            ["id"] = l.Id,
            ["name"] = l.Name,
            ["options"] = l.Options.DeepClone(),
        }).ToArray());

    /// <summary>Saves <paramref name="look"/> under <paramref name="name"/>; the same name again (any case) replaces that look.</summary>
    public static List<NamedLook> Saving(List<NamedLook> looks, string name, PageLook look)
    {
        var list = looks.ToList();
        var index = list.FindIndex(l => string.Equals(l.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0) list[index] = new NamedLook { Id = list[index].Id, Name = list[index].Name, Options = OptionsFor(look, list[index].Options) };
        else list.Add(new NamedLook { Name = name, Options = OptionsFor(look) });
        return list;
    }
}
