namespace KomaReader.Core;

/// <summary>
/// Writes changed book records to the synced folder in the background, so nothing on screen ever
/// waits for iCloud, and gathers changes made close together into one write: a record is written
/// once its changes pause (<c>quiet</c>), or after <c>longest</c> when they don't.
///
/// Until a record is written, a copy is kept in a folder on this PC, so closing the app, a crash or
/// a file iCloud won't let go of loses nothing: the change is written the next time the library
/// opens. A write that fails is tried again, waiting longer each time.
/// </summary>
public sealed class RecordWriter
{
    sealed class Waiting
    {
        public required BookRecord Record;
        /// <summary>The record as bytes, for the background thread: JSON objects aren't safe to share between threads.</summary>
        public required byte[] Data;
        public required DateTime First;
        public DateTime Due;
        public int Version;
        public int Failures;
    }

    readonly Func<BookRecord, BookRecord> write;
    readonly string unsavedFolder;
    readonly Action<string, Exception> failed;
    readonly TimeSpan quiet, longest;
    readonly Lock gate = new();
    readonly Dictionary<string, Waiting> waiting = [];
    /// <summary>What this PC last wrote for each book it changed, to notice when another device's copy replaced it.</summary>
    readonly Dictionary<string, BookRecord> written = [];
    readonly Timer timer;
    bool working;
    TaskCompletionSource? idle;

    public RecordWriter(Func<BookRecord, BookRecord> write, string unsavedFolder, Action<string, Exception> failed,
        TimeSpan? quiet = null, TimeSpan? longest = null)
    {
        this.write = write;
        this.unsavedFolder = unsavedFolder;
        this.failed = failed;
        this.quiet = quiet ?? TimeSpan.FromSeconds(3);
        this.longest = longest ?? TimeSpan.FromSeconds(15);
        timer = new Timer(_ => Work());
        LoadUnsaved();
    }

    string UnsavedPath(string bookId) => Path.Combine(unsavedFolder, $"{bookId}.json");

    /// <summary>Changes left over from last time.</summary>
    void LoadUnsaved()
    {
        if (!Directory.Exists(unsavedFolder)) return;
        lock (gate)
        {
            var now = DateTime.UtcNow;
            foreach (var path in Directory.EnumerateFiles(unsavedFolder, "*.json"))
            {
                if (SyncedFile.Read(path) is { } data && BookRecord.Parse(data) is { } record)
                    waiting[record.BookId] = new Waiting { Record = record, Data = data, First = now, Due = now };
            }
            Schedule();
        }
    }

    /// <summary>Takes a changed record to write soon. The record must not be changed afterwards.</summary>
    public void Queue(BookRecord record)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            var data = record.Serialize();
            if (!waiting.TryGetValue(record.BookId, out var entry))
                waiting[record.BookId] = entry = new Waiting { Record = record, Data = data, First = now };
            entry.Record = record;
            entry.Data = data;
            entry.Version++;
            // One that keeps failing waits for its next try.
            if (entry.Failures == 0)
            {
                var latest = entry.First + longest;
                entry.Due = now + quiet < latest ? now + quiet : latest;
            }
            try
            {
                Directory.CreateDirectory(unsavedFolder);
                File.WriteAllBytes(UnsavedPath(record.BookId), data);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed("Keeping an unsaved change", e); }
            Schedule();
        }
    }

    /// <summary>Writes a book's change (or every change) now rather than soon, still in the background.</summary>
    public void Flush(string? bookId = null)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            foreach (var (id, entry) in waiting) if (bookId is null || id == bookId) entry.Due = now;
            Schedule();
        }
    }

    /// <summary>Writes everything now. Returns false if some of it still isn't written after <paramref name="timeout"/>.</summary>
    public async Task<bool> FinishAsync(TimeSpan timeout)
    {
        Task done;
        lock (gate)
        {
            if (waiting.Count == 0) return true;
            idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done = idle.Task;
        }
        Flush();
        return await Task.WhenAny(done, Task.Delay(timeout)).ConfigureAwait(false) == done;
    }

    /// <summary>
    /// A book's record as read from the synced folder, with this PC's changes that it doesn't hold:
    /// ones not written yet, or written after it was read. If another device's copy replaced this
    /// PC's (both had the book open), what it lost is written again.
    /// </summary>
    public BookRecord? WithChanges(string bookId, BookRecord? read)
    {
        lock (gate)
        {
            var isWaiting = waiting.TryGetValue(bookId, out var entry);
            var mine = isWaiting ? entry!.Record : written.GetValueOrDefault(bookId);
            if (mine is null || ReferenceEquals(mine, read)) return read;
            if (read is null) return mine.Clone();
            var merged = mine.Merged(read);
            merged.Json["file"] = read.Json["file"]!.DeepClone();
            if (merged.SameAs(read))
            {
                if (!isWaiting) written[bookId] = read;
                return read;
            }
            if (!isWaiting) Queue(merged);
            return merged;
        }
    }

    /// <summary>Forgets what was written, after the folder's records were replaced on purpose (restoring a backup).</summary>
    public void Forget()
    {
        lock (gate) written.Clear();
    }

    void Schedule()
    {
        if (working || waiting.Count == 0) return;
        var wait = waiting.Values.Min(e => e.Due) - DateTime.UtcNow;
        timer.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    void Work()
    {
        lock (gate)
        {
            if (working) return;
            working = true;
        }
        while (true)
        {
            string id;
            Waiting entry;
            byte[] data;
            int version;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                (id, entry) = waiting.Where(p => p.Value.Due <= now).OrderBy(p => p.Value.Due).Select(p => (p.Key, p.Value)).FirstOrDefault();
                if (entry is null)
                {
                    working = false;
                    Schedule();
                    return;
                }
                (data, version) = (entry.Data, entry.Version);
            }
            BookRecord? saved = null;
            // The slow part, which may wait for iCloud: nothing else waits for it.
            try { saved = write(BookRecord.Parse(data)!); }
            catch (Exception e) { failed($"Saving {id}", e); }
            lock (gate)
            {
                var now = DateTime.UtcNow;
                if (saved is null)
                {
                    entry.Failures++;
                    entry.Due = now + TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, entry.Failures - 1)));
                    continue;
                }
                written[id] = saved;
                entry.Failures = 0;
                if (entry.Version != version)
                {
                    // Changed again meanwhile: that is written as a new change.
                    entry.First = now;
                    continue;
                }
                waiting.Remove(id);
                try { File.Delete(UnsavedPath(id)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed("Clearing a saved change", e); }
                if (waiting.Count == 0)
                {
                    idle?.TrySetResult();
                    idle = null;
                }
            }
        }
    }
}
