using Microsoft.UI.Xaml;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// A color theme. The same themes, ids and colors as the iPad and iPhone app
/// (App/Theme/AppTheme.swift): Light and Black (the system look there), Charcoal, and theme
/// families after popular editor themes. The accent goes where the app used a black or white
/// fill: switches that are on, the selected choice, primary buttons, the Resume pill, the
/// selected sidebar row and the stats charts. In Light, Black and Charcoal it is the text color.
/// </summary>
public sealed record ThemeDef(
    string Id, string Name, bool Dark,
    Color Background, Color Grouped, Color Surface,
    Color Text, Color Secondary, Color Accent, Color OnAccent);

public static class Themes
{
    static Color Hex(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static readonly ThemeDef Light = new("light", "Light", false,
        Hex(0xFFFFFF), Hex(0xF2F2F7), Hex(0xF7F7F9), Hex(0x000000), Hex(0x86868B), Hex(0x000000), Hex(0xFFFFFF));

    public static readonly ThemeDef Black = new("dark", "Black", true,
        Hex(0x000000), Hex(0x000000), Hex(0x1C1C1E), Hex(0xFFFFFF), Hex(0x98989F), Hex(0xFFFFFF), Hex(0x000000));

    public static readonly ThemeDef Charcoal = new("charcoal", "Charcoal", true,
        Hex(0x191919), Hex(0x191919), Hex(0x252525), Hex(0xE8E8E6), Hex(0x9B9A97), Hex(0xE8E8E6), Hex(0x191919));

    public static readonly IReadOnlyList<ThemeDef> LightThemes = new List<ThemeDef>
    {
        Light,
        new("paper", "Paper", false, Hex(0xF6F0E3), Hex(0xECE4D2), Hex(0xFBF7EE), Hex(0x3B3127), Hex(0x86786A), Hex(0xA65A35), Hex(0xFFF8EE)),
        new("sakura-light", "Sakura Light", false, Hex(0xFCF8F8), Hex(0xF6EDEE), Hex(0xFFFDFD), Hex(0x2A2224), Hex(0x8E7F82), Hex(0xE88A90), Hex(0xFFFFFF)),
        new("solarized-light", "Solarized Light", false, Hex(0xFDF6E3), Hex(0xEEE8D5), Hex(0xFFFBF0), Hex(0x073642), Hex(0x657B83), Hex(0x268BD2), Hex(0xFDF6E3)),
        new("latte", "Catppuccin Latte", false, Hex(0xEFF1F5), Hex(0xE6E9EF), Hex(0xF7F8FA), Hex(0x4C4F69), Hex(0x7C7F93), Hex(0x8839EF), Hex(0xEFF1F5)),
        new("rose-pine-dawn", "Rosé Pine Dawn", false, Hex(0xFAF4ED), Hex(0xF2E9E1), Hex(0xFFFAF3), Hex(0x575279), Hex(0x797593), Hex(0xB4637A), Hex(0xFFFAF3)),
        new("nord-light", "Nord Light", false, Hex(0xECEFF4), Hex(0xE2E6EE), Hex(0xF5F7FA), Hex(0x2E3440), Hex(0x5E6779), Hex(0x5E81AC), Hex(0xF5F7FA)),
    };

    public static readonly IReadOnlyList<ThemeDef> DarkThemes = new List<ThemeDef>
    {
        Black,
        Charcoal,
        new("sakura-dark", "Sakura Dark", true, Hex(0x1E191B), Hex(0x181416), Hex(0x2B2427), Hex(0xF3E6E9), Hex(0xB09FA4), Hex(0xF2A7B4), Hex(0x1E191B)),
        new("dracula", "Dracula", true, Hex(0x282A36), Hex(0x21222C), Hex(0x343746), Hex(0xF8F8F2), Hex(0xA4A9C6), Hex(0xBD93F9), Hex(0x282A36)),
        new("nord", "Nord", true, Hex(0x2E3440), Hex(0x292E39), Hex(0x3B4252), Hex(0xECEFF4), Hex(0xA3ACBD), Hex(0x88C0D0), Hex(0x2E3440)),
        new("solarized-dark", "Solarized Dark", true, Hex(0x002B36), Hex(0x00232C), Hex(0x073642), Hex(0xEEE8D5), Hex(0x93A1A1), Hex(0x2AA198), Hex(0x002B36)),
        new("mocha", "Catppuccin Mocha", true, Hex(0x1E1E2E), Hex(0x181825), Hex(0x313244), Hex(0xCDD6F4), Hex(0xA6ADC8), Hex(0xF5C2E7), Hex(0x1E1E2E)),
        new("gruvbox", "Gruvbox", true, Hex(0x282828), Hex(0x1D2021), Hex(0x3C3836), Hex(0xEBDBB2), Hex(0xA89984), Hex(0xFABD2F), Hex(0x282828)),
        new("rose-pine", "Rosé Pine", true, Hex(0x191724), Hex(0x14121E), Hex(0x26233A), Hex(0xE0DEF4), Hex(0x908CAA), Hex(0xEBBCBA), Hex(0x191724)),
    };

    public static IEnumerable<ThemeDef> All => LightThemes.Concat(DarkThemes);

    public static ThemeDef? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>The light theme picked for Match System (Light if unset or not a light theme).</summary>
    public static ThemeDef LightPick(AppSettings settings) =>
        Find(settings.LightTheme) is { Dark: false } t ? t : Light;

    /// <summary>The dark theme picked for Match System (Black if unset or not a dark theme).</summary>
    public static ThemeDef DarkPick(AppSettings settings) =>
        Find(settings.DarkTheme) is { Dark: true } t ? t : Black;

    public static bool MatchesSystem(AppSettings settings) => settings.Theme == "system" || Find(settings.Theme) is null;

    /// <summary>
    /// The theme to show: the one theme, or with Match System the light or dark pick by the
    /// element's actual theme (which follows Windows' app mode while RequestedTheme is Default).
    /// </summary>
    public static ThemeDef Current(AppSettings settings, FrameworkElement element)
    {
        if (!MatchesSystem(settings)) return Find(settings.Theme)!;
        return element.ActualTheme == ElementTheme.Dark ? DarkPick(settings) : LightPick(settings);
    }

    /// <summary>The XAML theme for system controls (menus, text boxes): Default follows Windows.</summary>
    public static ElementTheme Requested(AppSettings settings) =>
        MatchesSystem(settings) ? ElementTheme.Default : Find(settings.Theme)!.Dark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>Picks a theme: the one theme, or with Match System on, the light or dark pick.</summary>
    public static void Pick(AppSettings settings, ThemeDef theme)
    {
        if (theme.Dark) settings.DarkTheme = theme.Id; else settings.LightTheme = theme.Id;
        if (!MatchesSystem(settings)) settings.Theme = theme.Id;
    }

    /// <summary>Turns Match System on or off; off keeps the theme showing now.</summary>
    public static void SetMatchSystem(AppSettings settings, bool on, ThemeDef showing)
    {
        if (on) settings.Theme = "system";
        else if (MatchesSystem(settings)) settings.Theme = showing.Id;
    }

    /// <summary>A short description, as on the Settings row.</summary>
    public static string Summary(AppSettings settings) =>
        MatchesSystem(settings) ? $"System ({LightPick(settings).Name}, {DarkPick(settings).Name})" : Find(settings.Theme)!.Name;
}
