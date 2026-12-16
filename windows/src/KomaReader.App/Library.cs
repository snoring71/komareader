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

    /// <summary>Raised on the UI thread when books or their records change.</summary>
    public event Action? Changed;

    readonly DispatcherQueue dispatcher;
    FileSystemWatcher? recordWatcher, folderWatcher;
    Timer? debounce;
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

    /// <summary>Scans the folder and reads the records (off the UI thread).</summary>
    public async Task ReloadAsync(bool scanFolder = true)
    {
        var (books, shared) = await Task.Run(() =>
        {
            if (scanFolder || files.Count == 0) files = LibraryScanner.Scan(Folder);
            return (LibraryBooks.Join(files, Store.ConsolidatedRecords()), RecordStore.ReadSettings(DataRoot));
        });
        Books = books;
        Shared = shared;
        Changed?.Invoke();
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
    }

    /// <summary>Waits for a burst of changes (iCloud writes many files at once) to settle, then reloads.</summary>
    void Schedule(bool scan)
    {
        lock (this)
        {
            rescanFolder |= scan;
            debounce?.Dispose();
            debounce = new Timer(_ =>
            {
                bool rescan;
                lock (this) { rescan = rescanFolder; rescanFolder = false; }
                dispatcher.TryEnqueue(async () => await ReloadAsync(rescan));
            }, null, TimeSpan.FromSeconds(1.5), Timeout.InfiniteTimeSpan);
        }
    }

    // MARK: Changes from this PC

    /// <summary>Applies a change to a book's record, writes it (merged with the copy on disk) and updates the book.</summary>
    public void Update(LibraryBook book, Action<BookRecord> change)
    {
        var record = LibraryBooks.RecordFor(book);
        change(record);
        book.Record = Store.Write(record);
        Changed?.Invoke();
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

    public void Dispose()
    {
        recordWatcher?.Dispose();
        folderWatcher?.Dispose();
        debounce?.Dispose();
    }
}
