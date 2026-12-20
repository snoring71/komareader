using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KomaReader.Core;
using KomaReader.Core.Remote;

namespace KomaReader.Core.Tests;

public sealed class RemoteTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "komareader-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    // The iPad's RemoteTests, case for case.

    [Fact]
    public void WebDavListingIsRead()
    {
        var xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <d:multistatus xmlns:d="DAV:">
          <d:response><d:href>/dav/Comics/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>
          <d:response><d:href>/dav/Comics/Saga%20Vol%201.cbz</d:href><d:propstat><d:prop><d:resourcetype/>
            <d:getcontentlength>12345</d:getcontentlength><d:getlastmodified>Tue, 08 Dec 2026 10:00:00 GMT</d:getlastmodified></d:prop></d:propstat></d:response>
          <d:response><d:href>http://nas.local/dav/Comics/%E3%82%A2%E3%83%AA%E3%82%A2/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>
        </d:multistatus>
        """;
        var items = WebDavClient.Parse(Encoding.UTF8.GetBytes(xml), new Uri("http://nas.local/dav/Comics/"));
        Assert.Equal(2, items.Count);
        Assert.Equal("Saga Vol 1.cbz", items[0].Name);
        Assert.False(items[0].IsDirectory);
        Assert.Equal(12345, items[0].Size);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero), items[0].Modified);
        Assert.Equal("アリア", items[1].Name);
        Assert.True(items[1].IsDirectory);
    }

    [Fact]
    public void WebDavPathsAreEncoded()
    {
        using var client = new WebDavClient(new Uri("https://nas.local/dav/Comics"), "", "");
        Assert.Equal("https://nas.local/dav/Comics/", client.UriFor("", directory: true).AbsoluteUri);
        Assert.Equal("https://nas.local/dav/Comics/Saga/Saga%20%231.cbz", client.UriFor("Saga/Saga #1.cbz", directory: false).AbsoluteUri);
    }

    [Fact]
    public void RemoteFoldersBecomeBooks()
    {
        var mirror = Path.Combine(root, "mirror");
        var listing = new RemoteListing([], []);
        RemoteItem[] pages = [new("001.jpg", false, 1, null), new("002.jpg", false, 1, null)];
        Assert.Empty(RemoteScanner.Visit("Art Book", pages, mirror, listing));
        Assert.Equal(BookFormat.Folder, listing.Books.Single().Format);
        Assert.False(RemoteMirror.IsDownloaded(listing.Books[0].FullPath, BookFormat.Folder, null));

        RemoteItem[] top = [new("Saga", true, null, null), new("One.cbr", false, 5, null), new(".hidden.cbz", false, 5, null)];
        listing = new RemoteListing([], []);
        Assert.Equal(["Saga"], RemoteScanner.Visit("", top, mirror, listing));
        Assert.Equal(["One.cbr"], listing.Books.Select(b => b.RelativePath));
    }

    [Fact]
    public async Task ScanWalksFoldersAndKeepsServerNames()
    {
        var nfd = "Aria\u0301"; // An accent written the way a Mac does.
        var client = new FakeClient(new()
        {
            [""] = [new("Manga", true, null, null), new("Notes.txt", false, 1, null)],
            ["Manga"] = [new(nfd, true, null, null), new("Saga: Vol 1.cbz", false, 10, null)],
            [$"Manga/{nfd}"] = [new("Aria 01.cbz", false, 20, null)],
        });
        var mirror = Path.Combine(root, "mirror");
        var listing = await RemoteScanner.ScanAsync(client, mirror);
        Assert.Equal(["Manga/Ari\u00e1/Aria 01.cbz", "Manga/Saga: Vol 1.cbz"], listing.Books.Select(b => b.RelativePath));
        Assert.Equal($"Manga/{nfd}/Aria 01.cbz", listing.ServerPath("Manga/Ari\u00e1/Aria 01.cbz"));
        Assert.Equal("Manga/Saga: Vol 1.cbz", listing.ServerPath("Manga/Saga: Vol 1.cbz"));
        // The copy on this PC has a name Windows accepts; the title keeps the server's.
        var saga = listing.Books[1];
        Assert.Equal(Path.Combine(mirror, "Manga", "Saga_ Vol 1.cbz"), saga.FullPath);
        Assert.Equal("Saga: Vol 1", saga.Title);
    }

    [Fact]
    public async Task MirrorDownloadsFilesAndFolders()
    {
        var client = new FakeClient(new()
        {
            ["Art"] = [new("01.jpg", false, 3, null), new("02.png", false, 3, null), new("readme.txt", false, 3, null)],
        });
        var mirror = Path.Combine(root, "mirror");
        var file = RemoteScanner.MirrorPath(mirror, "Saga/One.cbz");
        Assert.False(RemoteMirror.IsDownloaded(file, BookFormat.Zip, 3));
        await RemoteMirror.DownloadAsync(client, "Saga/One.cbz", BookFormat.Zip, file, null);
        Assert.True(RemoteMirror.IsDownloaded(file, BookFormat.Zip, 3));
        Assert.False(RemoteMirror.IsDownloaded(file, BookFormat.Zip, 4));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, ".download-*"));

        var folder = RemoteScanner.MirrorPath(mirror, "Art");
        await RemoteMirror.DownloadAsync(client, "Art", BookFormat.Folder, folder, null);
        Assert.True(RemoteMirror.IsDownloaded(folder, BookFormat.Folder, null));
        Assert.Equal(["01.jpg", "02.png"], Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => !n!.StartsWith('.')).Order());

        RemoteMirror.Remove(file);
        RemoteMirror.Remove(folder);
        Assert.False(File.Exists(file) || Directory.Exists(folder));
    }

    [Fact]
    public void SourceKeysMatchTheIPad()
    {
        Assert.Equal("webdav://nas.local:5006/comics", new NetworkSource { Kind = "webdav", Url = "https://nas.local:5006/comics" }.SourceKey);
        Assert.Equal("webdav://nas.local/dav/My Comics/", new NetworkSource { Kind = "webdav", Url = "https://nas.local/dav/My%20Comics/" }.SourceKey);
        Assert.Equal("komga://komga.local:25600", new NetworkSource { Kind = "komga", Url = "http://komga.local:25600" }.SourceKey);
        Assert.Equal("kavita://kavita.local:5000/", new NetworkSource { Kind = "kavita", Url = "http://kavita.local:5000/" }.SourceKey);
        var smb = new NetworkSource { Kind = "smb", Host = "192.168.1.20", Share = "Comics", Folder = "Manga/Done" };
        Assert.Equal("smb://192.168.1.20/Comics/Manga/Done", smb.SourceKey);
        Assert.Equal("Done", smb.FolderName);
        Assert.Equal(@"\\192.168.1.20\Comics\Manga\Done", smb.UncPath);
        Assert.Equal(@"\\192.168.1.20\Comics", smb.UncShare);
        Assert.Equal("smb://pc/Comics", new NetworkSource { Kind = "smb", Host = "pc", Share = "Comics", Folder = "" }.SourceKey);
        Assert.Equal("comics", new NetworkSource { Kind = "webdav", Url = "https://nas.local:5006/comics/" }.FolderName);
        Assert.Equal("nas.local", new NetworkSource { Kind = "webdav", Url = "https://nas.local" }.FolderName);
        Assert.Equal("Komga", new NetworkSource { Kind = "komga", Url = "https://k.local" }.FolderName);
        Assert.Equal("https://nas.local/comics", NetworkSource.ParseAddress("nas.local/comics", server: false).Uri!.AbsoluteUri);
        Assert.NotNull(NetworkSource.ParseAddress("ftp://nas.local", server: true).Error);
    }

    [Fact]
    public async Task KomgaBooksBecomeFoldersWithProgress()
    {
        var handler = new FakeHttp(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/libraries" => """[{"id":"L1","name":"Manga"},{"id":"L2","name":"Comics/US"}]""",
            "/api/v1/books/list" => """
                {"last":true,"content":[
                 {"id":"B1","seriesTitle":"ARIA","name":"ARIA 1","url":"/data/manga/ARIA/ARIA 01.cbz","sizeBytes":100,"fileLastModified":"2026-12-01T10:00:00Z","libraryId":"L1","media":{"pagesCount":180},"readProgress":{"page":12,"completed":false,"lastModified":"2026-12-10T08:00:00.123Z"}},
                 {"id":"B2","seriesTitle":"Saga","name":"Saga 1","url":"C:\\comics\\Saga\\Saga 01.cbz","sizeBytes":200,"libraryId":"L2"},
                 {"id":"B3","seriesTitle":"Saga","name":"Saga 1 again","url":"/other/Saga 01.cbz","sizeBytes":200,"libraryId":"L2"}]}
                """,
            _ => null,
        });
        using var client = new KomgaClient(new Uri("https://komga.local/"), "me@example.com", "secret", handler);
        var listing = await RemoteScanner.ScanAsync(client, Path.Combine(root, "m"));
        Assert.Equal(["Comics-US/Saga/Saga 01 (B3).cbz", "Comics-US/Saga/Saga 01.cbz", "Manga/ARIA/ARIA 01.cbz"], listing.Books.Select(b => b.RelativePath));
        var progress = client.ServerProgress["Manga/ARIA/ARIA 01.cbz"];
        Assert.Equal(new ServerProgress(11, 180, false, new DateTimeOffset(2026, 12, 10, 8, 0, 0, 123, TimeSpan.Zero)), progress);
        Assert.Equal("Basic", handler.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);

        await client.PushProgressAsync("Manga/ARIA/ARIA 01.cbz", 20, 180, finished: false);
        var push = handler.Requests.Last();
        Assert.Equal(HttpMethod.Patch, push.Method);
        Assert.Equal("/api/v1/books/B1/read-progress", push.RequestUri!.AbsolutePath);
        Assert.Equal(21, JsonNode.Parse(handler.Bodies.Last()!)!["page"]!.GetValue<int>());
    }

    [Fact]
    public async Task KomgaApiKeyAndOlderServers()
    {
        var handler = new FakeHttp(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/libraries" => """[{"id":"L1","name":"Manga"}]""",
            "/api/v1/books/list" => "404",
            "/api/v1/books" => """{"last":true,"content":[{"id":"B1","seriesTitle":"ARIA","name":"ARIA 1","url":"/a/ARIA 01.cbz","libraryId":"L1"}]}""",
            _ => null,
        });
        using var client = new KomgaClient(new Uri("https://komga.local"), "", "KEY", handler);
        var listing = await RemoteScanner.ScanAsync(client, Path.Combine(root, "m"));
        Assert.Equal(["ARIA/ARIA 01.cbz"], listing.Books.Select(b => b.RelativePath));
        Assert.Equal("KEY", handler.Requests[0].Headers.GetValues("X-API-Key").Single());
    }

    [Fact]
    public async Task KavitaChaptersBecomeBooks()
    {
        var handler = new FakeHttp(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/Plugin/authenticate" => """{"token":"T"}""",
            "/api/Library/libraries" => """[{"id":1,"name":"Manga"}]""",
            "/api/Series/all-v2" => """[{"id":7,"name":"ARIA","libraryId":1}]""",
            "/api/Series/volumes" => """[{"id":70,"chapters":[{"id":700,"pages":180,"pagesRead":180,"lastReadingProgressUtc":"2026-12-10T08:00:00","files":[{"filePath":"D:\\Manga\\ARIA\\ARIA 01.cbz","bytes":100}]},{"id":701,"pages":150,"files":[{"filePath":"/manga/ARIA/ARIA 02.cbz","bytes":90}]}]}]""",
            _ => null,
        });
        using var client = new KavitaClient(new Uri("http://kavita.local:5000"), "APIKEY", handler);
        var listing = await RemoteScanner.ScanAsync(client, Path.Combine(root, "m"));
        Assert.Equal(["ARIA/ARIA 01.cbz", "ARIA/ARIA 02.cbz"], listing.Books.Select(b => b.RelativePath));
        Assert.Equal(new ServerProgress(179, 180, true, new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero)), client.ServerProgress["ARIA/ARIA 01.cbz"]);
        Assert.False(client.ServerProgress.ContainsKey("ARIA/ARIA 02.cbz"));
        Assert.Equal("Bearer", handler.Requests[1].Headers.Authorization!.Scheme);

        await client.PushProgressAsync("ARIA/ARIA 02.cbz", 4, 150, finished: false);
        var body = JsonNode.Parse(handler.Bodies.Last()!)!;
        Assert.Equal(701, body["chapterId"]!.GetValue<int>());
        Assert.Equal(70, body["volumeId"]!.GetValue<int>());
        Assert.Equal(5, body["pageNum"]!.GetValue<int>());
    }

    [Fact]
    public async Task SignInFailuresAreWordedForPeople()
    {
        var handler = new FakeHttp(_ => "401");
        using var client = new WebDavClient(new Uri("https://nas.local/dav"), "me", "wrong", handler);
        var error = await Assert.ThrowsAsync<RemoteException>(() => client.ListAsync(""));
        Assert.Equal("The server didn't accept the user name or password.", error.Message);
    }

    [Fact]
    public void ServerProgressNewerThanTheRecordIsKept()
    {
        var store = RecordStore.Open(root, "Komga", "komga://komga.local");
        var old = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var mine = new BookRecord(StableId.Book("ARIA/ARIA 01.cbz"), new FileInfo { Path = "ARIA/ARIA 01.cbz" });
        mine.SetProgress("windows-1", 3, 100, false, old);
        mine = store.Write(mine);
        var later = old.AddDays(1);
        var progress = new Dictionary<string, ServerProgress>
        {
            ["ARIA/ARIA 01.cbz"] = new(40, 100, false, later),
            ["ARIA/ARIA 02.cbz"] = new(5, 90, false, old.AddDays(-5)),
            ["ARIA/ARIA 03.cbz"] = new(9, 90, false, old.AddDays(-9)),
        };
        var reset = new BookRecord(StableId.Book("ARIA/ARIA 03.cbz"), new FileInfo { Path = "ARIA/ARIA 03.cbz" });
        reset.ResetProgress(old);
        reset = store.Write(reset);
        var records = ServerProgressSync.Apply(progress, [mine, reset], store, []);
        Assert.Equal(3, records.Count);
        Assert.Equal(40, records[0].LatestProgress!.Value.Progress.Page);
        Assert.Equal("server", records[0].LatestProgress!.Value.Device);
        Assert.Equal(5, records[2].LatestProgress!.Value.Progress.Page);
        Assert.Equal(StableId.Book("ARIA/ARIA 02.cbz"), records[2].BookId);
        // Reset after the server's progress: it stays reset.
        Assert.Null(records[1].LatestProgress);
        Assert.Equal(40, store.Read(mine.BookId)!.LatestProgress!.Value.Progress.Page);
        // The same answer again writes nothing new.
        Assert.Equal(3, ServerProgressSync.Apply(progress, records, store, []).Count);
    }

    [Fact]
    public void TheSameServerWrittenAnotherWayIsOneLibrary()
    {
        Assert.True(RecordStore.SameSource("kavita://192.168.0.2:5000/", "kavita://192.168.0.2:5000"));
        Assert.True(RecordStore.SameSource("kavita://192.168.0.2:5000/", "kavita://localhost:5000"));
        Assert.True(RecordStore.SameSource("webdav://NAS.local:443/Comics/", "webdav://nas.local/Comics"));
        Assert.False(RecordStore.SameSource("kavita://192.168.0.2:5000/", "kavita://localhost:5001"));
        Assert.False(RecordStore.SameSource("kavita://192.168.0.2:5000", "komga://localhost:5000"));
        Assert.False(RecordStore.SameSource("kavita://192.168.0.2:5000", "kavita://192.168.0.3:5000"));
        Assert.False(RecordStore.SameSource("smb://localhost/Comics", "smb://pc/Comics"));

        // The iPad added Kavita as 192.168.0.2:5000/, this PC as localhost:5000 (Zach, 2026-12-20).
        var ipad = RecordStore.Open(root, "Kavita", "kavita://192.168.0.2:5000/");
        Assert.Equal("91F06611-0AE2-8000-8E6D-992E3A08498F", ipad.Info.LibraryId);
        var pcOnly = new BookRecord(StableId.Book("ARIA/ARIA 01.cbz"), new FileInfo { Path = "ARIA/ARIA 01.cbz" });
        pcOnly.SetProgress("windows-1", 9, 100, false, DateTimeOffset.UtcNow);
        // This PC's own library from before the fix, made beside the iPad's.
        var dir = Path.Combine(root, "Libraries", StableId.Library("kavita://localhost:5000"));
        Directory.CreateDirectory(Path.Combine(dir, "books"));
        File.WriteAllBytes(Path.Combine(dir, "library.json"), new LibraryInfo
        {
            LibraryId = StableId.Library("kavita://localhost:5000"), FolderName = "Kavita", SourceKey = "kavita://localhost:5000",
            CreatedAt = DateTimeOffset.UtcNow,
        }.Serialize());
        File.WriteAllBytes(Path.Combine(dir, "books", pcOnly.BookId + ".json"), pcOnly.Serialize());

        var pc = RecordStore.Open(root, "Kavita", "kavita://localhost:5000");
        Assert.Equal("91F06611-0AE2-8000-8E6D-992E3A08498F", pc.Info.LibraryId);
        Assert.Equal(9, pc.Read(pcOnly.BookId)!.LatestProgress!.Value.Progress.Page);
    }

    sealed class FakeClient(Dictionary<string, List<RemoteItem>> folders) : IRemoteFileClient
    {
        public Task<List<RemoteItem>> ListAsync(string path, CancellationToken cancel = default) =>
            folders.TryGetValue(path, out var items) ? Task.FromResult(items) : throw RemoteException.Http(404);

        public Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default)
        {
            File.WriteAllBytes(destination, [1, 2, 3]);
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }

    /// <summary>Answers each request with JSON, or a status code given as its number.</summary>
    sealed class FakeHttp(Func<HttpRequestMessage, string?> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            var text = answer(request);
            if (text is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (int.TryParse(text, out var code)) return new HttpResponseMessage((HttpStatusCode)code);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }
}
