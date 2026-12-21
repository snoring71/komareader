using System.Text;

namespace KomaReader.Core;

public enum BookFormat { Zip, Rar, SevenZip, Tar, Pdf, Folder }

/// <summary>A book found in the library folder.</summary>
public sealed record ScannedBook(string FullPath, string RelativePath, BookFormat Format, long? Size, DateTimeOffset? Modified)
{
    /// <summary>The file name without its extension, as the library shows it until it has data.</summary>
    public string Title
    {
        get
        {
            // From the library path, not the file on this PC: a network library's copy may have
            // a name made safe for Windows.
            var name = RelativePath.Length == 0 ? System.IO.Path.GetFileName(FullPath) : RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
            return Format == BookFormat.Folder ? name : System.IO.Path.GetFileNameWithoutExtension(name);
        }
    }

    /// <summary>The folder the book is in, relative to the library ("" at the top).</summary>
    public string Folder
    {
        get
        {
            var i = RelativePath.LastIndexOf('/');
            return i < 0 ? "" : RelativePath[..i];
        }
    }
}

/// <summary>Finds the books in a library folder, the same way the iPad app does.</summary>
public static class LibraryScanner
{
    public static readonly HashSet<string> ImageExtensions =
        ["jpg", "jpeg", "png", "gif", "heic", "heif", "webp", "avif", "jxl", "bmp", "tif", "tiff"];

    public static BookFormat? FormatFor(string extension) => extension.TrimStart('.').ToLowerInvariant() switch
    {
        "cbz" or "zip" => BookFormat.Zip,
        "cbr" or "rar" => BookFormat.Rar,
        "cb7" or "7z" => BookFormat.SevenZip,
        "cbt" or "tar" => BookFormat.Tar,
        "pdf" => BookFormat.Pdf,
        _ => null,
    };

    /// <summary>True for archive entries or files that are comic pages (no metadata, macOS junk or dotfiles).</summary>
    public static bool IsPage(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == "__MACOSX" || p.StartsWith('.'))) return false;
        var ext = System.IO.Path.GetExtension(parts[^1]).TrimStart('.').ToLowerInvariant();
        return ImageExtensions.Contains(ext);
    }

    /// <summary>
    /// Every book under <paramref name="root"/>: comic archives and PDFs, plus folders that hold
    /// only images (and no sub-folders). Relative paths use "/" and Unicode NFC.
    /// </summary>
    public static List<ScannedBook> Scan(string root)
    {
        var books = new List<ScannedBook>();
        Walk(root, "", books);
        return books;
    }

    static void Walk(string directory, string relative, List<ScannedBook> books)
    {
        string[] files, dirs;
        try
        {
            files = Directory.GetFiles(directory);
            dirs = Directory.GetDirectories(directory);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        var subdirectories = new List<string>();
        foreach (var dir in dirs)
        {
            var name = System.IO.Path.GetFileName(dir);
            if (!name.StartsWith('.') && (File.GetAttributes(dir) & FileAttributes.Hidden) == 0) subdirectories.Add(dir);
        }
        int images = 0, others = 0;
        foreach (var file in files)
        {
            var name = System.IO.Path.GetFileName(file);
            if (name.StartsWith('.')) continue;
            if (FormatFor(System.IO.Path.GetExtension(name)) is { } format)
            {
                var info = new System.IO.FileInfo(file);
                books.Add(new ScannedBook(file, Join(relative, name), format, info.Length, new DateTimeOffset(info.LastWriteTimeUtc)));
            }
            else if (IsPage(name)) images++;
            else if (!name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)) others++;
        }
        if (relative.Length > 0 && subdirectories.Count == 0 && images > 0 && others == 0)
        {
            books.Add(new ScannedBook(directory, relative, BookFormat.Folder, null, new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory))));
            return;
        }
        foreach (var sub in subdirectories) Walk(sub, Join(relative, System.IO.Path.GetFileName(sub)), books);
    }

    static string Join(string folder, string name)
    {
        name = name.Normalize(NormalizationForm.FormC);
        return folder.Length == 0 ? name : $"{folder}/{name}";
    }
}
