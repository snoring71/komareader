using System.Text;

namespace KomaReader.Core.Remote;

/// <summary>A file or folder on a network source (WebDAV, Komga, Kavita).</summary>
public sealed record RemoteItem(string Name, bool IsDirectory, long? Size, DateTimeOffset? Modified);

/// <summary>
/// What a network library needs from its server: list a folder, fetch a file. Paths are
/// relative to the library's folder on the server, "/" separated, "" for the folder itself.
/// The same as the iPad's RemoteFileClient.
/// </summary>
public interface IRemoteFileClient : IDisposable
{
    Task<List<RemoteItem>> ListAsync(string path, CancellationToken cancel = default);

    /// <summary>Writes the file at <paramref name="path"/> to <paramref name="destination"/> (replacing it), reporting 0…1.</summary>
    Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default);
}

/// <summary>A server that keeps its own reading progress and covers (Komga, Kavita).</summary>
public interface IComicServerClient : IRemoteFileClient
{
    /// <summary>Progress from the last listing, by book path.</summary>
    IReadOnlyDictionary<string, ServerProgress> ServerProgress { get; }

    /// <summary>Tells the server how far the book at <paramref name="path"/> has been read (page from 0).</summary>
    Task PushProgressAsync(string path, int page, int pageCount, bool finished);

    /// <summary>The server's cover image for the book at <paramref name="path"/>.</summary>
    Task<byte[]> CoverAsync(string path, CancellationToken cancel = default);
}

/// <summary>Reading progress a comic server keeps for a book, in the app's terms: <see cref="Page"/> counts from 0.</summary>
public sealed record ServerProgress(int Page, int PageCount, bool Finished, DateTimeOffset UpdatedAt);

/// <summary>A server error, worded for a person.</summary>
public sealed class RemoteException(string message, int? status = null) : Exception(message)
{
    public int? Status { get; } = status;

    public static RemoteException Http(int code) => new(code switch
    {
        401 or 403 => "The server didn't accept the user name or password.",
        404 => "The folder wasn't found on the server.",
        _ => $"The server answered {code} ({ReasonPhrase(code)}).",
    }, code);

    static string ReasonPhrase(int code) => Enum.IsDefined(typeof(System.Net.HttpStatusCode), code)
        ? SplitWords(((System.Net.HttpStatusCode)code).ToString())
        : "error";

    static string SplitWords(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsUpper(c) && text.Length > 0) text.Append(' ');
            text.Append(text.Length == 0 ? c : char.ToLowerInvariant(c));
        }
        return text.ToString();
    }

    public static RemoteException BadResponse() => new("The server's answer couldn't be read.");

    /// <summary>Network failures (no answer, refused, bad certificate) in plain words.</summary>
    public static Exception Explain(Exception error, string host)
    {
        if (error is RemoteException) return error;
        if (error is TaskCanceledException or TimeoutException)
            return new RemoteException($"{host} didn't answer. Check the address, and that the server is on and on the same network.");
        if (error is HttpRequestException http)
        {
            if (http.StatusCode is { } status) return Http((int)status);
            var inner = http.InnerException?.Message ?? http.Message;
            if (http.InnerException is System.Security.Authentication.AuthenticationException)
                return new RemoteException($"{host}'s security certificate wasn't accepted. Try http:// instead of https://, or use the server's own name.");
            return new RemoteException($"Couldn't reach {host}: {inner}");
        }
        return error;
    }
}

/// <summary>
/// A network library keeps the books it has downloaded in a folder on this PC that mirrors the
/// server's layout, so the rest of the app reads them like any local book. A book is
/// "downloaded" when its mirror copy exists (with the server's size).
/// </summary>
public static class RemoteMirror
{
    /// <summary>Marks a folder-of-images book whose pages have all been fetched.</summary>
    public const string CompleteMarker = ".komareader-complete";

    public static bool IsDownloaded(string path, BookFormat format, long? size)
    {
        if (format == BookFormat.Folder) return File.Exists(Path.Combine(path, CompleteMarker));
        var info = new System.IO.FileInfo(path);
        if (!info.Exists) return false;
        return size is not { } expected || info.Length == expected;
    }

    /// <summary>
    /// Fetches a book into its mirror location: a file through a temporary copy, so a broken
    /// download never looks finished; a folder of images page by page.
    /// </summary>
    public static async Task DownloadAsync(IRemoteFileClient client, string serverPath, BookFormat format, string destination,
        IProgress<double>? progress, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (format == BookFormat.Folder)
        {
            Directory.CreateDirectory(destination);
            var pages = (await client.ListAsync(serverPath, cancel))
                .Where(i => !i.IsDirectory && (LibraryScanner.IsPage(i.Name) || i.Name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            for (var i = 0; i < pages.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var page = pages[i];
                var target = Path.Combine(destination, page.Name);
                var local = new System.IO.FileInfo(target);
                if (!(page.Size is { } size && local.Exists && local.Length == size))
                    await client.DownloadAsync(serverPath.Length == 0 ? page.Name : $"{serverPath}/{page.Name}", target, null, cancel);
                progress?.Report((i + 1.0) / Math.Max(1, pages.Count));
            }
            File.WriteAllBytes(Path.Combine(destination, CompleteMarker), []);
            return;
        }
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".download-{Guid.NewGuid()}");
        try
        {
            await client.DownloadAsync(serverPath, temp, progress, cancel);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>Frees a downloaded book's space on this PC.</summary>
    public static void Remove(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
}

/// <summary>A network library's books, and where each one is on the server when its name there differs.</summary>
public sealed record RemoteListing(List<ScannedBook> Books, Dictionary<string, string> ServerPaths)
{
    /// <summary>The book's path on the server (the library's path is in Unicode NFC; the server's may not be).</summary>
    public string ServerPath(string relativePath) => ServerPaths.TryGetValue(relativePath, out var path) ? path : relativePath;
}

/// <summary>Lists every book in a network library, folder by folder, a few folders at a time.</summary>
public static class RemoteScanner
{
    public static async Task<RemoteListing> ScanAsync(IRemoteFileClient client, string mirror, int maxConcurrent = 6, CancellationToken cancel = default)
    {
        var listing = new RemoteListing([], []);
        // The library's own folder must answer: if it doesn't, the server is offline and the
        // books are left as they were.
        var pending = new List<(string Path, List<RemoteItem> Items)> { ("", await client.ListAsync("", cancel)) };
        while (pending.Count > 0)
        {
            var next = new List<string>();
            foreach (var (path, items) in pending) next.AddRange(Visit(path, items, mirror, listing));
            pending = [];
            for (var index = 0; index < next.Count; index += maxConcurrent)
            {
                cancel.ThrowIfCancellationRequested();
                var wave = next.Skip(index).Take(maxConcurrent).ToList();
                var listed = await Task.WhenAll(wave.Select(async path =>
                {
                    try { return (path, (List<RemoteItem>?)await client.ListAsync(path, cancel)); }
                    catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested) { return (path, null); }
                }));
                foreach (var (path, items) in listed)
                    if (items is not null) pending.Add((path, items));
            }
        }
        listing.Books.Sort((a, b) => NaturalSortKey.Comparer.Compare(a.RelativePath, b.RelativePath));
        return listing;
    }

    /// <summary>Adds a folder's books; returns its subfolders to list next.</summary>
    public static List<string> Visit(string path, IEnumerable<RemoteItem> items, string mirror, RemoteListing into)
    {
        var subfolders = new List<string>();
        int images = 0, others = 0;
        DateTimeOffset? newest = null;
        string Join(string name) => path.Length == 0 ? name : $"{path}/{name}";
        foreach (var item in items)
        {
            if (item.Name.StartsWith('.')) continue;
            if (item.IsDirectory)
            {
                subfolders.Add(Join(item.Name));
                continue;
            }
            if (LibraryScanner.FormatFor(Path.GetExtension(item.Name)) is { } format)
            {
                Add(Join(item.Name), format, item.Size, item.Modified);
            }
            else if (LibraryScanner.IsPage(item.Name))
            {
                images++;
                if (item.Modified is { } m && (newest is null || m > newest)) newest = m;
            }
            else if (!item.Name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
            {
                others++;
            }
        }
        if (path.Length > 0 && subfolders.Count == 0 && images > 0 && others == 0)
        {
            Add(path, BookFormat.Folder, null, newest);
            return [];
        }
        return subfolders;

        void Add(string serverPath, BookFormat format, long? size, DateTimeOffset? modified)
        {
            var relative = serverPath.Normalize(NormalizationForm.FormC);
            if (relative != serverPath) into.ServerPaths[relative] = serverPath;
            into.Books.Add(new ScannedBook(MirrorPath(mirror, relative), relative, format, size, modified));
        }
    }

    /// <summary>Where a book of a network library is kept on this PC once downloaded.</summary>
    public static string MirrorPath(string mirror, string relativePath) =>
        Path.Combine([mirror, .. relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SafeName)]);

    /// <summary>A server name made safe for a Windows file name (no : * ? " &lt; &gt; | and no trailing dot or space).</summary>
    public static string SafeName(string name)
    {
        var invalid = new HashSet<char>(['<', '>', ':', '"', '|', '?', '*', '\\']);
        var safe = new string(name.Select(c => invalid.Contains(c) || c < ' ' ? '_' : c).ToArray()).TrimEnd('.', ' ');
        return safe.Length == 0 ? "_" : safe;
    }
}
