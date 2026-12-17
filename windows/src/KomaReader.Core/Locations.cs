using System.Text;

namespace KomaReader.Core;

/// <summary>
/// Finds the app's shared data folder in iCloud Drive without a fixed name. iCloud for Windows
/// shows an app's iCloud folder under its container id (for example
/// <c>iCloudDrive\iCloud~com~zach~comicreader</c>) where iPadOS and Finder show its display name
/// ("Comic Reader"), and either may change, so the folder is recognised by what is in it.
/// </summary>
public static class DataRootLocator
{
    /// <summary>The usual iCloud Drive folder: <c>%USERPROFILE%\iCloudDrive</c>.</summary>
    public static string? DefaultICloudDrive()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) return null;
        var path = Path.Combine(home, "iCloudDrive");
        return Directory.Exists(path) ? path : null;
    }

    /// <summary>
    /// Data folders under <paramref name="iCloudDrive"/>, best first: folders (or their
    /// <c>Documents</c>) holding the format's <c>SCHEMA.md</c> or a <c>Libraries</c> folder with a
    /// <c>library.json</c> in it. A folder whose name mentions "comicreader" comes first.
    /// </summary>
    public static List<string> Candidates(string iCloudDrive)
    {
        var found = new List<string>();
        if (!Directory.Exists(iCloudDrive)) return found;
        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(iCloudDrive).ToList(); }
        catch (IOException) { return found; }
        catch (UnauthorizedAccessException) { return found; }
        foreach (var child in children)
        {
            foreach (var dir in new[] { child, Path.Combine(child, "Documents") })
            {
                if (IsDataRoot(dir)) { found.Add(dir); break; }
            }
        }
        return found.OrderBy(d => d.Contains("comicreader", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True for a folder that holds this app's data.</summary>
    public static bool IsDataRoot(string dir)
    {
        try
        {
            var schema = Path.Combine(dir, "SCHEMA.md");
            if (File.Exists(schema))
            {
                using var reader = new StreamReader(schema);
                if (reader.ReadLine()?.StartsWith("# Comic Reader data format", StringComparison.Ordinal) == true) return true;
            }
            var libraries = Path.Combine(dir, "Libraries");
            return Directory.Exists(libraries)
                && Directory.EnumerateDirectories(libraries).Any(l => File.Exists(Path.Combine(l, "library.json")));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}

/// <summary>
/// Matches a comics folder picked on this PC to a library another device already made. The
/// iPad names a library after the folder it picked, but the same folder can have another name
/// here: an app's iCloud folder picked on the iPad is its <c>Documents</c> folder, which iCloud
/// for Windows shows as <c>iCloud~com~…</c>. So libraries are matched by their books: the one
/// whose records' paths exist in the picked folder.
/// </summary>
public static class LibraryMatcher
{
    public sealed record Candidate(LibraryInfo Info, string Root, int Checked, int Found)
    {
        public double Score => Checked == 0 ? 0 : (double)Found / Checked;
    }

    /// <summary>
    /// Every library in <paramref name="dataRoot"/> that is a picked folder (no source key), with
    /// how many of up to <paramref name="sample"/> of its books exist under
    /// <paramref name="folder"/>. Best match first.
    /// </summary>
    public static List<Candidate> Rank(string dataRoot, string folder, int sample = 100)
    {
        var result = new List<Candidate>();
        var libraries = Path.Combine(dataRoot, "Libraries");
        if (!Directory.Exists(libraries)) return result;
        foreach (var dir in Directory.EnumerateDirectories(libraries))
        {
            if (RecordStore.ReadBytes(Path.Combine(dir, "library.json")) is not { } data
                || LibraryInfo.Parse(data) is not { } info || info.SourceKey is not null) continue;
            var books = Path.Combine(dir, "books");
            if (!Directory.Exists(books)) { result.Add(new Candidate(info, dir, 0, 0)); continue; }
            // Read a sample, several at a time: each record still in iCloud only waits for its download.
            var files = Directory.EnumerateFiles(books, "*.json").Take(sample).ToList();
            int checkedCount = 0, found = 0;
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 16 }, file =>
            {
                if (RecordStore.ReadBytes(file) is not { } bytes || BookRecord.Parse(bytes) is not { } record || record.IsRemoved) return;
                Interlocked.Increment(ref checkedCount);
                if (FileExists(folder, record.File.Path)) Interlocked.Increment(ref found);
            });
            result.Add(new Candidate(info, dir, checkedCount, found));
        }
        return result.OrderByDescending(c => c.Score).ThenByDescending(c => c.Found).ToList();
    }

    /// <summary>
    /// The library to use for <paramref name="folder"/>: one with the folder's own name, or else
    /// the one most of whose books are in the folder (at least half of those checked). Null
    /// means a new library, named after the folder.
    /// </summary>
    public static LibraryInfo? Match(string dataRoot, string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var ranked = Rank(dataRoot, folder);
        var byName = ranked.FirstOrDefault(c => c.Info.FolderName == name.Normalize(NormalizationForm.FormC) || c.Info.FolderName == name);
        if (byName is not null && (byName.Checked == 0 || byName.Score >= 0.5)) return byName.Info;
        var best = ranked.FirstOrDefault();
        return best is { Checked: > 0, Score: >= 0.5 } ? best.Info : byName?.Info;
    }

    static bool FileExists(string folder, string relativePath)
    {
        var path = Path.Combine([folder, .. relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
        if (File.Exists(path) || Directory.Exists(path)) return true;
        // Names written on a Mac may be in another Unicode form than this PC's.
        var nfc = path.Normalize(NormalizationForm.FormC);
        var nfd = path.Normalize(NormalizationForm.FormD);
        return File.Exists(nfc) || File.Exists(nfd) || Directory.Exists(nfc) || Directory.Exists(nfd);
    }
}
