using System.Text.Json.Nodes;
using KomaReader.Core;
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

    Library(AppSettings settings, RecordStore store, string folder, string dataRoot, DispatcherQueue dispatcher)
    {
        Settings = settings;
        Store = store;
        Folder = folder;
        DataRoot = dataRoot;
        this.dispatcher = dispatcher;
        DeviceId = DeviceIdentity.Current(Path.Combine(AppSettings.Directory, "device-id"));
    }

    /// <summary>Opens the library in the settings, matching it to the shared data on first use.</summary>
    public static Library Open(AppSettings settings, DispatcherQueue dispatcher)
    {
        var dataRoot = settings.DataRoot!;
        var folder = settings.LibraryFolder!;
        if (settings.LibraryFolderName is null)
        {
            var match = LibraryMatcher.Match(dataRoot, folder);
            settings.LibraryFolderName = match?.FolderName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            settings.LibrarySourceKey = match?.SourceKey;
            settings.Save();
        }
        var store = RecordStore.Open(dataRoot, settings.LibraryFolderName, settings.LibrarySourceKey);
        var library = new Library(settings, store, folder, dataRoot, dispatcher);
        library.StartWatching();
        return library;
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
    public async Task ReloadAsync(bool scanFolder = true)
    {
        if (scanFolder || files.Count == 0)
        {
            files = await Task.Run(() => LibraryScanner.Scan(Folder));
            if (Books.Count == 0)
            {
                // First load: show the books before their records are read.
                Books = LibraryBooks.Join(files, []);
                Changed?.Invoke(true, Array.Empty<LibraryBook>());
            }
        }
        var cloudOnly = new List<string>();
        var (books, shared, tags, lists) = await Task.Run(() =>
            (LibraryBooks.Join(files, Store.ConsolidatedRecords(cloudOnly)),
             RecordStore.ReadSettings(DataRoot),
             Store.ReadTagList(),
             Store.ReadLists()));
        Shared = shared;
        Tags = tags;
        Lists = lists;
        PendingDownloads = cloudOnly.Count;
        // Keep each book's object, so windows showing it stay in step; note whose record changed.
        var old = Books.ToDictionary(b => b.BookId);
        var changed = new List<LibraryBook>();
        var merged = new List<LibraryBook>(books.Count);
        foreach (var book in books)
        {
            if (old.TryGetValue(book.BookId, out var existing) && existing.File.RelativePath == book.File.RelativePath)
            {
                if (!ReferenceEquals(existing.Record, book.Record))
                {
                    existing.Record = book.Record;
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
        Books = merged;
        Changed?.Invoke(structural, changed);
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
        folderWatcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
        folderWatcher.Created += (_, _) => Schedule(true);
        folderWatcher.Deleted += (_, _) => Schedule(true);
        folderWatcher.Renamed += (_, _) => Schedule(true);
        folderWatcher.EnableRaisingEvents = true;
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
            var wait = TimeSpan.FromSeconds(Math.Min(1.5, Math.Max(0, 5 - (now - firstPending.Value).TotalSeconds)));
            debounce = new Timer(_ =>
            {
                bool rescan;
                lock (this) { rescan = rescanFolder; rescanFolder = false; firstPending = null; }
                dispatcher.TryEnqueue(async () => await ReloadAsync(rescan));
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
    /// The next unread volume after the latest read/in-progress volume in each series or folder,
    /// matching the iPad's "Up Next" shelf.
    /// </summary>
    public List<LibraryBook> UpNext()
    {
        var results = new List<(LibraryBook Book, DateTimeOffset LastActivity)>();
        var groups = Books.GroupBy(b =>
            !string.IsNullOrWhiteSpace(b.Series) ? $"s:{b.Series!.Trim().ToLowerInvariant()}"
            : !string.IsNullOrEmpty(b.File.Folder) ? $"f:{b.File.Folder.ToLowerInvariant()}"
            : null);

        foreach (var group in groups)
        {
            if (group.Key is null) continue;
            var ordered = group.NaturallySorted(b => b.Title);
            if (ordered.Count < 2) continue;
            var lastReadIndex = -1;
            var latestTime = DateTimeOffset.MinValue;
            for (var i = 0; i < ordered.Count; i++)
            {
                var b = ordered[i];
                if (b.IsFinished || b.IsInProgress)
                {
                    if (b.IsFinished && i > lastReadIndex) lastReadIndex = i;
                    if ((b.LastReadAt ?? DateTimeOffset.MinValue) > latestTime)
                        latestTime = b.LastReadAt ?? DateTimeOffset.MinValue;
                }
            }
            if (lastReadIndex < 0 || lastReadIndex + 1 >= ordered.Count) continue;
            var candidate = ordered[lastReadIndex + 1];
            if (candidate.Latest is null)
                results.Add((candidate, latestTime));
        }

        return results.OrderByDescending(r => r.LastActivity).Select(r => r.Book).ToList();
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

    // MARK: Changes from this PC

    /// <summary>Applies a change to a book's record, writes it (merged with the copy on disk) and updates the book.</summary>
    public void Update(LibraryBook book, Action<BookRecord> change)
    {
        var record = LibraryBooks.RecordFor(book);
        change(record);
        book.Record = Store.Write(record);
        Changed?.Invoke(false, new[] { book });
    }

    public void SaveProgress(LibraryBook book, int page, int pageCount, bool finished)
    {
        Update(book, r => r.SetProgress(DeviceId, new Progress
        {
            Page = page, PageCount = pageCount, Finished = finished, UpdatedAt = DateTimeOffset.UtcNow,
        }));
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

    /// <summary>A Book Defaults setting from the shared settings (settings.json › bookDefaults › readerDefaults).</summary>
    public string? Default(string key) =>
        Shared?.Values("bookDefaults")?["readerDefaults"]?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public double? DefaultNumber(string key) =>
        Shared?.Values("bookDefaults")?["readerDefaults"]?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    public bool? DefaultFlag(string key) =>
        Shared?.Values("bookDefaults")?["readerDefaults"]?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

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

    /// <summary>The book after this one in its folder, in name order.</summary>
    public LibraryBook? NextBook(LibraryBook book)
    {
        var siblings = Books.Where(b => b.File.Folder == book.File.Folder).NaturallySorted(b => b.File.RelativePath);
        var index = siblings.FindIndex(b => b.BookId == book.BookId);
        return index >= 0 && index + 1 < siblings.Count ? siblings[index + 1] : null;
    }

    /// <summary>The current copy of a book (records are replaced on reload).</summary>
    public LibraryBook? Book(string bookId) => Books.FirstOrDefault(b => b.BookId == bookId);

    public void Dispose()
    {
        closing.Cancel();
        recordWatcher?.Dispose();
        folderWatcher?.Dispose();
        coverWatcher?.Dispose();
        debounce?.Dispose();
    }
}
