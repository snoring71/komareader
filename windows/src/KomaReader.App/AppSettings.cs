using System.Text.Json;

namespace KomaReader.App;

/// <summary>
/// Settings that belong to this PC only, in %LOCALAPPDATA%\KomaReader\settings.json: where the
/// data folder and the comics folder are, appearance theme, cover size and sort order. Settings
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
    /// <summary>Series hidden from Up Next (lower-cased name) and when; kept on this PC, as on the iPad.</summary>
    public Dictionary<string, DateTimeOffset> UpNextHidden { get; set; } = [];
    /// <summary>The iPad's sort names: "title", "author", "releaseYear", "recentlyAdded", "recentlyRead", "dateFinished", "fileSize", "pageCount", "rating".</summary>
    public string SortOrder { get; set; } = "title";
    /// <summary>Series, authors, publishers, folders and lists pinned to the sidebar ("series:ARIA", "folder:Manga"), kept on this PC as on the iPad.</summary>
    public List<string> Pinned { get; set; } = [];
    /// <summary>Recent searches, newest first (up to 50), as the iPad keeps them.</summary>
    public List<string> SearchHistory { get; set; } = [];
    /// <summary>The Series, Authors, Publishers and Folders views' own sorts: "title", "recentlyAdded" or "recentlyRead".</summary>
    public Dictionary<string, string> GroupSort { get; set; } = [];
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
