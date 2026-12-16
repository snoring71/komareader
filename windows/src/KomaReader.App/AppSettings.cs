using System.Text.Json;

namespace KomaReader.App;

/// <summary>
/// Settings that belong to this PC only, in %LOCALAPPDATA%\KomaReader\settings.json: where the
/// data folder and the comics folder are, and window sizes. Settings shared with other devices
/// live in the data folder's settings.json instead.
/// </summary>
public sealed class AppSettings
{
    public string? DataRoot { get; set; }
    public string? LibraryFolder { get; set; }
    /// <summary>The library's name in the shared data (the iPad's folder name), once matched.</summary>
    public string? LibraryFolderName { get; set; }
    public string? LibrarySourceKey { get; set; }
    public double GridScale { get; set; } = 1;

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
