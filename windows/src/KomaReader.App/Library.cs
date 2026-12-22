using System.Text.Json.Nodes;
using KomaReader.Core;
using KomaReader.Core.Remote;
using Microsoft.UI.Dispatching;

namespace KomaReader.App;

/// <summary>
/// The open library: the books in the comics folder joined with their synced records, kept up
/// to date as other devices' changes arrive through iCloud for Windows.
/// </summary>
public sealed class Library : IDisposable
{
    public AppSettings Settings { get; }
    public RecordStore Store { get; }
    public string Folder { get; }
    public string DataRoot { get; }
    public string DeviceId { get; }
    public List<LibraryBook> Books { get; private set; } = [];
    public SyncedSettings? Shared { get; private set; }
    public TagList? Tags { get; private set; }
    public LibraryLists? Lists { get; private set; }

    /// <summary>
    /// Raised on the UI thread when books or their records change. The flag is true when books
    /// came or went; otherwise only the books listed changed (their objects are kept, with new
    /// records), so the library can redraw just those.
    /// </summary>
    public event Action<bool, IReadOnlyCollection<LibraryBook>>? Changed;

    readonly DispatcherQueue dispatcher;
    FileSystemWatcher? recordWatcher, folderWatcher, coverWatcher;

    /// <summary>Raised on a background thread when a synced cover file changes or finishes downloading.</summary>
    public event Action<string>? CoverFileChanged;
    Timer? debounce;
    DateTime? firstPending;
    bool rescanFolder;
    /// <summary>A reload after a change to the files is under way (UI thread only).</summary>
    bool reloading;

    Library(AppSettings settings, RecordStore store, string folder, string dataRoot, DispatcherQueue dispatcher)
    {
        Settings = settings;
        Store = store;
        Folder = folder;
        DataRoot = dataRoot;
        this.dispatcher = dispatcher;
        DeviceId = DeviceIdentity.Current(Path.Combine(AppSettings.Directory, "device-id"));
        writer = Writers.GetOrAdd(store.Root, _ => new Lazy<RecordWriter>(() =>
            new RecordWriter(store.Write, Path.Combine(AppSettings.Directory, "Unsaved", store.Info.LibraryId), Log.Error))).Value;
    }

    // MARK: Saving

    /// <summary>
    /// One writer for each library's records, kept while the app runs: changes still on their way
    /// when a library closes are written all the same, and stay in order if it opens again.
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<RecordWriter>> Writers = new(StringComparer.OrdinalIgnoreCase);

    readonly RecordWriter writer;

    /// <summary>Writes a book's changes now (its window was left or closed), still in the background.</summary>
    public void FlushSaves(LibraryBook book) => Own(book).writer.Flush(book.BookId);

    /// <summary>
    /// Writes everything waiting, in every library, and waits for it (before a backup, and as the
    /// app closes). What iCloud won't take in time is written the next time the app runs.
    /// </summary>
    public static Task FinishSavesAsync(TimeSpan timeout)
    {
        Task history;
        lock (historyLock) history = historyWrites;
        return Task.WhenAll(Writers.Values.Select(w => (Task)w.Value.FinishAsync(timeout)).Append(Task.WhenAny(history, Task.Delay(timeout))));
    }

    /// <summary>After a backup was restored over the records.</summary>
    public static void ForgetSaved()
    {
        foreach (var w in Writers.Values) w.Value.Forget();
    }

    /// <summary>Opens the library in the settings (or All Libraries), matching it to the shared data on first use.</summary>
    public static Library Open(AppSettings settings, DispatcherQueue dispatcher)
    {
        if (settings.IsAllLibraries) return OpenAll(settings, dispatcher);
        var place = settings.CurrentPlace()!;
        var library = OpenPlace(settings, place, dispatcher);
        settings.LibraryFolderName = place.FolderName;
        settings.LibrarySourceKey = place.SourceKey;
        settings.Save();
        return library;
    }

    /// <summary>Opens one library of this PC's list.</summary>
    static Library OpenPlace(AppSettings settings, LibraryPlace place, DispatcherQueue dispatcher)
    {
        var dataRoot = settings.DataRoot!;
        var folder = place.Folder;
        if (place.FolderName is null)
        {
            var match = LibraryMatcher.Match(dataRoot, folder);
            place.FolderName = match?.FolderName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            place.SourceKey = match?.SourceKey;
            settings.Save();
        }
        var store = RecordStore.Open(dataRoot, place.FolderName, place.SourceKey);
        var library = new Library(settings, store, folder, dataRoot, dispatcher) { Name = place.Name };
        if (place is { Network: { Downloads: true } network, Id: { } id })
        {
            library.Network = network;
            library.Remote = network.Client(Credentials.Read(id));
            Directory.CreateDirectory(folder);
        }
        else if (place.Network is { } smb)
        {
            library.Network = smb;
        }
        library.StartWatching();
        return library;
    }

    // MARK: All Libraries

    /// <summary>
    /// In All Libraries, the libraries shown together (each opened as on its own, watching its own
    /// folder and records); null for one library. Every change to a book goes to the library it
    /// belongs to (<see cref="Own"/>), as the iPad's All Libraries routes them.
    /// </summary>
    public IReadOnlyList<Library>? Parts { get; private set; }

    public bool IsAll => Parts is not null;

    /// <summary>This library, or each library in All Libraries.</summary>
    public IReadOnlyList<Library> Members => Parts ?? new[] { this };

    /// <summary>The library a book belongs to (itself unless this is All Libraries).</summary>
    public Library Own(LibraryBook book) => book.Owner is Library owner && !ReferenceEquals(owner, this) && IsAll ? owner : this;

    /// <summary>The library with this id in the data folder, among <see cref="Members"/>.</summary>
    public Library? Member(string libraryId) => Members.FirstOrDefault(m => m.LibraryId == libraryId);

    /// <summary>Opens every library on this PC that isn't hidden from All Libraries.</summary>
    static Library OpenAll(AppSettings settings, DispatcherQueue dispatcher)
    {
        var parts = new List<Library>();
        foreach (var place in settings.Libraries.Where(l => !settings.HiddenFromAll.Contains(l.Folder, StringComparer.OrdinalIgnoreCase)))
        {
            try { parts.Add(OpenPlace(settings, place, dispatcher)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"Opening {place.Name} for All Libraries", e); }
        }
        if (parts.Count == 0) throw new IOException("None of the libraries could be opened.");
        var all = new Library(settings, parts[0].Store, AppSettings.AllLibrariesFolder, settings.DataRoot!, dispatcher)
        {
            Name = "All Libraries",
            Parts = parts,
        };
        foreach (var part in parts)
        {
            part.Changed += (structural, changed) => all.Combine(structural, changed);
            part.DownloadProgress += (book, fraction) => all.DownloadProgress?.Invoke(book, fraction);
            part.CoverFileChanged += id => all.CoverFileChanged?.Invoke(id);
        }
        return all;
    }

    /// <summary>All Libraries' books, lists and tags, put together again after a library changed.</summary>
    void Combine(bool structural, IReadOnlyCollection<LibraryBook> changed)
    {
        if (Parts is not { } parts) return;
        if (structural || Books.Count == 0)
        {
            var several = parts.Count > 1;
            foreach (var part in parts)
                foreach (var book in part.Books) book.FolderPrefix = several ? part.Name : null;
            Books = parts.SelectMany(p => p.Books).ToList();
        }
        CombineLists();
        Shared = parts[0].Shared;
        PendingDownloads = parts.Sum(p => p.PendingDownloads);
        var errors = parts.Select(p => p.NetworkError).OfType<string>().ToList();
        NetworkError = errors.Count == 0 ? null : string.Join(" ", errors);
        catalog = null;
        RaiseChanged(structural, changed);
    }

    /// <summary>Which library each list is kept in, so a change to it goes there.</summary>
    readonly Dictionary<string, Library> listOwners = [];

    void CombineLists()
    {
        if (Parts is not { } parts) return;
        listOwners.Clear();
        LibraryLists? lists = null;
        TagList? tags = null;
        foreach (var part in parts)
        {
            if (part.Lists is { } l)
            {
                foreach (var entry in l.Entries) listOwners.TryAdd(entry.Key, part);
                lists = lists is null ? new LibraryLists((System.Text.Json.Nodes.JsonObject)l.Json.DeepClone()) : lists.Merged(l);
            }
            if (part.Tags is { } t) tags = tags is null ? new TagList((System.Text.Json.Nodes.JsonObject)t.Json.DeepClone()) : tags.Merged(t);
        }
        Lists = lists;
        Tags = tags;
    }

    /// <summary>The library a list is kept in (in All Libraries), else this one.</summary>
    Library ListOwner(string id) => IsAll && listOwners.TryGetValue(id, out var owner) ? owner : this;

    /// <summary>A new list goes into the library of its first book, else the first library shown, as on the iPad.</summary>
    Library NewListOwner(IEnumerable<string> bookIds)
    {
        if (Parts is not { } parts) return this;
        var first = bookIds.FirstOrDefault();
        return (first is null ? null : Book(first)) is { } book ? Own(book) : parts[0];
    }

    // MARK: Network libraries (WebDAV, SMB, Komga, Kavita)

    /// <summary>The server of a WebDAV, SMB, Komga or Kavita library; null for a folder on this PC.</summary>
    public NetworkSource? Network { get; private set; }

    /// <summary>
    /// The client of a library whose books are listed from a server and downloaded when opened
    /// (WebDAV, Komga, Kavita). Null for folders on this PC and SMB shares, which Windows reads itself.
    /// </summary>
    public IRemoteFileClient? Remote { get; private set; }

    /// <summary>The library's name as Settings shows it.</summary>
    public string? Name { get; private set; }

    /// <summary>Why the server couldn't be listed the last time, or null.</summary>
    public string? NetworkError { get; set; }

    RemoteListing? listing;
    readonly Dictionary<string, Task> downloads = [];

    /// <summary>Raised on the UI thread as a book downloads (0…1), and with null once it is done or failed.</summary>
    public event Action<LibraryBook, double?>? DownloadProgress;

    /// <summary>Whether the book's file is on this PC: downloaded from its server, or not just a placeholder in iCloud.</summary>
    public bool IsDownloaded(LibraryBook book) => Own(book) is var o && o != this ? o.IsDownloaded(book) : Remote is null
        ? !CloudFiles.IsCloudOnly(book.File.FullPath)
        : RemoteMirror.IsDownloaded(book.File.FullPath, book.File.Format, book.File.Size);

    public bool IsDownloading(LibraryBook book) => Own(book) is var o && o != this ? o.IsDownloading(book) : downloads.ContainsKey(book.BookId);

    /// <summary>Whether the book comes from a server (and so can be downloaded or removed from this PC).</summary>
    public bool IsFromServer(LibraryBook book) => Own(book).Remote is not null;

    /// <summary>The book's path on its server.</summary>
    string ServerPath(LibraryBook book) => listing?.ServerPath(book.File.RelativePath) ?? book.File.RelativePath;

    /// <summary>Downloads a network library's book if it isn't on this PC yet. Throws with a message a person can act on.</summary>
    public Task EnsureDownloadedAsync(LibraryBook book)
    {
        if (Own(book) is var o && o != this) return o.EnsureDownloadedAsync(book);
        if (Remote is not { } remote || IsDownloaded(book)) return Task.CompletedTask;
        if (downloads.TryGetValue(book.BookId, out var running)) return running;
        var progress = new Progress<double>(fraction => DownloadProgress?.Invoke(book, fraction));
        var task = Task.Run(() => RemoteMirror.DownloadAsync(remote, ServerPath(book), book.File.Format, book.File.FullPath, progress, closing.Token));
        downloads[book.BookId] = task;
        DownloadProgress?.Invoke(book, 0);
        return Finish();

        async Task Finish()
        {
            try { await task; }
            finally
            {
                downloads.Remove(book.BookId);
                DownloadProgress?.Invoke(book, null);
                RaiseChanged(false, new[] { book });
            }
        }
    }

    /// <summary>Downloads several books, one after another (errors are logged and the rest go on).</summary>
    public async Task DownloadAsync(IEnumerable<LibraryBook> books)
    {
        foreach (var book in books.ToList())
        {
            if (closing.IsCancellationRequested) return;
            try { await EnsureDownloadedAsync(book); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Error($"Downloading {book.File.RelativePath}", e); }
        }
    }

    /// <summary>Frees the space a network library's downloaded books take on this PC.</summary>
    public void RemoveDownloads(IEnumerable<LibraryBook> books)
    {
        if (IsAll)
        {
            foreach (var group in books.GroupBy(Own)) group.Key.RemoveDownloads(group);
            return;
        }
        if (Remote is null) return;
        var changed = new List<LibraryBook>();
        foreach (var book in books)
        {
            if (IsDownloading(book) || ReaderWindow.IsOpen(book.BookId)) continue;
            try
            {
                RemoteMirror.Remove(book.File.FullPath);
                changed.Add(book);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"Removing {book.File.RelativePath}", e); }
        }
        if (changed.Count > 0) RaiseChanged(false, changed);
    }

    /// <summary>
    /// Runs <paramref name="read"/> on the book's file. A network library's book that isn't
    /// downloaded is fetched into a scratch file for it and deleted after (for its cover).
    /// </summary>
    public async Task<T?> WithBookFileAsync<T>(LibraryBook book, Func<ScannedBook, Task<T?>> read)
    {
        if (Own(book) is var o && o != this) return await o.WithBookFileAsync(book, read);
        if (Remote is not { } remote || IsDownloaded(book)) return await read(book.File);
        var scratch = Path.Combine(AppSettings.Directory, "Scratch", $"{Guid.NewGuid():N}{Path.GetExtension(book.File.FullPath)}");
        try
        {
            await RemoteMirror.DownloadAsync(remote, ServerPath(book), book.File.Format, scratch, null, closing.Token);
            return await read(book.File with { FullPath = scratch });
        }
        finally
        {
            try { RemoteMirror.Remove(scratch); } catch (IOException) { }
        }
    }

    /// <summary>A Komga or Kavita book's cover from the server; null for other libraries or when the server has none.</summary>
    public async Task<byte[]?> ServerCoverAsync(LibraryBook book)
    {
        if (Own(book) is var o && o != this) return await o.ServerCoverAsync(book);
        if (Remote is not IComicServerClient server) return null;
        try { return await server.CoverAsync(ServerPath(book), closing.Token); }
        catch (Exception e) when (e is RemoteException or HttpRequestException) { return null; }
    }

    string ListingCache => Path.Combine(Folder, ".listing.json");

    /// <summary>Lists the server's books; when it can't be reached, the last listing is used, so the library still shows.</summary>
    async Task<(List<ScannedBook> Books, IReadOnlyDictionary<string, ServerProgress> Progress)> ListServerAsync(IRemoteFileClient remote)
    {
        try
        {
            var found = await RemoteScanner.ScanAsync(remote, Folder, cancel: closing.Token);
            listing = found;
            NetworkError = null;
            var progress = (remote as IComicServerClient)?.ServerProgress ?? new Dictionary<string, ServerProgress>();
            _ = Task.Run(() => SaveListing(found));
            return (found.Books, progress);
        }
        catch (Exception e) when (e is not OperationCanceledException || !closing.IsCancellationRequested)
        {
            NetworkError = $"Couldn't reach “{Name}”: {e.Message}";
            Log.Error("Listing the server", e);
            listing ??= LoadListing();
            return (listing?.Books ?? files, new Dictionary<string, ServerProgress>());
        }
    }

    sealed record CachedBook(string Path, BookFormat Format, long? Size, DateTimeOffset? Modified, string? ServerPath);

    void SaveListing(RemoteListing found)
    {
        try
        {
            var books = found.Books.Select(b => new CachedBook(b.RelativePath, b.Format, b.Size, b.Modified,
                found.ServerPaths.GetValueOrDefault(b.RelativePath))).ToList();
            AtomicFile.Write(ListingCache, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(books));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Saving the server's listing", e); }
    }

    RemoteListing? LoadListing()
    {
        try
        {
            if (!File.Exists(ListingCache)) return null;
            var books = System.Text.Json.JsonSerializer.Deserialize<List<CachedBook>>(File.ReadAllBytes(ListingCache)) ?? [];
            var result = new RemoteListing([], []);
            foreach (var b in books)
            {
                result.Books.Add(new ScannedBook(RemoteScanner.MirrorPath(Folder, b.Path), b.Path, b.Format, b.Size, b.Modified));
                if (b.ServerPath is { } server) result.ServerPaths[b.Path] = server;
            }
            return result;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    List<ScannedBook> files = [];

    /// <summary>Records iCloud is still downloading; 0 when everything is here.</summary>
    public int PendingDownloads { get; private set; }

    Task? downloading;
    readonly CancellationTokenSource closing = new();

    /// <summary>
    /// Scans the folder and reads the records (off the UI thread). The books show at once; records
    /// iCloud has not downloaded yet are fetched in the background, and the library fills in as
    /// they arrive.
    /// </summary>
    /// <param name="scanFolder">Look for books that came or went, too.</param>
    /// <param name="onlyIfChanged">Say nothing when the files hold what is already shown (this PC's own saves, mostly).</param>
    public async Task ReloadAsync(bool scanFolder = true, bool onlyIfChanged = false)
    {
        if (Parts is { } parts)
        {
            await Task.WhenAll(parts.Select(p => p.ReloadAsync(scanFolder)));
            Combine(true, Array.Empty<LibraryBook>());
            return;
        }
        IReadOnlyDictionary<string, ServerProgress> serverProgress = new Dictionary<string, ServerProgress>();
        if (scanFolder || files.Count == 0)
        {
            if (Remote is { } remote) (files, serverProgress) = await ListServerAsync(remote);
            else files = await Task.Run(() => LibraryScanner.Scan(Folder));
            if (Books.Count == 0)
            {
                // First load: show the books before their records are read.
                Books = LibraryBooks.Join(files, []);
                foreach (var book in Books) book.Owner = this;
                catalog = null;
                RaiseChanged(true, Array.Empty<LibraryBook>());
            }
        }
        var cloudOnly = new List<string>();
        var scanned = files;
        var (books, shared, tags, lists) = await Task.Run(() =>
            (LibraryBooks.Join(scanned, serverProgress.Count == 0
                    ? Store.ConsolidatedRecords(cloudOnly)
                    : ServerProgressSync.Apply(serverProgress, Store.ConsolidatedRecords(cloudOnly), Store, scanned)),
             RecordStore.ReadSettings(DataRoot),
             Store.ReadTagList(),
             Store.ReadLists()));
        var othersChanged = PendingDownloads != cloudOnly.Count
            || !SyncJson.DeepEquals(Shared?.Json, shared?.Json)
            || !SyncJson.DeepEquals(Tags?.Json, tags.Json)
            || !SyncJson.DeepEquals(Lists?.Json, lists.Json);
        // Kept as they are when equal, so nothing worked out from them is worked out again.
        if (othersChanged) (Shared, Tags, Lists) = (shared, tags, lists);
        ApplyNameRules();
        PendingDownloads = cloudOnly.Count;
        // Keep each book's object, so windows showing it stay in step; note whose record changed.
        var old = Books.ToDictionary(b => b.BookId);
        var changed = new List<LibraryBook>();
        var merged = new List<LibraryBook>(books.Count);
        foreach (var book in books)
        {
            // This PC's changes that weren't written yet when the files were read.
            var record = writer.WithChanges(book.BookId, book.Record);
            if (!ReferenceEquals(record, book.Record)) book.Record = record;
            if (old.TryGetValue(book.BookId, out var existing) && existing.File.RelativePath == book.File.RelativePath)
            {
                if (!ReferenceEquals(existing.Record, record)
                    && (existing.Record is null || record is null || !existing.Record.SameAs(record)))
                {
                    existing.Record = record;
                    changed.Add(existing);
                }
                merged.Add(existing);
            }
            else
            {
                merged.Add(book);
            }
        }
        var structural = merged.Count != Books.Count || merged.Where((b, i) => !ReferenceEquals(b, Books[i])).Any();
        foreach (var book in merged) book.Owner = this;
        Books = merged;
        if (structural || othersChanged || changed.Count > 0 || !onlyIfChanged)
        {
            catalog = null;
            RaiseChanged(structural, changed);
        }
        if (cloudOnly.Count > 0 && downloading is null) downloading = DownloadAsync(cloudOnly);
    }

    async Task DownloadAsync(List<string> paths)
    {
        Log.Info($"Downloading {paths.Count} records from iCloud");
        var lastReload = DateTime.UtcNow;
        try
        {
            await CloudFiles.DownloadAsync(paths, done =>
            {
                // Show what has arrived every few seconds.
                if (DateTime.UtcNow - lastReload < TimeSpan.FromSeconds(4)) return;
                lastReload = DateTime.UtcNow;
                dispatcher.TryEnqueue(async () => await ReloadAsync(false));
            }, closing.Token);
        }
        catch (OperationCanceledException) { return; }
        downloading = null;
        Log.Info("Records downloaded");
        dispatcher.TryEnqueue(async () => await ReloadAsync(false));
    }

    void StartWatching()
    {
        recordWatcher = new FileSystemWatcher(Store.BooksDirectory, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        recordWatcher.Changed += (_, _) => Schedule(false);
        recordWatcher.Created += (_, _) => Schedule(false);
        recordWatcher.Renamed += (_, _) => Schedule(false);
        recordWatcher.Deleted += (_, _) => Schedule(false);
        recordWatcher.EnableRaisingEvents = true;
        // A server's books are listed from the server (on open and Refresh), not from the downloads folder.
        if (Remote is null)
        {
            try
            {
                folderWatcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                folderWatcher.Created += (_, _) => Schedule(true);
                folderWatcher.Deleted += (_, _) => Schedule(true);
                folderWatcher.Renamed += (_, _) => Schedule(true);
                folderWatcher.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is ArgumentException or IOException or PlatformNotSupportedException)
            {
                // A network share that can't be watched (or isn't reachable): Refresh looks again.
                Log.Error("Watching the library folder", e);
            }
        }
        coverWatcher = new FileSystemWatcher(Store.CoversDirectory, "*.jpg")
        {
            // Attributes: iCloud clears the placeholder attributes when a download finishes.
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
        };
        void Cover(string? name)
        {
            if (Path.GetFileName(name) is { Length: > 0 } file) CoverFileChanged?.Invoke(file.Split('.')[0]);
        }
        coverWatcher.Changed += (_, e) => Cover(e.Name);
        coverWatcher.Created += (_, e) => Cover(e.Name);
        coverWatcher.Renamed += (_, e) => Cover(e.Name);
        coverWatcher.Deleted += (_, e) => Cover(e.Name);
        coverWatcher.EnableRaisingEvents = true;
    }

    /// <summary>Waits for a burst of changes (iCloud writes many files at once) to settle, then reloads.</summary>
    void Schedule(bool scan)
    {
        lock (this)
        {
            rescanFolder |= scan;
            debounce?.Dispose();
            var now = DateTime.UtcNow;
            firstPending ??= now;
            var wait = TimeSpan.FromSeconds(Math.Min(1.5, Math.Max(0.25, 5 - (now - firstPending.Value).TotalSeconds)));
            debounce = new Timer(_ =>
            {
                dispatcher.TryEnqueue(async () =>
                {
                    // One at a time, or they pile up while iCloud is slow to hand files over.
                    if (reloading) { Schedule(false); return; }
                    bool rescan;
                    lock (this) { rescan = rescanFolder; rescanFolder = false; firstPending = null; }
                    reloading = true;
                    try { await ReloadAsync(rescan, onlyIfChanged: true); }
                    finally { reloading = false; }
                });
            }, null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    // MARK: Queries

    /// <summary>In-progress books, newest read first.</summary>
    public List<LibraryBook> ContinueReading() =>
        Books.Where(b => b.IsInProgress)
            .OrderByDescending(b => b.LastReadAt ?? DateTimeOffset.MinValue)
            .ToList();

    /// <summary>
    /// For each series with a volume Read or Reading: the volume part-way through (the one read
    /// last, if several), else the first unread volume after the last one read; ordered by when
    /// the series was last read. The same as the iPad's Up Next. Series hidden with Not
    /// Interested stay out until a volume of them is read again.
    /// </summary>
    public List<LibraryBook> UpNext()
    {
        var hidden = Settings.UpNextHidden;
        var found = new List<(LibraryBook Book, DateTimeOffset Last)>();
        foreach (var group in Books.GroupBy(b => b.Series.ToLowerInvariant()))
        {
            // Only series with something read need sorting.
            if (!group.Any(b => b.Latest is not null)) continue;
            var members = InReadingOrder(group);
            if (members.Count < 2) continue;
            DateTimeOffset? lastRead = null;
            LibraryBook? reading = null;
            var lastFinished = -1;
            for (var i = 0; i < members.Count; i++)
            {
                var book = members[i];
                if (book.LastReadAt is { } date && date > (lastRead ?? DateTimeOffset.MinValue)) lastRead = date;
                if (book.IsFinished) lastFinished = i;
                else if (book.IsInProgress && (book.LastReadAt ?? DateTimeOffset.MinValue) >= (reading?.LastReadAt ?? DateTimeOffset.MinValue)) reading = book;
            }
            if (reading is null && lastFinished < 0) continue;
            var last = lastRead ?? DateTimeOffset.MinValue;
            if (hidden.TryGetValue(group.Key, out var hiddenAt) && last <= hiddenAt) continue;
            var next = reading ?? members.Skip(lastFinished + 1).FirstOrDefault(b => b.Latest is null);
            if (next is not null) found.Add((next, last));
        }
        return found.OrderByDescending(f => f.Last).Select(f => f.Book).ToList();
    }

    /// <summary>The next unread volumes of series in progress, for the Up Next shelf (ones part-way through are in Continue Reading).</summary>
    public List<LibraryBook> UpNextUnread() => UpNext().Where(b => b.Latest is null).ToList();

    /// <summary>Hides a series from Up Next until a volume of it is read again (kept on this PC, as on the iPad).</summary>
    public void HideFromUpNext(string series)
    {
        Settings.UpNextHidden[series.ToLowerInvariant()] = DateTimeOffset.UtcNow;
        Settings.Save();
    }

    /// <summary>A series' volumes in reading order: by number, then by title.</summary>
    public static List<LibraryBook> InReadingOrder(IEnumerable<LibraryBook> books) => LibraryCatalog.InReadingOrder(books);

    // MARK: Series, authors, publishers

    (List<BookGroup> Series, List<BookGroup> Authors, List<BookGroup> Publishers)? catalog;

    (List<BookGroup> Series, List<BookGroup> Authors, List<BookGroup> Publishers) Catalog =>
        catalog ??= (LibraryCatalog.Series(Books), LibraryCatalog.Authors(Books), LibraryCatalog.Publishers(Books));

    public List<BookGroup> SeriesGroups => Catalog.Series;
    public List<BookGroup> AuthorGroups => Catalog.Authors;
    public List<BookGroup> PublisherGroups => Catalog.Publishers;

    /// <summary>Works the groups out again (after an edit to a book's series, authors or publisher).</summary>
    public void InvalidateCatalog() => catalog = null;

    /// <summary>Goes up with every change to the books, so views can keep what they worked out until it does.</summary>
    public int Version { get; private set; }

    void RaiseChanged(bool structural, IReadOnlyCollection<LibraryBook> changed)
    {
        Version++;
        Changed?.Invoke(structural, changed);
    }

    /// <summary>Most recently read books (in-progress or finished), for the Resume button.</summary>
    public List<LibraryBook> RecentBooks(int limit = 8) =>
        Books.Where(b => b.Latest is not null)
            .OrderByDescending(b => b.LastReadAt ?? DateTimeOffset.MinValue)
            .Take(limit)
            .ToList();

    /// <summary>All tag names in use across the library and tags.json, with book counts.</summary>
    public List<(string Name, int Count)> TagSummary()
    {
        var counts = new Dictionary<string, (string Name, int Count)>(StringComparer.OrdinalIgnoreCase);
        if (Tags is not null)
        {
            foreach (var name in Tags.Names)
                counts[name] = (name, 0);
        }
        foreach (var book in Books)
        {
            foreach (var tag in book.Tags)
            {
                if (counts.TryGetValue(tag, out var existing))
                    counts[tag] = (existing.Name, existing.Count + 1);
                else
                    counts[tag] = (tag, 1);
            }
        }
        return counts.Values.OrderBy(t => t.Name, NaturalSortKey.Comparer).ToList();
    }

    /// <summary>Books belonging to a reading list, in list order.</summary>
    public List<LibraryBook> ReadingListBooks(string listId)
    {
        var entry = Lists?.Shown.FirstOrDefault(l => l.Id == listId);
        if (entry?.BookIds is null) return [];
        var byId = Books.ToDictionary(b => b.BookId);
        var result = new List<LibraryBook>();
        foreach (var id in entry.BookIds)
            if (byId.TryGetValue(id, out var book)) result.Add(book);
        return result;
    }

    /// <summary>Smart lists, in sidebar order.</summary>
    public List<LibraryLists.Entry> SmartLists => Lists?.Shown.Where(l => l.Kind == "smart").ToList() ?? [];

    /// <summary>Reading lists, in sidebar order.</summary>
    public List<LibraryLists.Entry> ReadingLists => Lists?.Shown.Where(l => l.Kind == "reading").ToList() ?? [];

    /// <summary>Saves the filter as a new smart list (lists.json, synced). Returns its id.</summary>
    public string SaveSmartList(string name, LibraryFilter filter, string? sort = null, bool? ascending = null)
    {
        if (Parts is { } parts)
        {
            var made = parts[0].SaveSmartList(name, filter, sort, ascending);
            CombineLists();
            return made;
        }
        var id = Guid.NewGuid().ToString().ToUpperInvariant();
        Lists = Store.UpdateLists(lists =>
        {
            var position = lists.Shown.Where(l => l.Kind == "smart").Select(l => l.Position).DefaultIfEmpty(0).Max() + 1;
            lists.Put(new LibraryLists.Entry
            {
                Id = id, Name = name, Kind = "smart", Filter = filter.ToJson(), Sort = sort, Ascending = ascending,
                Position = position, UpdatedAt = DateTimeOffset.UtcNow,
            });
        });
        return id;
    }

    /// <summary>A new reading list (lists.json, synced) holding the books given. Returns its id.</summary>
    public string CreateReadingList(string name, IEnumerable<string> bookIds)
    {
        if (IsAll)
        {
            var ids = bookIds.ToList();
            var made = NewListOwner(ids).CreateReadingList(name, ids);
            CombineLists();
            return made;
        }
        var id = Guid.NewGuid().ToString().ToUpperInvariant();
        Lists = Store.UpdateLists(lists =>
        {
            var position = lists.Shown.Where(l => l.Kind == "reading").Select(l => l.Position).DefaultIfEmpty(0).Max() + 1;
            lists.Put(new LibraryLists.Entry
            {
                Id = id, Name = name, Kind = "reading", BookIds = bookIds.Distinct().ToList(),
                Position = position, UpdatedAt = DateTimeOffset.UtcNow,
            });
        });
        return id;
    }

    /// <summary>Adds books to the end of a reading list (ones already in it stay where they are).</summary>
    public void AddToReadingList(string id, IEnumerable<string> bookIds) => ChangeList(id, entry =>
    {
        var ids = entry.BookIds ?? [];
        foreach (var bookId in bookIds) if (!ids.Contains(bookId)) ids.Add(bookId);
        entry.BookIds = ids;
    });

    public void RemoveFromReadingList(string id, IEnumerable<string> bookIds)
    {
        var gone = bookIds.ToHashSet();
        ChangeList(id, entry => entry.BookIds = (entry.BookIds ?? []).Where(b => !gone.Contains(b)).ToList());
    }

    public void RenameList(string id, string name) => ChangeList(id, entry => entry.Name = name);

    public void MoveList(string id, int offset)
    {
        if (ListOwner(id) is var owner && owner != this)
        {
            owner.MoveList(id, offset);
            CombineLists();
            return;
        }
        Lists = Store.UpdateLists(lists => lists.Move(id, offset, DateTimeOffset.UtcNow));
    }

    /// <summary>Moves books within a reading list to just before <paramref name="beforeBookId"/> (null for the end).</summary>
    public void MoveInReadingList(string id, IReadOnlyCollection<string> bookIds, string? beforeBookId) => ChangeList(id, entry =>
    {
        var ids = entry.BookIds ?? [];
        var moving = ids.Where(bookIds.Contains).ToList();
        ids.RemoveAll(moving.Contains);
        var at = beforeBookId is null ? ids.Count : ids.IndexOf(beforeBookId);
        ids.InsertRange(at < 0 ? ids.Count : at, moving);
        entry.BookIds = ids;
    });

    /// <summary>A smart list's new rules.</summary>
    public void UpdateSmartList(string id, LibraryFilter filter) => ChangeList(id, entry => entry.Filter = filter.ToJson());

    public void ChangeSmartList(string id, Action<LibraryLists.Entry> change) => ChangeList(id, change);

    void ChangeList(string id, Action<LibraryLists.Entry> change)
    {
        if (ListOwner(id) is var owner && owner != this)
        {
            owner.ChangeList(id, change);
            CombineLists();
            return;
        }
        Lists = Store.UpdateLists(lists =>
        {
            if (lists.Shown.FirstOrDefault(l => l.Id == id) is not { } entry) return;
            change(entry);
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            lists.Put(entry);
        });
    }

    /// <summary>Deletes a list everywhere (it keeps a deleted entry so older copies can't bring it back).</summary>
    public void DeleteList(string id)
    {
        if (ListOwner(id) is var owner && owner != this)
        {
            owner.DeleteList(id);
            CombineLists();
            return;
        }
        Lists = Store.UpdateLists(lists =>
        {
            if (lists.Shown.FirstOrDefault(l => l.Id == id) is not { } entry) return;
            entry.Deleted = true;
            entry.BookIds = null;
            entry.Filter = null;
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            lists.Put(entry);
        });
    }

    // MARK: Shared settings (settings.json)

    JsonNode? nameRulesJson;

    /// <summary>Reads books' series and numbers with the file name rules from the shared settings.</summary>
    void ApplyNameRules()
    {
        var json = Shared?.Values("fileNames")?["fileNameRules"];
        if (JsonNode.DeepEquals(json, nameRulesJson) && LibraryBook.NameRules is not null) return;
        nameRulesJson = json?.DeepClone();
        LibraryBook.NameRules = FileNameRules.From(json);
        catalog = null;
    }

    /// <summary>Reads the file name rules again after they changed here.</summary>
    public void RefreshNameRules()
    {
        ApplyNameRules();
        catalog = null;
        RaiseChanged(true, Array.Empty<LibraryBook>());
    }

    /// <summary>A value from a shared settings group.</summary>
    public JsonNode? SharedValue(string group, string key) => Shared?.Values(group)?[key];

    /// <summary>
    /// Changes one shared settings group (the iPad's SettingsSync groups) and writes it to
    /// settings.json, so the change reaches every device. A group is replaced as a whole, so
    /// its other values are kept.
    /// </summary>
    public void SetShared(string group, Action<JsonObject> change)
    {
        if (Parts is { } parts)
        {
            // One settings file for every library: each keeps its copy in step.
            foreach (var part in parts) part.SetShared(group, change);
            Shared = parts[0].Shared;
            return;
        }
        var values = (Shared?.Values(group)?.DeepClone() as JsonObject) ?? new JsonObject();
        change(values);
        if (Shared?.Values(group) is { } before && JsonNode.DeepEquals(before, values)) return;
        var changes = new SyncedSettings();
        changes.SetGroup(group, values, DateTimeOffset.UtcNow);
        try
        {
            Shared = RecordStore.WriteSettings(DataRoot, changes);
        }
        catch (IOException e)
        {
            Log.Error("Saving shared settings", e);
        }
    }

    // MARK: Reading history

    ReadingHistoryStore? history;
    public ReadingHistoryStore History => history ??= new ReadingHistoryStore(DataRoot);

    /// <summary>This library's id in the data folder (Libraries/&lt;id&gt;).</summary>
    public string LibraryId => Store.Info.LibraryId;

    /// <summary>The name other devices show for this PC in the stats.</summary>
    public const string DeviceName = "Windows PC";

    /// <summary>Saves a reading session to this PC's history file (off the UI thread, one at a time).</summary>
    public void SaveSession(ReadingSession session)
    {
        var store = History;
        var device = DeviceId;
        lock (historyLock)
        {
            historyWrites = historyWrites.ContinueWith(_ =>
            {
                // iCloud can hold the file for a while: try a few times, waiting in between.
                for (var wait = 1; ; wait *= 4)
                {
                    try { store.Save(session, device, DeviceName); return; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        if (wait > 16) { Log.Error("Saving reading history", e); return; }
                        Thread.Sleep(TimeSpan.FromSeconds(wait));
                    }
                }
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Deletes sessions from the history on every device.</summary>
    public Task DeleteSessionsAsync(IReadOnlyCollection<string> ids)
    {
        var store = History;
        var device = DeviceId;
        lock (historyLock)
        {
            historyWrites = historyWrites.ContinueWith(_ =>
            {
                try { store.Delete(ids, device, DeviceName, DateTimeOffset.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Deleting reading history", e); }
            }, TaskScheduler.Default);
            return historyWrites;
        }
    }

    /// <summary>Every device's history, after any save still under way.</summary>
    public async Task<(List<ReadingSession> Sessions, Dictionary<string, string> DeviceNames)> LoadHistoryAsync()
    {
        Task pending;
        lock (historyLock) pending = historyWrites;
        await pending;
        var store = History;
        return await Task.Run(store.Load);
    }

    static readonly object historyLock = new();
    static Task historyWrites = Task.CompletedTask;

    // MARK: Changes from this PC

    /// <summary>
    /// Applies a change to a book's record and shows it at once. It is written (merged with the
    /// copy on disk) in the background a moment later, together with any change that follows.
    /// </summary>
    public void Update(LibraryBook book, Action<BookRecord> change)
    {
        if (Own(book) is var o && o != this) { o.Update(book, change); return; }
        var record = LibraryBooks.RecordFor(book);
        change(record);
        book.Record = record;
        writer.Queue(record);
        RaiseChanged(false, new[] { book });
    }

    /// <summary>Changes many books' records, with one Changed for them all.</summary>
    public void UpdateMany(IEnumerable<LibraryBook> books, Action<LibraryBook, BookRecord> change)
    {
        if (IsAll)
        {
            foreach (var group in books.GroupBy(Own).ToList()) group.Key.UpdateMany(group, change);
            catalog = null;
            return;
        }
        var changed = new List<LibraryBook>();
        foreach (var book in books)
        {
            var record = LibraryBooks.RecordFor(book);
            change(book, record);
            book.Record = record;
            writer.Queue(record);
            changed.Add(book);
        }
        if (changed.Count == 0) return;
        catalog = null;
        RaiseChanged(false, changed);
    }

    // MARK: Online lookup (#173, #174)

    /// <summary>The lookup preferences, kept on this PC as the iPad keeps them on each device.</summary>
    public LookupSettings LookupSettings
    {
        get => KomaReader.Core.LookupSettings.From(Settings.OnlineLookup);
        set { Settings.OnlineLookup = value.ToJson(); Settings.Save(); }
    }

    /// <summary>Puts confirmed matches on the books (the synced <c>online</c> group).</summary>
    public void ApplyOnlineMatches(IReadOnlyDictionary<string, Online> matches)
    {
        var books = Books.Where(b => matches.ContainsKey(b.BookId)).ToList();
        UpdateMany(books, (book, record) => record.Online = matches[book.BookId]);
    }

    /// <summary>Takes the books' matches off, on every device (a dated empty group, so a new volume never inherits it).</summary>
    public void RemoveOnlineMatch(IEnumerable<LibraryBook> books)
    {
        var now = DateTimeOffset.UtcNow;
        UpdateMany(books, (_, record) => record.Online = new Online { UpdatedAt = now });
    }

    /// <summary>
    /// Gives books new to a matched series the series' match (Settings › Online Lookup › Match New
    /// Volumes, #174), worked out off the UI thread.
    /// </summary>
    public async Task MatchNewVolumesAsync()
    {
        if (!LookupSettings.MatchNewVolumes) return;
        var books = Books;
        if (!books.Any(b => b.Record?.Online is { IsMatched: true }) || !books.Any(b => b.Record?.Online is null)) return;
        var rules = LibraryBook.NameRules;
        var found = await Task.Run(() => LookupMatcher.InheritedMatches(
            books.Select(b => (b.BookId, b.Title, b.File.Folder, b.Record?.Online)), rules, DateTimeOffset.UtcNow));
        // Only books still unmatched: one may have been matched meanwhile.
        var still = found.Where(p => Books.FirstOrDefault(b => b.BookId == p.Key) is { } b && b.Record?.Online is null)
            .ToDictionary(p => p.Key, p => p.Value);
        if (still.Count > 0) ApplyOnlineMatches(still);
    }

    /// <summary>Saves the reading position, reached <paramref name="at"/> (now if left out).</summary>
    public void SaveProgress(LibraryBook book, int page, int pageCount, bool finished, DateTimeOffset? at = null)
    {
        if (Own(book) is var o && o != this) { o.SaveProgress(book, page, pageCount, finished, at); return; }
        var finishedElsewhere = false;
        Update(book, r => finishedElsewhere = r.SetProgress(DeviceId, page, pageCount, finished, at ?? DateTimeOffset.UtcNow));
        // Komga and Kavita hear about it too, as from the iPad.
        if (Remote is IComicServerClient server)
        {
            var path = ServerPath(book);
            _ = Task.Run(() => server.PushProgressAsync(path, page, pageCount, finished || finishedElsewhere));
        }
    }

    public void SetFavorite(LibraryBook book, bool favorite) => Update(book, r =>
    {
        var flags = r.Flags ?? new Flags();
        flags.Favorite = favorite;
        flags.UpdatedAt = DateTimeOffset.UtcNow;
        r.Flags = flags;
    });

    public void MarkRead(LibraryBook book)
    {
        var count = Math.Max(1, book.Latest?.Progress.PageCount ?? 1);
        SaveProgress(book, count - 1, count, finished: true);
    }

    public void MarkUnread(LibraryBook book) => Update(book, r => r.ResetProgress(DateTimeOffset.UtcNow));

    /// <summary>Changes the book's own reader options (left-out values follow Book Defaults).</summary>
    public void SetReaderOptions(LibraryBook book, Action<ReaderOptions> change) => Update(book, r =>
    {
        var options = r.ReaderOptions ?? new ReaderOptions();
        change(options);
        options.UpdatedAt = DateTimeOffset.UtcNow;
        r.ReaderOptions = options;
        // Older versions read the direction from here.
        if (options.Direction is { } direction)
        {
            var legacy = r.ReaderSettings ?? new ReaderSettings();
            legacy.Direction = direction;
            legacy.UpdatedAt = options.UpdatedAt;
            r.ReaderSettings = legacy;
        }
    });

    /// <summary>1 to 5 stars, or null to remove the rating.</summary>
    public void SetRating(LibraryBook book, int? stars) => Update(book, r =>
        r.Rating = new Rating { Value = stars, UpdatedAt = DateTimeOffset.UtcNow });

    /// <summary>The book's own tags, replaced as a whole (as the iPad's tag editor does).</summary>
    public void SetTags(LibraryBook book, IEnumerable<string> tags) => Update(book, r =>
        r.Tags = new TagsGroup { Value = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), UpdatedAt = DateTimeOffset.UtcNow });

    /// <summary>The user's edits to the book's data (Edit Info); the series, author and publisher groups follow.</summary>
    public void SetMetadata(LibraryBook book, Action<Metadata> change)
    {
        if (Own(book) is var o && o != this) { o.SetMetadata(book, change); catalog = null; return; }
        Update(book, r =>
        {
            var metadata = r.Metadata ?? new Metadata();
            change(metadata);
            metadata.UpdatedAt = DateTimeOffset.UtcNow;
            r.Metadata = metadata;
        });
        InvalidateCatalog();
    }

    /// <summary>Saves a cover edit and the cover made from it (covers/&lt;id&gt;.custom.jpg), as the iPad does.</summary>
    public void SaveCoverEdit(LibraryBook book, CoverEdit edit, byte[] jpeg)
    {
        if (Own(book) is var o && o != this) { o.SaveCoverEdit(book, edit, jpeg); return; }
        Store.WriteCover(jpeg, book.BookId, custom: true);
        edit.UpdatedAt = DateTimeOffset.UtcNow;
        Update(book, r => r.Cover = edit);
    }

    /// <summary>Back to the first page: the edited cover goes, on every device.</summary>
    public void ResetCover(LibraryBook book)
    {
        if (Own(book) is var o && o != this) { o.ResetCover(book); return; }
        Store.DeleteCover(book.BookId, custom: true);
        Update(book, r => r.Cover = new CoverEdit { Page = 0, UpdatedAt = DateTimeOffset.UtcNow });
    }

    /// <summary>Throws away every cover the book has (edited and shared default), so they are made again.</summary>
    public void RegenerateCover(LibraryBook book)
    {
        if (Own(book) is var o && o != this) { o.RegenerateCover(book); return; }
        Store.DeleteCover(book.BookId, custom: true);
        Store.DeleteCover(book.BookId, custom: false);
        Update(book, r => r.Cover = new CoverEdit { Page = 0, UpdatedAt = DateTimeOffset.UtcNow });
    }

    public void SetBookmarked(LibraryBook book, bool bookmarked) => Update(book, r =>
    {
        var flags = r.Flags ?? new Flags();
        flags.Bookmarked = bookmarked;
        flags.UpdatedAt = DateTimeOffset.UtcNow;
        r.Flags = flags;
    });

    public void SetPageBookmarks(LibraryBook book, IEnumerable<int> pages) => Update(book, r =>
        r.PageBookmarks = new PageBookmarks { Pages = pages.Distinct().Order().ToList(), UpdatedAt = DateTimeOffset.UtcNow });

    public void SetPageTable(LibraryBook book, PageTable table) => Update(book, r =>
    {
        table.Hidden = table.Hidden.Distinct().Order().ToList();
        table.Joined = table.Joined.Distinct().Order().ToList();
        table.Alone = table.Alone.Distinct().Order().ToList();
        table.UpdatedAt = DateTimeOffset.UtcNow;
        r.PageTable = table;
    });

    /// <summary>The current copy of a book (records are replaced on reload).</summary>
    public LibraryBook? Book(string bookId) => Books.FirstOrDefault(b => b.BookId == bookId);

    public void Dispose()
    {
        closing.Cancel();
        if (Parts is { } parts) foreach (var part in parts) part.Dispose();
        Remote?.Dispose();
        recordWatcher?.Dispose();
        folderWatcher?.Dispose();
        coverWatcher?.Dispose();
        debounce?.Dispose();
    }
}
