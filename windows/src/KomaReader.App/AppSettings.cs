using System.Text.Json;

namespace KomaReader.App;

/// <summary>
/// Settings that belong to this PC only, in %LOCALAPPDATA%\KomaReader\settings.json: where the
/// data folder and the comics folder are, appearance theme, and grid preferences. Settings
/// shared with other devices live in the data folder's settings.json instead.
/// </summary>
public sealed class AppSettings
{
    public string? DataRoot { get; set; }
    public string? LibraryFolder { get; set; }
    /// <summary>The library's name in the shared data (the iPad's folder name), once matched.</summary>
    public string? LibraryFolderName { get; set; }
    public string? LibrarySourceKey { get; set; }
    public double GridScale { get; set; } = 1;
    /// <summary>"system", "light", "charcoal", or "dark".</summary>
    public string Theme { get; set; } = "system";
    public bool ShowTitles { get; set; } = true;
    public bool ShowCoverInfo { get; set; }
    /// <summary>Optional local override for cover shadow strength (0 = off, 1 = strongest); null follows synced settings.</summary>
    public double? CoverShadow { get; set; }
    /// <summary>Optional local override: "around", "below", "belowRight", or "belowLeft".</summary>
    public string? CoverShadowDirection { get; set; }
    /// <summary>Optional local override: "comic" or "manga".</summary>
    public string? CoverShape { get; set; }
    /// <summary>Optional local override for rounded cover corners.</summary>
    public bool? RoundedCorners { get; set; }
    /// <summary>"title", "recentlyRead", "recentlyAdded", "fileSize", "pageCount", "rating".</summary>
    public string SortOrder { get; set; } = "title";
    public bool? SortAscending { get; set; }

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KomaReader");

    static string FilePath => Path.Combine(Directory, "settings.json");

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        Core.AtomicFile.Write(FilePath, JsonSerializer.SerializeToUtf8Bytes(this, Options));
    }
}
