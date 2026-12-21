using System.Text.Json.Nodes;
using KomaReader.Core;

namespace KomaReader.App;

/// <summary>
/// The reader's settings, as the iPad's ReaderState resolves them: the book's own value, else
/// Book Defaults (settings.json › bookDefaults, shared with the iPad), else the built-in default.
/// Every change applies to this book at once and is saved as its own; Use as Defaults (under •••)
/// hands the book's settings on to every book.
/// </summary>
public sealed partial class ReaderWindow
{
    ReaderOptions? Own => book.Record?.ReaderOptions;

    JsonNode? defaultsSource;
    ReaderDefaults? defaultsCache;

    /// <summary>Book Defaults, read again whenever settings.json changed.</summary>
    ReaderDefaults Defaults
    {
        get
        {
            var json = library.SharedValue("bookDefaults", "readerDefaults");
            if (defaultsCache is null || !ReferenceEquals(json, defaultsSource))
            {
                defaultsSource = json;
                defaultsCache = new ReaderDefaults(json);
            }
            return defaultsCache;
        }
    }

    string Direction => Own?.Direction
        ?? (book.Record?.Online?.Values?.RightToLeft == true ? "rtl" : null)
        ?? (library.SharedValue("bookDefaults", "readerDefaults")?["direction"] is not null ? Defaults.Direction : null)
        ?? book.Record?.ReaderSettings?.Direction ?? Defaults.Direction;

    string Fit => Own?.Fit ?? Defaults.Fit;

    string Background => Own?.Background ?? Defaults.Background;

    double BindingShadow => Own?.BindingShadow ?? Defaults.BindingShadow;

    bool SplitDoublePages => Own?.SplitDoublePages ?? Defaults.SplitDoublePages;

    bool AutoTrim => Own?.AutoTrim ?? Defaults.AutoTrim;

    string PageTurn => Own?.PageTurn is "slide" or "fade" or "instant" ? Own.PageTurn : Defaults.PageTurn;

    bool PageEdges => Own?.PageEdges ?? Defaults.PageEdges;

    string PortraitLayout => Own?.PortraitLayout ?? Defaults.PortraitLayout;

    string LandscapeLayout => Own?.LandscapeLayout ?? Defaults.LandscapeLayout;

    static readonly Windows.UI.ViewManagement.UISettings uiSettings = new();
    static bool SystemDark => uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background).R < 128;

    /// <summary>The look the book is saved with (its own values over Book Defaults).</summary>
    PageLook SavedLook => PageLook.From(Own, Defaults.Look with { DarkAppearance = SystemDark });

    /// <summary>Slider values shown live but not saved yet (see <see cref="CommitLook"/>).</summary>
    PageLook? previewLook;

    /// <summary>How pages are drawn now.</summary>
    PageLook CurrentLook => previewLook ?? SavedLook;

    /// <summary>The Night Mode in effect now: "Only in Dark Mode" turns it off while Windows is light.</summary>
    string ActiveNightMode => CurrentLook.ActiveNightMode;

    PageCrop? Crop => Own?.Crop;

    bool Landscape => root.ActualWidth >= root.ActualHeight;

    string LayoutNow => Landscape ? LandscapeLayout : PortraitLayout;

    bool TwoPage => LayoutNow == "double";

    /// <summary>Whether the book sets anything of its own, crop aside ("This book has its own settings").</summary>
    bool HasOwnSettings => PageLook.HasAnySetting(Own, countCrop: false);

    /// <summary>Whether Reset to Defaults would change anything (a crop counts).</summary>
    bool CanReset => PageLook.HasAnySetting(Own, countCrop: true);

    /// <summary>Every setting as the reader uses it now (the iPad's resolvedOptions).</summary>
    ReaderOptions ResolvedOptions()
    {
        var resolved = new ReaderOptions
        {
            Direction = Direction,
            PortraitLayout = PortraitLayout,
            LandscapeLayout = LandscapeLayout,
            Fit = Fit,
            Background = Background,
            BindingShadow = BindingShadow,
            SplitDoublePages = SplitDoublePages,
            AutoTrim = AutoTrim,
            PageTurn = PageTurn,
            PageEdges = PageEdges,
        };
        SavedLook.WriteAll(resolved);
        return resolved;
    }

    /// <summary>Saves the previewed look as this book's own, for the values that changed.</summary>
    void CommitLook()
    {
        if (previewLook is not { } preview) return;
        var saved = SavedLook;
        previewLook = null;
        if (preview == saved) { Relayout(); return; }
        SetOption(o => preview.WriteChanges(saved, o));
    }

    /// <summary>Shows a look at once and saves it (for switches and choices).</summary>
    void SetLook(PageLook look)
    {
        previewLook = look;
        CommitLook();
    }

    /// <summary>Makes this book's settings the defaults for every book, and lets this one follow them. Its crop stays.</summary>
    void UseAsDefaults()
    {
        var resolved = ResolvedOptions();
        library.SetShared("bookDefaults", values => values["readerDefaults"] = Defaults.Adopt(resolved));
        SetOption(o =>
        {
            var crop = o.Crop;
            ClearAll(o);
            o.Crop = crop;
        });
        RefreshAll();
    }

    /// <summary>Every reader setting back to Book Defaults, crop included.</summary>
    void ResetToDefaults() => SetOption(ClearAll);

    static void ClearAll(ReaderOptions o)
    {
        o.Direction = null;
        o.PortraitLayout = null;
        o.LandscapeLayout = null;
        o.Fit = null;
        o.Background = null;
        o.BindingShadow = null;
        o.SplitDoublePages = null;
        o.AutoTrim = null;
        o.PageTurn = null;
        o.PageEdges = null;
        o.Crop = null;
        PageLook.Clear(o);
    }

    /// <summary>The saved looks (shared with the iPad).</summary>
    List<NamedLook> NamedLooks => NamedLook.Parse(library.SharedValue("bookDefaults", "namedLooks"));

    void SaveNamedLooks(List<NamedLook> looks) =>
        library.SetShared("bookDefaults", values => values["namedLooks"] = NamedLook.ToJson(looks));

    /// <summary>Lays every open book out again (after Book Defaults changed here).</summary>
    public static void RefreshAll()
    {
        foreach (var window in Open.Values.ToList())
        {
            if (window.laidOutWith != window.LayoutKey) window.Relayout();
            else window.UpdateBar();
        }
    }

    public static string FitTitle(string fit) => fit switch
    {
        "width" => "Fit Width",
        "height" => "Fit Height",
        _ => "Fit Screen",
    };

    public static string DirectionTitle(string direction) => direction == "rtl" ? "Right to Left (Manga)" : "Left to Right";

    public static string LayoutTitle(string layout) => layout == "double" ? "Two Pages" : "Single Page";

    public static string PageTurnTitle(string turn) => turn switch
    {
        "fade" => "Fade",
        "instant" => "Instant",
        _ => "Slide",
    };

    /// <summary>The binding shadow strengths the iPad offers (BindingShadowStrength).</summary>
    public static readonly (double Value, string Title)[] ShadowStrengths = [(0, "Off"), (0.35, "Light"), (0.6, "Medium"), (0.9, "Strong")];

    public static double NearestShadow(double value) => ShadowStrengths.MinBy(s => Math.Abs(s.Value - value)).Value;

    public static string BackgroundTitle(string background) => background switch
    {
        "black" => "Black",
        "gray" => "Gray",
        "white" => "White",
        "dynamic" => "Match Page",
        _ => "Custom Color",
    };
}
