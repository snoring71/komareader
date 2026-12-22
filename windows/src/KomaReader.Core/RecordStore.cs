using System.Text;
using System.Text.RegularExpressions;

namespace KomaReader.Core;

/// <summary>
/// Reads and writes one library's data folder in the shared data root
/// (<c>iCloud Drive\Comic Reader\Libraries\&lt;libraryId&gt;\</c>), the same files the iPad app uses:
/// <c>library.json</c>, <c>tags.json</c>, <c>lists.json</c>, <c>books\&lt;bookId&gt;.json</c> and
/// <c>covers\&lt;bookId&gt;[.custom].jpg</c>.
///
/// Every write is merged with what is on disk, in place (<see cref="SyncedFile"/>). iCloud for
/// Windows does not keep conflict versions the way iPadOS does; when two copies of a file
/// clash it may leave the other one beside it under another name ("tags 2.json"). Those
/// copies are merged in and deleted whenever the folder is read.
/// </summary>
public sealed partial class RecordStore
{
    public string Root { get; }
    public LibraryInfo Info { get; }
    public string BooksDirectory => Path.Combine(Root, "books");
    public string CoversDirectory => Path.Combine(Root, "covers");

    public RecordStore(string root, LibraryInfo info)
    {
        Root = root;
        Info = info;
        Directory.CreateDirectory(BooksDirectory);
        Directory.CreateDirectory(CoversDirectory);
    }

    /// <summary>
    /// Finds the data folder for a library under <c>dataRoot\Libraries</c>, or makes one. A new
    /// library's id is worked out from its folder name (or source key), so a PC and an iPad that
    /// pick the same folder before iCloud has synced end up in the same data folder. If several
    /// data folders claim the same library, every device keeps the one with the worked-out id,
    /// else the lowest id, and merges the others into it (leaving them in place).
    /// </summary>
    public static RecordStore Open(string dataRoot, string folderName, string? sourceKey = null, DateTimeOffset? now = null)
    {
        var matchKey = sourceKey ?? folderName;
        var libraries = Path.Combine(dataRoot, "Libraries");
        Directory.CreateDirectory(libraries);
        var matches = new List<(string Dir, LibraryInfo Info)>();
        foreach (var dir in Directory.EnumerateDirectories(libraries))
        {
            if (ReadBytes(Path.Combine(dir, "library.json")) is { } data
                && LibraryInfo.Parse(data) is { } info
                && (info.MatchKey == matchKey || sourceKey is not null && info.SourceKey is { } theirs && SameSource(theirs, sourceKey)))
            {
                matches.Add((dir, info));
            }
        }

        // The same server written another way by another device (upper-case host, :443, a
        // trailing slash): use theirs, so both devices share one library, and bring this
        // device's own copy into it.
        if (matches.FirstOrDefault(m => m.Info.MatchKey != matchKey) is { Info.SourceKey: { } theirKey })
            matchKey = theirKey;
        var preferredId = StableId.Library(matchKey);
        if (matches.Count == 0)
        {
            var info = new LibraryInfo
            {
                LibraryId = preferredId, FolderName = folderName, SourceKey = sourceKey,
                CreatedAt = now ?? DateTimeOffset.UtcNow,
            };
            var dir = Path.Combine(libraries, info.LibraryId);
            var store = new RecordStore(dir, info);
            var infoPath = Path.Combine(dir, "library.json");
            if (!File.Exists(infoPath)) SyncedFile.Write(infoPath, info.Serialize());
            return store;
        }

        matches.Sort((a, b) =>
        {
            bool ak = a.Info.MatchKey == matchKey, bk = b.Info.MatchKey == matchKey;
            if (ak != bk) return ak ? -1 : 1;
            bool ap = a.Info.LibraryId == preferredId, bp = b.Info.LibraryId == preferredId;
            if (ap != bp) return ap ? -1 : 1;
            return string.CompareOrdinal(a.Info.LibraryId, b.Info.LibraryId);
        });
        var kept = new RecordStore(matches[0].Dir, matches[0].Info);
        foreach (var other in matches.Skip(1))
        {
            try { kept.Absorb(other.Dir); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return kept;
    }

    /// <summary>
    /// Whether two network libraries' source keys name the same place, however each device wrote
    /// the address: case, a default port (:80, :443) or a slash at the end.
    /// A server on this computer itself (localhost) is the same as the one other devices reach
    /// by its network address, when the kind, port and path agree: Kavita running on the PC is
    /// localhost:5000 here and 192.168.0.2:5000 on the iPad.
    /// </summary>
    public static bool SameSource(string a, string b)
    {
        var (x, y) = (NormalSource(a), NormalSource(b));
        if (x == y) return true;
        if (x.Kind != y.Kind || x.Port != y.Port || x.Path != y.Path || x.Kind is "smb" or "") return false;
        return IsLoopback(x.Host) || IsLoopback(y.Host);
    }

    static bool IsLoopback(string host) => host is "localhost" or "127.0.0.1" or "[::1]" or "::1";

    static (string Kind, string Host, string Port, string Path) NormalSource(string key)
    {
        var i = key.IndexOf("://", StringComparison.Ordinal);
        if (i < 0) return ("", key, "", "");
        var rest = key[(i + 3)..];
        var slash = rest.IndexOf('/');
        var host = (slash < 0 ? rest : rest[..slash]).ToLowerInvariant();
        var port = "";
        var colon = host.LastIndexOf(':');
        if (colon > 0 && !host.EndsWith(']') && host[(colon + 1)..].All(char.IsAsciiDigit))
        {
            port = host[(colon + 1)..] is "80" or "443" ? "" : host[(colon + 1)..];
            host = host[..colon];
        }
        var path = slash < 0 ? "" : rest[slash..].TrimEnd('/');
        return (key[..i].ToLowerInvariant(), host, port, path);
    }

    /// <summary>Merges another data folder's records and covers into this one.</summary>
    internal void Absorb(string otherRoot)
    {
        var theirCoverWon = new HashSet<string>();
        foreach (var path in JsonFiles(Path.Combine(otherRoot, "books")))
        {
            if (ReadBytes(path) is not { } data || BookRecord.Parse(data) is not { } record) continue;
            var existing = Read(record.BookId);
            var merged = record;
            if (existing is not null)
            {
                merged = record.Merged(existing);
                merged.Json["file"] = record.Json["file"]!.DeepClone();
                if (!merged.SameAs(existing)) SyncedFile.Write(RecordPath(record.BookId), merged.Serialize());
            }
            else
            {
                SyncedFile.Write(RecordPath(record.BookId), data);
            }
            var theirs = record.Json["cover"];
            if (theirs is not null && SyncJson.DeepEquals(merged.Json["cover"], theirs)
                && !SyncJson.DeepEquals(existing?.Json["cover"], theirs))
            {
                theirCoverWon.Add(record.BookId);
            }
        }
        var covers = Path.Combine(otherRoot, "covers");
        foreach (var id in theirCoverWon)
        {
            // Their edit is the default cover (a reset): no edited image should stay.
            if (!File.Exists(Path.Combine(covers, $"{id}.custom.jpg"))) DeleteCover(id, custom: true);
        }
        if (!Directory.Exists(covers)) return;
        foreach (var path in Directory.EnumerateFiles(covers, "*.jpg"))
        {
            var name = Path.GetFileName(path);
            var target = Path.Combine(CoversDirectory, name);
            var wins = name.EndsWith(".custom.jpg", StringComparison.Ordinal)
                && theirCoverWon.Contains(name[..^".custom.jpg".Length]);
            if (File.Exists(target) && !wins) continue;
            if (ReadBytes(path) is { } data) SyncedFile.Write(target, data);
        }
    }

    // MARK: Records

    public string RecordPath(string bookId) => Path.Combine(BooksDirectory, $"{bookId}.json");

    public BookRecord? Read(string bookId) =>
        ReadBytes(RecordPath(bookId)) is { } data ? BookRecord.Parse(data) : null;

    /// <summary>Merges <paramref name="record"/> with the copy on disk and writes the result.</summary>
    public BookRecord Write(BookRecord record)
    {
        var merged = record;
        SyncedFile.Update(RecordPath(record.BookId), data =>
        {
            if (data is not null && BookRecord.Parse(data) is { } existing)
            {
                merged = record.Merged(existing);
                merged.Json["file"] = record.Json["file"]!.DeepClone();
                // Nothing new: skip the write so iCloud has nothing to upload.
                if (merged.SameAs(existing))
                {
                    merged = existing;
                    return null;
                }
            }
            return merged.Serialize();
        });
        lock (cacheLock) cache.Remove($"{record.BookId}.json");
        return merged;
    }

    readonly record struct CachedRecord(DateTime Modified, long Size, BookRecord Record);
    readonly Dictionary<string, CachedRecord> cache = [];
    readonly Lock cacheLock = new();

    /// <summary>
    /// Every record in the folder. Conflict copies left by iCloud are merged into their record
    /// and deleted first. Records whose file has the same size and date as last time come from
    /// memory, so a rescan of thousands of records is a directory listing; the rest are read in
    /// parallel.
    ///
    /// With <paramref name="cloudOnly"/>, records that iCloud has not downloaded yet are not read
    /// (reading one waits for its download): their paths are added to the list instead, and the
    /// copy read last time, if any, is used meanwhile.
    /// </summary>
    public List<BookRecord> AllRecords(List<string>? cloudOnly = null)
    {
        FoldConflictCopies();
        Dictionary<string, CachedRecord> known;
        lock (cacheLock) known = new(cache);
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedRecord>();
        var skipped = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(JsonFiles(BooksDirectory).ToList(), new ParallelOptions { MaxDegreeOfParallelism = 8 }, path =>
        {
            var name = Path.GetFileName(path);
            var file = new System.IO.FileInfo(path);
            if (!file.Exists) return;
            known.TryGetValue(name, out var cached);
            if (cached.Record is not null && cached.Modified == file.LastWriteTimeUtc && cached.Size == file.Length)
            {
                seen[name] = cached;
                return;
            }
            if (cloudOnly is not null && CloudFiles.IsCloudOnly(file))
            {
                skipped.Add(path);
                if (cached.Record is not null) seen[name] = cached;
                return;
            }
            if (ReadBytes(path) is not { } data || BookRecord.Parse(data) is not { } record)
            {
                // iCloud has it locked: the copy read last time, until the next look.
                if (cached.Record is not null) seen[name] = cached;
                return;
            }
            seen[name] = new CachedRecord(file.LastWriteTimeUtc, file.Length, record);
        });
        cloudOnly?.AddRange(skipped);
        lock (cacheLock)
        {
            cache.Clear();
            foreach (var (k, v) in seen) cache[k] = v;
        }
        return seen.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value.Record).ToList();
    }

    /// <summary>
    /// Every record, after folding together records that describe the same file under
    /// different ids (two devices first saw the book before iCloud synced). The id that stays
    /// is the one worked out from the path, else the lowest. Records whose file sizes disagree
    /// are left alone: one may be a path left behind by a move.
    /// </summary>
    public List<BookRecord> ConsolidatedRecords(List<string>? cloudOnly = null)
    {
        var result = new List<BookRecord>();
        foreach (var group in AllRecords(cloudOnly).GroupBy(r => r.File.Path.Normalize(NormalizationForm.FormC)))
        {
            if (group.Count() == 1) { result.Add(group.First()); continue; }
            var preferredId = StableId.Book(group.Key);
            var sorted = group.OrderBy(r => r.BookId == preferredId ? 0 : 1)
                .ThenBy(r => r.BookId, StringComparer.Ordinal).ToList();
            var keeper = sorted[0];
            var merged = keeper;
            var folded = new List<BookRecord>();
            foreach (var other in sorted.Skip(1))
            {
                if (keeper.File.Size is { } a && other.File.Size is { } b && a != b)
                {
                    result.Add(other);
                    continue;
                }
                merged = merged.Merged(other);
                folded.Add(other);
            }
            if (folded.Count == 0) { result.Add(keeper); continue; }
            BookRecord written;
            try { written = Write(merged); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result.Add(keeper); result.AddRange(folded); continue; }
            foreach (var other in folded) RemoveFolded(other.BookId, keeper.BookId);
            result.Add(written);
        }
        return result;
    }

    void RemoveFolded(string bookId, string keeperId)
    {
        var custom = CoverPath(bookId, custom: true);
        var keeperCustom = CoverPath(keeperId, custom: true);
        if (File.Exists(custom) && !File.Exists(keeperCustom) && ReadBytes(custom) is { } data)
            SyncedFile.Write(keeperCustom, data);
        foreach (var path in new[] { RecordPath(bookId), CoverPath(bookId), custom })
            TryDelete(path);
    }

    /// <summary>
    /// Deletes a book from the library for good (after its file went missing): its covers go,
    /// and its record is replaced, not merged, by one that only says it was removed.
    /// </summary>
    public void MarkRemoved(string bookId, FileInfo file, DateTimeOffset date)
    {
        DeleteCover(bookId, custom: true);
        DeleteCover(bookId, custom: false);
        var record = new BookRecord(bookId, file) { Removed = new Dated { UpdatedAt = date } };
        SyncedFile.Write(RecordPath(bookId), record.Serialize());
    }

    // MARK: Covers

    public string CoverPath(string bookId, bool custom = false) =>
        Path.Combine(CoversDirectory, custom ? $"{bookId}.custom.jpg" : $"{bookId}.jpg");

    /// <summary>The cover to show: the edited cover if there is one, else the default cover.</summary>
    public string? ExistingCoverPath(string bookId)
    {
        foreach (var custom in new[] { true, false })
        {
            var path = CoverPath(bookId, custom);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public void WriteCover(byte[] jpeg, string bookId, bool custom = false) => SyncedFile.Write(CoverPath(bookId, custom), jpeg);

    public void DeleteCover(string bookId, bool custom) => TryDelete(CoverPath(bookId, custom));

    // MARK: Tags and lists

    public string TagListPath => Path.Combine(Root, "tags.json");
    public string ListsPath => Path.Combine(Root, "lists.json");

    /// <summary>The library's tag list, with any conflict copies folded in.</summary>
    public TagList ReadTagList() => ReadKeyed(TagListPath, d => TagList.Parse(d), () => new TagList());

    /// <summary>Reads the tag list, applies <paramref name="change"/> and writes it back.</summary>
    public TagList UpdateTagList(Action<TagList> change)
    {
        ReadTagList();
        return UpdateKeyed(TagListPath, d => TagList.Parse(d), () => new TagList(), change);
    }

    public LibraryLists ReadLists() => ReadKeyed(ListsPath, d => LibraryLists.Parse(d), () => new LibraryLists());

    public LibraryLists UpdateLists(Action<LibraryLists> change)
    {
        ReadLists();
        return UpdateKeyed(ListsPath, d => LibraryLists.Parse(d), () => new LibraryLists(), change);
    }

    /// <summary>
    /// Changes a file as it is on disk at that moment. (Read before and written after, a file
    /// iCloud had locked for the read would be taken for empty, and everything in it lost.)
    /// </summary>
    static T UpdateKeyed<T>(string path, Func<byte[], T?> parse, Func<T> empty, Action<T> change) where T : KeyedFile<T>
    {
        T? result = null;
        SyncedFile.Update(path, data =>
        {
            result = (data is null ? null : parse(data)) ?? empty();
            change(result);
            return result.Serialize();
        });
        return result!;
    }

    /// <summary>Reads <c>settings.json</c> under the data root, with conflict copies folded in.</summary>
    public static SyncedSettings? ReadSettings(string dataRoot)
    {
        var path = Path.Combine(dataRoot, SyncedSettings.FileName);
        var settings = ReadKeyed(path, d => SyncedSettings.Parse(d), () => null!);
        return settings;
    }

    /// <summary>Merges <paramref name="changes"/> into <c>settings.json</c>, writing only if anything changed.</summary>
    public static SyncedSettings WriteSettings(string dataRoot, SyncedSettings changes)
    {
        var path = Path.Combine(dataRoot, SyncedSettings.FileName);
        ReadSettings(dataRoot);
        SyncedSettings? merged = null;
        SyncedFile.Update(path, data =>
        {
            var existing = data is null ? null : SyncedSettings.Parse(data);
            merged = (existing ?? new SyncedSettings()).Merged(changes);
            return existing is null || !merged.SameAs(existing) ? merged.Serialize() : null;
        });
        return merged!;
    }

    static T ReadKeyed<T>(string path, Func<byte[], T?> parse, Func<T> empty) where T : KeyedFile<T>
    {
        var copies = ConflictCopies(path);
        var current = ReadBytes(path) is { } data ? parse(data) : null;
        if (copies.Count == 0) return current ?? empty();
        var merged = current;
        foreach (var copy in copies)
        {
            if (ReadBytes(copy) is { } d && parse(d) is { } other) merged = merged is null ? other : merged.Merged(other);
        }
        if (merged is null) return empty();
        SyncedFile.Update(path, data =>
        {
            if (data is not null && parse(data) is { } now) merged = now.Merged(merged);
            return merged.Serialize();
        });
        foreach (var copy in copies) TryDelete(copy);
        return merged;
    }

    // MARK: Conflict copies

    [GeneratedRegex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$")]
    private static partial Regex UuidPattern();

    /// <summary>
    /// Merges every record file not named after its own <c>bookId</c> (a copy iCloud left
    /// beside the original, such as "&lt;id&gt; 2.json") into the real record, then deletes it.
    /// </summary>
    void FoldConflictCopies()
    {
        foreach (var path in JsonFiles(BooksDirectory))
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            if (UuidPattern().IsMatch(stem)) continue;
            if (ReadBytes(path) is not { } data || BookRecord.Parse(data) is not { } copy) continue;
            try
            {
                SyncedFile.Update(RecordPath(copy.BookId), current =>
                {
                    var existing = current is null ? null : BookRecord.Parse(current);
                    var merged = existing is null ? copy : existing.Merged(copy);
                    return existing is null || !merged.SameAs(existing) ? merged.Serialize() : null;
                });
                TryDelete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Files beside <paramref name="path"/> that look like conflict copies of it.</summary>
    internal static List<string> ConflictCopies(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(dir)) return [];
        var stem = Path.GetFileNameWithoutExtension(path);
        var pattern = new Regex($@"^{Regex.Escape(stem)}[ _\-(].*\.json$", RegexOptions.IgnoreCase);
        return Directory.EnumerateFiles(dir, "*.json")
            .Where(p => pattern.IsMatch(Path.GetFileName(p)))
            .Order(StringComparer.Ordinal).ToList();
    }

    // MARK: Files

    static IEnumerable<string> JsonFiles(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json") : [];

    internal static byte[]? ReadBytes(string path) => SyncedFile.Read(path);

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Writes a file in one step, so a sync engine or another app never sees half of it.
/// Files in the synced data folder are written with <see cref="SyncedFile"/> instead: iCloud can refuse the swap.</summary>
public static class AtomicFile
{
    public static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Write the new copy outside the synced folder when it is on the same drive, so iCloud
        // never sees (and uploads) the temporary file; otherwise beside the target.
        var systemTemp = Path.GetTempPath();
        var sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(systemTemp)), Path.GetPathRoot(Path.GetFullPath(path)),
            StringComparison.OrdinalIgnoreCase);
        var tempDir = sameVolume ? systemTemp : Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(tempDir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, data);
        try
        {
            // Another program (a virus scanner, say) may hold the file for a moment.
            // Try again for a little under a second before giving up.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Swap(temp, path);
                    return;
                }
                catch (Exception e) when (attempt < RetryDelays.Length && (e is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(RetryDelays[attempt]);
                }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static readonly int[] RetryDelays = [20, 40, 80, 160, 320];

    static void Swap(string temp, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(temp, path);
            return;
        }
        try
        {
            // ReplaceFile keeps the original file's identity, which sync engines track.
            File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            File.Move(temp, path, overwrite: true);
        }
    }
}
