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
    /// <summary>"system" (Match System: <see cref="LightTheme"/> or <see cref="DarkTheme"/> by Windows' app mode) or one theme's id (<see cref="Themes"/>).</summary>
    public string Theme { get; set; } = "system";
    /// <summary>The theme for Windows' light app mode with Match System.</summary>
    public string LightTheme { get; set; } = "light";
    /// <summary>The theme for Windows' dark app mode with Match System.</summary>
    public string DarkTheme { get; set; } = "dark";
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
    /// <summary>Online lookup preferences, in the iPad's LookupSettings JSON (kept per device, as on the iPad).</summary>
    public string? OnlineLookup { get; set; }
    /// <summary>The weekly automatic backup (on by default, as on the iPad) and when it last ran.</summary>
    public bool AutomaticBackup { get; set; } = true;
    public DateTimeOffset? LastAutomaticBackup { get; set; }
    /// <summary>Every library added on this PC; the open one is <see cref="LibraryFolder"/>.</summary>
    public List<LibraryPlace> Libraries { get; set; } = [];

    /// <summary>What <see cref="LibraryFolder"/> holds while All Libraries is open (the iPad's LibraryEntry.allId).</summary>
    public const string AllLibrariesFolder = "*all-libraries*";

    public bool IsAllLibraries => LibraryFolder == AllLibrariesFolder;

    /// <summary>Libraries (by folder) left out of All Libraries, from its sidebar's Libraries section.</summary>
    public List<string> HiddenFromAll { get; set; } = [];

    /// <summary>Keeps <see cref="Libraries"/> holding the open library (none while All Libraries is open).</summary>
    public LibraryPlace? CurrentPlace()
    {
        if (LibraryFolder is null || IsAllLibraries) return null;
        var place = Libraries.FirstOrDefault(l => string.Equals(l.Folder, LibraryFolder, StringComparison.OrdinalIgnoreCase));
        if (place is null)
        {
            place = new LibraryPlace { Folder = LibraryFolder, Name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(LibraryFolder)) };
            Libraries.Add(place);
        }
        place.FolderName = LibraryFolderName;
        place.SourceKey = LibrarySourceKey;
        return place;
    }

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

/// <summary>A library on this PC: its comics folder, the name shown, and its match in the shared data.</summary>
public sealed class LibraryPlace
{
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "";
    public string? FolderName { get; set; }
    public string? SourceKey { get; set; }
    /// <summary>Set for network libraries: the key for the password in Credential Manager and the downloads folder.</summary>
    public string? Id { get; set; }
    /// <summary>A WebDAV, SMB, Komga or Kavita library's server; null for a folder on this PC.</summary>
    public Core.Remote.NetworkSource? Network { get; set; }

    /// <summary>Where a network library keeps the books it has downloaded.</summary>
    public static string DownloadsFolder(string id) => System.IO.Path.Combine(AppSettings.Directory, "Network Libraries", id);

    /// <summary>What Settings shows under the name: the folder, or the server.</summary>
    public string Detail => Network?.Description ?? Folder;
}
