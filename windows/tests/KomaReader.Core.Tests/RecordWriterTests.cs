using KomaReader.Core;

namespace KomaReader.Core.Tests;

public sealed class RecordWriterTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "komareader-tests", Guid.NewGuid().ToString("N"));
    readonly RecordStore store;
    string Unsaved => Path.Combine(root, "unsaved");

    public RecordWriterTests() => store = RecordStore.Open(Path.Combine(root, "data"), "Comics");

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
    static readonly TimeSpan Long = TimeSpan.FromSeconds(20);
    static readonly TimeSpan Never = TimeSpan.FromHours(1);

    static BookRecord At(string device, int page)
    {
        var record = new BookRecord(StableId.Book("a.cbz"), new Core.FileInfo { Path = "a.cbz", Size = 100 });
        record.SetProgress(device, new Progress { Page = page, PageCount = 100, UpdatedAt = T0.AddSeconds(page) });
        return record;
    }

    static string Id => StableId.Book("a.cbz");

    [Fact]
    public async Task ChangesCloseTogetherAreWrittenOnce()
    {
        var writes = 0;
        var writer = new RecordWriter(r => { writes++; return store.Write(r); }, Unsaved, (_, _) => { }, Never, Never);
        for (var page = 1; page <= 30; page++) writer.Queue(At("windows-1", page));
        Assert.Equal(0, writes);
        Assert.True(await writer.FinishAsync(Long));
        Assert.Equal(1, writes);
        Assert.Equal(30, store.Read(Id)!.Progress["windows-1"].Page);
        Assert.Empty(Directory.GetFiles(Unsaved));
    }

    [Fact]
    public async Task ChangesThatKeepComingAreStillWritten()
    {
        var written = new TaskCompletionSource();
        var writer = new RecordWriter(r => { written.TrySetResult(); return store.Write(r); }, Unsaved, (_, _) => { },
            TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(200));
        for (var page = 1; page <= 100 && !written.Task.IsCompleted; page++)
        {
            writer.Queue(At("windows-1", page));
            await Task.Delay(50);
        }
        Assert.True(written.Task.IsCompleted);
    }

    [Fact]
    public async Task AStuckWriteHoldsUpNobodyAndIsKeptForNextTime()
    {
        using var stuck = new ManualResetEventSlim();
        var writer = new RecordWriter(r => { stuck.Wait(); return r; }, Unsaved, (_, _) => { }, TimeSpan.Zero, TimeSpan.Zero);
        writer.Queue(At("windows-1", 5));
        Assert.False(await writer.FinishAsync(TimeSpan.FromMilliseconds(200)));
        writer.Queue(At("windows-1", 6));
        Assert.Equal(6, writer.WithChanges(Id, null)!.Progress["windows-1"].Page);

        // The app closed meanwhile; the next run writes it.
        var next = new RecordWriter(store.Write, Unsaved, (_, _) => { });
        Assert.True(await next.FinishAsync(Long));
        Assert.Equal(6, store.Read(Id)!.Progress["windows-1"].Page);
        stuck.Set();
        await writer.FinishAsync(Long);
    }

    [Fact]
    public async Task AFailedWriteIsTriedAgain()
    {
        var tries = 0;
        var writer = new RecordWriter(r => ++tries == 1 ? throw new UnauthorizedAccessException() : store.Write(r),
            Unsaved, (_, _) => { }, TimeSpan.Zero, TimeSpan.Zero);
        writer.Queue(At("windows-1", 5));
        Assert.True(await writer.FinishAsync(Long));
        Assert.Equal(2, tries);
        Assert.Equal(5, store.Read(Id)!.Progress["windows-1"].Page);
    }

    [Fact]
    public async Task AReloadKeepsWhatIsNotWrittenYetAndPutsBackWhatAnotherDeviceReplaced()
    {
        var writer = new RecordWriter(store.Write, Unsaved, (_, _) => { }, Never, Never);
        store.Write(At("ipad-1", 3));
        writer.Queue(At("windows-1", 8));
        var shown = writer.WithChanges(Id, store.Read(Id))!;
        Assert.Equal(2, shown.Progress.Count);
        Assert.True(await writer.FinishAsync(Long));

        // Nothing to do when the file holds everything.
        var same = store.Read(Id);
        Assert.Same(same, writer.WithChanges(Id, same));

        // The iPad's copy, made before it heard of this PC's, lands on top.
        SyncedFile.Write(store.RecordPath(Id), At("ipad-1", 12).Serialize());
        var merged = writer.WithChanges(Id, store.Read(Id))!;
        Assert.Equal(8, merged.Progress["windows-1"].Page);
        Assert.Equal(12, merged.Progress["ipad-1"].Page);
        Assert.True(await writer.FinishAsync(Long));
        Assert.Equal(2, store.Read(Id)!.Progress.Count);
    }

    [Fact]
    public void FilesAreWrittenInPlace()
    {
        var path = Path.Combine(root, "x.json");
        File.WriteAllText(path, "a longer text than the next");
        // A swapped-in file would have its own creation date.
        if (OperatingSystem.IsWindows()) File.SetCreationTimeUtc(path, T0.UtcDateTime);
        SyncedFile.Write(path, "short"u8.ToArray());
        Assert.Equal("short", File.ReadAllText(path));
        if (OperatingSystem.IsWindows()) Assert.Equal(T0.UtcDateTime, File.GetCreationTimeUtc(path));
        Assert.Equal(["x.json"], Directory.GetFiles(root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AFileInUseIsWaitedForAndNeverTakenForEmpty()
    {
        store.Write(At("ipad-1", 3));
        var held = new FileStream(store.RecordPath(Id), FileMode.Open, FileAccess.Read, FileShare.None);
        // Longer than it waits: it fails, rather than writing a record without the iPad's progress.
        Assert.ThrowsAny<IOException>(() => store.Write(At("windows-1", 5)));
        var write = Task.Run(() => store.Write(At("windows-1", 5)));
        await Task.Delay(100);
        held.Dispose();
        await write;
        Assert.Equal(2, store.Read(Id)!.Progress.Count);
    }

    [Fact]
    public void ALockedRecordStaysInTheLibrary()
    {
        store.Write(At("ipad-1", 3));
        Assert.Single(store.AllRecords());
        File.SetLastWriteTimeUtc(store.RecordPath(Id), DateTime.UtcNow.AddMinutes(1));
        using var held = new FileStream(store.RecordPath(Id), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(3, Assert.Single(store.AllRecords()).Progress["ipad-1"].Page);
    }
}
