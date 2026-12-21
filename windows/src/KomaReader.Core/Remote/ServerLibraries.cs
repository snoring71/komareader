using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core.Remote;

/// <summary>One book as a server lists it, placed at a path the library can show.</summary>
public sealed record ServerBook(string Path, long? Size, DateTimeOffset? Modified, ServerProgress? Progress, Dictionary<string, string> Ids);

/// <summary>Turns a server's flat book list into folders for <see cref="RemoteScanner"/>.</summary>
public sealed class ServerTree
{
    public Dictionary<string, ServerBook> Books { get; } = [];
    readonly Dictionary<string, List<RemoteItem>> folders = [];

    public ServerTree(IEnumerable<ServerBook> list)
    {
        var seen = new Dictionary<string, HashSet<string>>();
        foreach (var book in list)
        {
            Books[book.Path] = book;
            var parent = "";
            var parts = book.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                var isFile = i == parts.Length - 1;
                if (!seen.TryGetValue(parent, out var names)) seen[parent] = names = [];
                if (names.Add(part))
                {
                    if (!folders.TryGetValue(parent, out var items)) folders[parent] = items = [];
                    items.Add(new RemoteItem(part, !isFile, isFile ? book.Size : null, isFile ? book.Modified : null));
                }
                parent = parent.Length == 0 ? part : $"{parent}/{part}";
            }
        }
    }

    public List<RemoteItem> List(string path) => folders.TryGetValue(path, out var items) ? items : [];

    /// <summary>A name for a folder or file from a server's title: no slashes, no leading dot.</summary>
    public static string Clean(string text)
    {
        var cleaned = text.Replace('/', '-').Replace('\\', '-').Trim().TrimStart('.');
        return cleaned.Length == 0 ? "Untitled" : cleaned;
    }

    /// <summary>Adds the server's id before the extension, for two books that would have the same path.</summary>
    public static string Unique(string path, string id, HashSet<string> used)
    {
        if (used.Add(path)) return path;
        var ext = System.IO.Path.GetExtension(path);
        var unique = $"{path[..^ext.Length]} ({id}){ext}";
        used.Add(unique);
        return unique;
    }

    /// <summary>The servers' dates: ISO 8601, with or without fractions; Kavita writes UTC times without a zone.</summary>
    public static DateTimeOffset? Date(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
}

/// <summary>Shared HTTP plumbing for the server clients.</summary>
public abstract class ServerClient : IComicServerClient
{
    protected readonly HttpClient Http;
    protected readonly Uri BaseUri;
    protected ServerTree Tree = new([]);
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected ServerClient(Uri baseUri, HttpMessageHandler? handler)
    {
        BaseUri = new Uri(baseUri.AbsoluteUri.TrimEnd('/'));
        Http = new HttpClient(handler ?? new SocketsHttpHandler { MaxConnectionsPerServer = 6, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KomaReader", "1.0"));
    }

    /// <summary>The address of an API path with its query, in a fixed order.</summary>
    public Uri Url(string path, params (string Key, string Value)[] query)
    {
        var text = BaseUri.AbsoluteUri.TrimEnd('/') + path;
        if (query.Length > 0)
            text += "?" + string.Join('&', query.OrderBy(q => q.Key, StringComparer.Ordinal)
                .Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        return new Uri(text);
    }

    protected async Task<byte[]> SendAsync(HttpRequestMessage request, CancellationToken cancel = default)
    {
        using (request)
        {
            try
            {
                using var response = await Http.SendAsync(request, cancel);
                if (!response.IsSuccessStatusCode) throw RemoteException.Http((int)response.StatusCode);
                return await response.Content.ReadAsByteArrayAsync(cancel);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                throw RemoteException.Explain(e, BaseUri.Host);
            }
        }
    }

    protected static T Decode<T>(byte[] data)
    {
        try { return JsonSerializer.Deserialize<T>(data, Json) ?? throw RemoteException.BadResponse(); }
        catch (JsonException) { throw RemoteException.BadResponse(); }
    }

    protected static StringContent JsonBody(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    public async Task<List<RemoteItem>> ListAsync(string path, CancellationToken cancel = default)
    {
        if (path.Length == 0) Tree = new ServerTree(await ListBooksAsync(cancel));
        return Tree.List(path);
    }

    /// <summary>Every book on the server, with its progress.</summary>
    protected abstract Task<List<ServerBook>> ListBooksAsync(CancellationToken cancel);

    public IReadOnlyDictionary<string, ServerProgress> ServerProgress =>
        Tree.Books.Where(b => b.Value.Progress is not null).ToDictionary(b => b.Key, b => b.Value.Progress!);

    public abstract Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default);
    public abstract Task PushProgressAsync(string path, int page, int pageCount, bool finished);
    public abstract Task<byte[]> CoverAsync(string path, CancellationToken cancel = default);

    protected async Task DownloadToAsync(HttpRequestMessage request, string destination, IProgress<double>? progress, CancellationToken cancel)
    {
        try { await HttpDownload.ToFileAsync(Http, request, destination, progress, cancel); }
        catch (Exception e) when (!cancel.IsCancellationRequested) { throw RemoteException.Explain(e, BaseUri.Host); }
    }

    protected string Id(string path, string key) =>
        Tree.Books.TryGetValue(path, out var book) && book.Ids.TryGetValue(key, out var id) ? id : throw RemoteException.Http(404);

    public void Dispose() => Http.Dispose();
}

/// <summary>
/// A Komga server, signed in with a user name (email) and password, or an API key (Komga 1.13
/// and later) in place of the password with no user name. A port of the iPad's KomgaClient.
/// </summary>
public sealed class KomgaClient(Uri baseUri, string user, string password, HttpMessageHandler? handler = null) : ServerClient(baseUri, handler)
{
    sealed record Library(string Id, string Name);
    sealed record Page(List<Book> Content, bool Last);
    sealed record Book(string Id, string SeriesTitle, string Name, string Url, long? SizeBytes, string? FileLastModified,
        string LibraryId, Media? Media, Progress? ReadProgress);
    sealed record Media(int? PagesCount);
    sealed record Progress(int Page, bool Completed, string? LastModified);

    HttpRequestMessage Request(Uri url, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (user.Length == 0) request.Headers.Add("X-API-Key", password);
        else request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        return request;
    }

    protected override async Task<List<ServerBook>> ListBooksAsync(CancellationToken cancel)
    {
        var libraries = Decode<List<Library>>(await SendAsync(Request(Url("/api/v1/libraries")), cancel));
        var names = new Dictionary<string, string>();
        foreach (var l in libraries) names.TryAdd(l.Id, ServerTree.Clean(l.Name));
        var all = new List<Book>();
        for (var page = 0; ; page++)
        {
            Page result;
            try
            {
                var list = Request(Url("/api/v1/books/list", ("page", $"{page}"), ("size", "500"), ("sort", "metadata.numberSort,asc")), HttpMethod.Post);
                list.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                result = Decode<Page>(await SendAsync(list, cancel));
            }
            catch (RemoteException e) when (e.Status is 404 or 405)
            {
                // Komga before 1.19: the older list.
                result = Decode<Page>(await SendAsync(Request(Url("/api/v1/books", ("page", $"{page}"), ("size", "500"))), cancel));
            }
            all.AddRange(result.Content);
            if (result.Last || result.Content.Count == 0) break;
        }
        var several = libraries.Count > 1;
        var used = new HashSet<string>();
        return all.Select(book =>
        {
            var fileName = ServerTree.Clean(book.Url.Replace('\\', '/').Split('/').Last());
            var parts = new List<string>();
            if (several) parts.Add(names.GetValueOrDefault(book.LibraryId, "Library"));
            parts.Add(ServerTree.Clean(book.SeriesTitle));
            parts.Add(fileName);
            var path = ServerTree.Unique(string.Join('/', parts), book.Id, used);
            var pages = book.Media?.PagesCount ?? 0;
            var progress = book.ReadProgress is { } p
                ? new ServerProgress(Math.Max(0, p.Page - 1), pages, p.Completed, ServerTree.Date(p.LastModified) ?? DateTimeOffset.MinValue)
                : null;
            return new ServerBook(path, book.SizeBytes, ServerTree.Date(book.FileLastModified), progress, new() { ["book"] = book.Id });
        }).ToList();
    }

    public override Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default) =>
        DownloadToAsync(Request(Url($"/api/v1/books/{Id(path, "book")}/file")), destination, progress, cancel);

    public override async Task PushProgressAsync(string path, int page, int pageCount, bool finished)
    {
        if (!Tree.Books.TryGetValue(path, out var book)) return;
        var update = Request(Url($"/api/v1/books/{book.Ids["book"]}/read-progress"), HttpMethod.Patch);
        update.Content = JsonBody(finished ? new JsonObject { ["completed"] = true } : new JsonObject { ["page"] = page + 1, ["completed"] = false });
        try { await SendAsync(update); }
        catch (Exception) { }
    }

    public override Task<byte[]> CoverAsync(string path, CancellationToken cancel = default) =>
        SendAsync(Request(Url($"/api/v1/books/{Id(path, "book")}/thumbnail")), cancel);
}

/// <summary>A Kavita server, signed in with the user's API key (Kavita › User Settings › 3rd Party Clients). A port of the iPad's KavitaClient.</summary>
public sealed class KavitaClient(Uri baseUri, string apiKey, HttpMessageHandler? handler = null) : ServerClient(baseUri, handler)
{
    sealed record User(string? Token);
    sealed record Library(int Id, string Name);
    sealed record Series(int Id, string Name, int LibraryId);
    sealed record Volume(int Id, List<Chapter>? Chapters);
    sealed record Chapter(int Id, int? Pages, int? PagesRead, string? LastReadingProgressUtc, int? VolumeId, List<ChapterFile>? Files);
    sealed record ChapterFile(string? FilePath, long? Bytes, string? Created);

    string? token;
    readonly SemaphoreSlim signingIn = new(1, 1);

    async Task<string> SignInAsync(CancellationToken cancel)
    {
        await signingIn.WaitAsync(cancel);
        try
        {
            if (token is { } known) return known;
            var request = new HttpRequestMessage(HttpMethod.Post, Url("/api/Plugin/authenticate", ("apiKey", apiKey), ("pluginName", "ComicReader")));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            var user = Decode<User>(await SendAsync(request, cancel));
            return token = user.Token ?? throw RemoteException.Http(401);
        }
        finally
        {
            signingIn.Release();
        }
    }

    async Task<byte[]> SendSignedInAsync(Uri url, HttpMethod? method = null, JsonNode? body = null, CancellationToken cancel = default)
    {
        HttpRequestMessage Make(string bearer)
        {
            var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (body is not null) request.Content = JsonBody(body);
            return request;
        }
        try
        {
            return await SendAsync(Make(await SignInAsync(cancel)), cancel);
        }
        catch (RemoteException e) when (e.Status == 401)
        {
            token = null;
            return await SendAsync(Make(await SignInAsync(cancel)), cancel);
        }
    }

    protected override async Task<List<ServerBook>> ListBooksAsync(CancellationToken cancel)
    {
        var libraries = Decode<List<Library>>(await SendSignedInAsync(Url("/api/Library/libraries"), cancel: cancel));
        var names = new Dictionary<int, string>();
        foreach (var l in libraries) names.TryAdd(l.Id, ServerTree.Clean(l.Name));
        var series = new List<Series>();
        for (var page = 1; ; page++)
        {
            var filter = new JsonObject
            {
                ["statements"] = new JsonArray(), ["combination"] = 1, ["limitTo"] = 0,
                ["sortOptions"] = new JsonObject { ["sortField"] = 1, ["isAscending"] = true },
            };
            var batch = Decode<List<Series>>(await SendSignedInAsync(Url("/api/Series/all-v2", ("PageNumber", $"{page}"), ("PageSize", "500")),
                HttpMethod.Post, filter, cancel));
            series.AddRange(batch);
            if (batch.Count < 500) break;
        }
        // Volumes and chapters, six series at a time.
        var volumes = new Dictionary<int, List<Volume>>();
        for (var index = 0; index < series.Count; index += 6)
        {
            var wave = series.Skip(index).Take(6);
            var results = await Task.WhenAll(wave.Select(async item =>
                (item.Id, Decode<List<Volume>>(await SendSignedInAsync(Url("/api/Series/volumes", ("seriesId", $"{item.Id}")), cancel: cancel)))));
            foreach (var (id, list) in results) volumes[id] = list;
        }
        var several = libraries.Count > 1;
        var used = new HashSet<string>();
        var books = new List<ServerBook>();
        foreach (var item in series)
        {
            foreach (var volume in volumes.GetValueOrDefault(item.Id) ?? [])
            {
                foreach (var chapter in volume.Chapters ?? [])
                {
                    if (chapter.Files is not { Count: > 0 } files || files[0].FilePath is not { } filePath) continue;
                    var name = ServerTree.Clean(filePath.Replace('\\', '/').Split('/').Last());
                    var parts = new List<string>();
                    if (several) parts.Add(names.GetValueOrDefault(item.LibraryId, "Library"));
                    parts.Add(ServerTree.Clean(item.Name));
                    parts.Add(name);
                    var path = ServerTree.Unique(string.Join('/', parts), $"{chapter.Id}", used);
                    var pages = chapter.Pages ?? 0;
                    ServerProgress? progress = null;
                    if (chapter.PagesRead is int read and > 0)
                    {
                        progress = new ServerProgress(Math.Max(0, Math.Min(read, pages) - 1), pages, pages > 0 && read >= pages,
                            ServerTree.Date(chapter.LastReadingProgressUtc) ?? DateTimeOffset.MinValue);
                    }
                    books.Add(new ServerBook(path, files[0].Bytes, ServerTree.Date(files[0].Created), progress, new()
                    {
                        ["chapter"] = $"{chapter.Id}", ["volume"] = $"{chapter.VolumeId ?? volume.Id}",
                        ["series"] = $"{item.Id}", ["library"] = $"{item.LibraryId}",
                    }));
                }
            }
        }
        return books;
    }

    public override async Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default)
    {
        var id = Id(path, "chapter");
        var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/Download/chapter", ("chapterId", id)));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await SignInAsync(cancel));
        await DownloadToAsync(request, destination, progress, cancel);
    }

    public override async Task PushProgressAsync(string path, int page, int pageCount, bool finished)
    {
        if (!Tree.Books.TryGetValue(path, out var book)) return;
        var ids = book.Ids;
        var pageNum = finished ? Math.Max(pageCount, page + 1) : page + 1;
        var body = new JsonObject
        {
            ["chapterId"] = int.Parse(ids["chapter"], CultureInfo.InvariantCulture),
            ["volumeId"] = int.Parse(ids["volume"], CultureInfo.InvariantCulture),
            ["seriesId"] = int.Parse(ids["series"], CultureInfo.InvariantCulture),
            ["libraryId"] = int.Parse(ids["library"], CultureInfo.InvariantCulture),
            ["pageNum"] = pageNum,
        };
        try { await SendSignedInAsync(Url("/api/Reader/progress"), HttpMethod.Post, body); }
        catch (Exception) { }
    }

    public override Task<byte[]> CoverAsync(string path, CancellationToken cancel = default) =>
        SendSignedInAsync(Url("/api/Image/chapter-cover", ("chapterId", Id(path, "chapter")), ("apiKey", apiKey)), cancel: cancel);
}

/// <summary>Brings a server's own reading progress into the books' records.</summary>
public static class ServerProgressSync
{
    /// <summary>The device key the server's progress is kept under, as on the iPad.</summary>
    public const string Device = "server";

    /// <summary>
    /// Progress read on the server's own reader or another app that is newer than any progress
    /// in the book's record: kept as the "server" device's progress, so it syncs and wins like
    /// any other device's. Returns the records with the changed ones replaced (and written).
    /// </summary>
    public static List<BookRecord> Apply(IReadOnlyDictionary<string, ServerProgress> progress, List<BookRecord> records, RecordStore store,
        IEnumerable<ScannedBook> scanned)
    {
        var result = records.ToList();
        var indexByPath = new Dictionary<string, int>();
        for (var i = 0; i < result.Count; i++)
            indexByPath.TryAdd(result[i].File.Path.Normalize(System.Text.NormalizationForm.FormC), i);
        var scannedByPath = new Dictionary<string, ScannedBook>();
        foreach (var book in scanned) scannedByPath.TryAdd(book.RelativePath, book);
        foreach (var (serverPath, server) in progress)
        {
            var path = serverPath.Normalize(System.Text.NormalizationForm.FormC);
            var existing = indexByPath.TryGetValue(path, out var at) ? result[at] : null;
            if (existing?.ProgressDate is { } date && date >= server.UpdatedAt) continue;
            if (existing?.ProgressReset?.UpdatedAt is { } reset && reset >= server.UpdatedAt) continue;
            if (existing?.Progress.TryGetValue(Device, out var old) == true && old.Page == server.Page && old.PageCount == server.PageCount
                && old.Finished == server.Finished && old.UpdatedAt == server.UpdatedAt) continue;
            scannedByPath.TryGetValue(path, out var file);
            var record = existing?.Clone() ?? new BookRecord(StableId.Book(path), new FileInfo { Path = path, Size = file?.Size, Modified = file?.Modified });
            record.SetProgress(Device, new Progress { Page = server.Page, PageCount = server.PageCount, Finished = server.Finished, UpdatedAt = server.UpdatedAt });
            record = store.Write(record);
            if (existing is not null) result[at] = record;
            else
            {
                indexByPath[path] = result.Count;
                result.Add(record);
            }
        }
        return result;
    }
}
