using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// A dated copy of the app's own data, and putting it back (#167), in the same layout as the
/// iPad's <c>DataBackup</c>, so a backup made on one device restores on another:
/// <code>
/// &lt;backup folder&gt;/
///   backup.json                  what is in it (see Manifest)
///   settings.json                the shared settings
///   Libraries/&lt;libraryId&gt;/       library.json, tags.json, lists.json,
///                                books/&lt;bookId&gt;.json, covers/&lt;bookId&gt;.custom.jpg
///   History/&lt;deviceId&gt;/&lt;yyyy-MM&gt;.json   reading history
/// </code>
/// Covers the app made itself are left out: they are made again from the books.
/// </summary>
public static class DataBackup
{
    public const string ManifestName = "backup.json";
    public const string SettingsName = "settings.json";

    public sealed record LibraryEntry(string LibraryId, string FolderName, int Books);

    public sealed record Manifest(DateTimeOffset CreatedAt, bool Automatic, string Device, List<LibraryEntry> Libraries)
    {
        public int BookCount => Libraries.Sum(l => l.Books);

        public JsonObject ToJson() => new()
        {
            ["schema"] = 1,
            ["createdAt"] = SyncJson.FormatDate(CreatedAt),
            ["automatic"] = Automatic,
            ["device"] = Device,
            ["libraries"] = new JsonArray(Libraries.Select(l => (JsonNode?)new JsonObject
            {
                ["libraryId"] = l.LibraryId, ["folderName"] = l.FolderName, ["books"] = l.Books,
            }).ToArray()),
        };

        public static Manifest? From(JsonObject? json)
        {
            if (json is null) return null;
            var j = new LookupJson(json);
            if (SyncJson.ParseDate(j["createdAt"].String) is not { } created) return null;
            var libraries = j["libraries"].Array
                .Where(l => l["libraryId"].String is not null)
                .Select(l => new LibraryEntry(l["libraryId"].String!, l["folderName"].String ?? "", l["books"].Int ?? 0)).ToList();
            return new Manifest(created, j["automatic"].Bool ?? false, j["device"].String ?? "", libraries);
        }
    }

    /// <summary>The manifest of the backup in <paramref name="folder"/> (or in a backup .zip), or null if it isn't one.</summary>
    public static Manifest? ReadManifest(string folder)
    {
        try
        {
            if (File.Exists(folder) && folder.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(folder);
                if (zip.GetEntry(ManifestName) is not { } entry) return null;
                using var stream = entry.Open();
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return Manifest.From(SyncJson.Parse(memory.ToArray()));
            }
            var path = Path.Combine(folder, ManifestName);
            return File.Exists(path) ? Manifest.From(SyncJson.Parse(File.ReadAllBytes(path))) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>
    /// Makes the backup as one .zip at <paramref name="zipPath"/> (the folder layout, at the top of
    /// the zip, which the iPad's Restore from File opens too). It is built in <paramref name="scratch"/>
    /// on this PC and written into place once, so iCloud for Windows uploads one finished file rather
    /// than thousands of small ones that are still changing.
    /// </summary>
    public static Manifest MakeZip(string dataRoot, string zipPath, string scratch, DateTimeOffset createdAt, bool automatic, string device)
    {
        var work = Path.Combine(scratch, "backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var folder = Path.Combine(work, "backup");
            var manifest = Make(dataRoot, folder, createdAt, automatic, device);
            var zip = Path.Combine(work, "backup.zip");
            ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            File.Copy(zip, zipPath, overwrite: false);
            return manifest;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A backup .zip unpacked into <paramref name="scratch"/>; returns the folder holding backup.json, or null.</summary>
    public static string? Unpack(string zipPath, string scratch)
    {
        var work = Path.Combine(scratch, "restore-" + Guid.NewGuid().ToString("N"));
        ZipFile.ExtractToDirectory(zipPath, work);
        if (File.Exists(Path.Combine(work, ManifestName))) return work;
        // A zip of the folder holds the folder.
        return Directory.EnumerateDirectories(work).FirstOrDefault(d => File.Exists(Path.Combine(d, ManifestName)));
    }

    static IEnumerable<string> Folders(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).Where(d => !Path.GetFileName(d).StartsWith('.')) : [];

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.WriteAllBytes(to, File.ReadAllBytes(from));
    }

    /// <summary>
    /// Copies the data under <paramref name="dataRoot"/> into the new folder <paramref name="folder"/>
    /// (which must not exist yet), with the settings beside it. Returns the manifest written.
    /// </summary>
    public static Manifest Make(string dataRoot, string folder, DateTimeOffset createdAt, bool automatic, string device)
    {
        var staging = Path.Combine(Path.GetDirectoryName(folder)!, "." + Path.GetFileName(folder) + ".partial");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        var libraries = new List<LibraryEntry>();
        try
        {
            foreach (var dir in Folders(Path.Combine(dataRoot, "Libraries")))
            {
                var infoPath = Path.Combine(dir, "library.json");
                if (!File.Exists(infoPath)) continue;
                var infoData = File.ReadAllBytes(infoPath);
                if (LibraryInfo.Parse(infoData) is not { } info) continue;
                var target = Path.Combine(staging, "Libraries", Path.GetFileName(dir));
                Directory.CreateDirectory(Path.Combine(target, "books"));
                Directory.CreateDirectory(Path.Combine(target, "covers"));
                File.WriteAllBytes(Path.Combine(target, "library.json"), infoData);
                foreach (var name in new[] { "tags.json", "lists.json" })
                    if (File.Exists(Path.Combine(dir, name))) Copy(Path.Combine(dir, name), Path.Combine(target, name));
                var books = 0;
                var booksDir = Path.Combine(dir, "books");
                if (Directory.Exists(booksDir))
                {
                    foreach (var path in Directory.EnumerateFiles(booksDir, "*.json"))
                    {
                        var name = Path.GetFileName(path);
                        if (name.StartsWith('.') || CloudFiles.IsCloudOnly(path)) continue;
                        Copy(path, Path.Combine(target, "books", name));
                        books++;
                    }
                }
                var coversDir = Path.Combine(dir, "covers");
                if (Directory.Exists(coversDir))
                    foreach (var path in Directory.EnumerateFiles(coversDir, "*.custom.jpg"))
                        if (!CloudFiles.IsCloudOnly(path)) Copy(path, Path.Combine(target, "covers", Path.GetFileName(path)));
                libraries.Add(new LibraryEntry(info.LibraryId, info.FolderName, books));
            }
            var history = Path.Combine(dataRoot, ReadingHistoryStore.FolderName);
            foreach (var dir in Folders(history))
                foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
                    if (!CloudFiles.IsCloudOnly(path))
                        Copy(path, Path.Combine(staging, ReadingHistoryStore.FolderName, Path.GetFileName(dir), Path.GetFileName(path)));
            var settings = Path.Combine(dataRoot, SyncedSettings.FileName);
            if (File.Exists(settings)) Copy(settings, Path.Combine(staging, SettingsName));
            var manifest = new Manifest(createdAt, automatic, device, libraries);
            File.WriteAllBytes(Path.Combine(staging, ManifestName), SyncJson.Serialize(manifest.ToJson()));
            Directory.Move(staging, folder);
            return manifest;
        }
        catch
        {
            try { Directory.Delete(staging, true); } catch (IOException) { }
            throw;
        }
    }

    public sealed record RestoreResult(int Libraries, int Books, int Changed);

    /// <summary>
    /// Puts the backup in <paramref name="folder"/> back into <paramref name="dataRoot"/>. Each book's
    /// data takes the backup's values dated <paramref name="date"/> (see <see cref="Restoring"/>), so
    /// the restore wins on every device; reading progress reached since the backup is kept. Books
    /// added since are left as they are. Tag and list files are replaced by the backup's. Reading
    /// history is merged. The settings are not touched (Import Settings does that).
    /// </summary>
    public static RestoreResult Restore(string folder, string dataRoot, DateTimeOffset date)
    {
        RestoreHistory(folder, dataRoot);
        int libraries = 0, books = 0, changed = 0;
        foreach (var dir in Folders(Path.Combine(folder, "Libraries")))
        {
            var infoPath = Path.Combine(dir, "library.json");
            if (!File.Exists(infoPath) || LibraryInfo.Parse(File.ReadAllBytes(infoPath)) is not { } info) continue;
            var store = RecordStore.Open(dataRoot, info.FolderName, info.SourceKey);
            libraries++;
            foreach (var name in new[] { "tags.json", "lists.json" })
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path)) AtomicFile.Write(Path.Combine(store.Root, name), File.ReadAllBytes(path));
            }
            var booksDir = Path.Combine(dir, "books");
            if (!Directory.Exists(booksDir)) continue;
            foreach (var path in Directory.EnumerateFiles(booksDir, "*.json"))
            {
                if (BookRecord.Parse(File.ReadAllBytes(path)) is not { } backup) continue;
                books++;
                var current = store.Read(backup.BookId);
                var restored = current is null ? backup : Restoring(current, backup, date);
                if (current is null || !SyncJson.DeepEquals(restored.Json, current.Json))
                {
                    AtomicFile.Write(store.RecordPath(backup.BookId), restored.Serialize());
                    changed++;
                }
                // The edited cover goes with the cover edit.
                if (SyncJson.DeepEquals(restored.Json["cover"], current?.Json["cover"])) continue;
                var custom = Path.Combine(dir, "covers", backup.BookId + ".custom.jpg");
                if (File.Exists(custom)) store.WriteCover(File.ReadAllBytes(custom), backup.BookId, custom: true);
                else store.DeleteCover(backup.BookId, custom: true);
            }
        }
        return new RestoreResult(libraries, books, changed);
    }

    /// <summary>Group key and the value it is set to when the backup had none and there is something to undo.</summary>
    static readonly (string Key, Func<string, JsonObject?> Empty)[] Groups =
    [
        ("metadata", d => new JsonObject { ["writers"] = new JsonArray(), ["updatedAt"] = d }),
        ("tags", d => new JsonObject { ["value"] = new JsonArray(), ["updatedAt"] = d }),
        ("cover", d => new JsonObject { ["page"] = 0, ["crop"] = new JsonArray(0, 0, 1, 1), ["rotation"] = 0, ["updatedAt"] = d }),
        ("flags", d => new JsonObject { ["updatedAt"] = d }),
        ("readerOptions", d => new JsonObject { ["updatedAt"] = d }),
        ("readerSettings", _ => null),
        ("pageBookmarks", d => new JsonObject { ["pages"] = new JsonArray(), ["updatedAt"] = d }),
        ("rating", d => new JsonObject { ["updatedAt"] = d }),
        ("pageTable", d => new JsonObject { ["hidden"] = new JsonArray(), ["joined"] = new JsonArray(), ["alone"] = new JsonArray(), ["updatedAt"] = d }),
        ("online", d => new JsonObject { ["updatedAt"] = d }),
    ];

    static JsonNode? Undated(JsonNode? node)
    {
        if (node is not JsonObject o) return null;
        var copy = (JsonObject)o.DeepClone();
        copy.Remove("updatedAt");
        return copy;
    }

    /// <summary>
    /// <paramref name="current"/> with <paramref name="backup"/>'s data put back (the iPad's
    /// <c>BookRecord.restoring</c>): each group that differs takes the backup's value (or none)
    /// dated <paramref name="date"/>. Reading progress is merged, not rolled back. <c>file</c> stays.
    /// </summary>
    public static BookRecord Restoring(BookRecord current, BookRecord backup, DateTimeOffset date)
    {
        var result = current.Clone();
        var json = result.Json;
        var stamp = SyncJson.FormatDate(date);
        foreach (var (key, empty) in Groups)
        {
            var wanted = backup.Json[key];
            if (SyncJson.DeepEquals(Undated(wanted), Undated(json[key]))) continue;
            // Nothing in the backup and nothing to undo now: leave the group out.
            JsonObject? value = wanted is JsonObject w ? (JsonObject)w.DeepClone() : json[key] is null ? null : empty(stamp);
            if (value is null) continue;
            value["updatedAt"] = stamp;
            json[key] = value;
        }
        // Progress: every device's newest position, from either copy.
        if (backup.Json["progress"] is JsonObject theirs)
        {
            var mine = json["progress"] as JsonObject ?? new JsonObject();
            foreach (var (device, entry) in theirs)
            {
                var theirDate = SyncJson.ParseDate(entry?["updatedAt"]?.GetValue<string>());
                var myDate = SyncJson.ParseDate(mine[device]?["updatedAt"]?.GetValue<string>());
                if (myDate is not null && theirDate is not null && myDate >= theirDate) continue;
                mine[device] = entry?.DeepClone();
            }
            json["progress"] = mine;
        }
        // Deleted since the backup: the restore brings the book back.
        if (json["removed"] is not null && backup.Json["removed"] is null)
        {
            var flags = json["flags"] as JsonObject ?? new JsonObject();
            flags["updatedAt"] = stamp;
            json["flags"] = flags;
        }
        json["schema"] = Math.Max(SyncJson.Schema(current.Json), SyncJson.Schema(backup.Json));
        return result;
    }

    /// <summary>Merges the backup's History into the data folder's: sessions since the backup are kept.</summary>
    static void RestoreHistory(string folder, string dataRoot)
    {
        foreach (var dir in Folders(Path.Combine(folder, ReadingHistoryStore.FolderName)))
        {
            foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
            {
                if (SyncJson.Parse(File.ReadAllBytes(path)) is not { } backup) continue;
                var target = Path.Combine(dataRoot, ReadingHistoryStore.FolderName, Path.GetFileName(dir), Path.GetFileName(path));
                var current = File.Exists(target) ? SyncJson.Parse(File.ReadAllBytes(target)) : null;
                var merged = current is null ? backup : MergedHistory(current, backup);
                if (current is not null && SyncJson.DeepEquals(merged, current)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                AtomicFile.Write(target, SyncJson.Serialize(merged));
            }
        }
    }

    static JsonObject MergedHistory(JsonObject mine, JsonObject theirs)
    {
        var result = (JsonObject)mine.DeepClone();
        if (result["deviceName"] is null && theirs["deviceName"] is { } name) result["deviceName"] = name.DeepClone();
        var deleted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { mine, theirs })
            if (file["deleted"] is JsonArray d)
                foreach (var id in d) if (id?.GetValueKind() == JsonValueKind.String) deleted.Add(id.GetValue<string>());
        if (deleted.Count > 0) result["deleted"] = new JsonArray(deleted.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        var sessions = (result["sessions"] as JsonArray ?? []).Select(n => n?.DeepClone()).OfType<JsonObject>().ToList();
        static string? Id(JsonObject s) => s["id"]?.GetValueKind() == JsonValueKind.String ? s["id"]!.GetValue<string>() : null;
        static DateTimeOffset End(JsonObject s) => SyncJson.ParseDate(s["end"]?.GetValueKind() == JsonValueKind.String ? s["end"]!.GetValue<string>() : null) ?? DateTimeOffset.MinValue;
        static DateTimeOffset Start(JsonObject s) => SyncJson.ParseDate(s["start"]?.GetValueKind() == JsonValueKind.String ? s["start"]!.GetValue<string>() : null) ?? DateTimeOffset.MinValue;
        foreach (var session in (theirs["sessions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var index = sessions.FindIndex(s => Id(s) == Id(session));
            if (index >= 0 && End(sessions[index]) >= End(session)) continue;
            if (index >= 0) sessions[index] = (JsonObject)session.DeepClone();
            else sessions.Add((JsonObject)session.DeepClone());
        }
        result["sessions"] = new JsonArray(sessions.OrderBy(Start).Cast<JsonNode?>().ToArray());
        return result;
    }

    /// <summary>Takes every group in a settings file (an export, or a backup's), dated now so it goes to the other devices too. Returns the groups taken.</summary>
    public static List<string> ImportSettings(string dataRoot, byte[] file, DateTimeOffset date)
    {
        if (SyncedSettings.Parse(file) is not { } imported) throw new InvalidDataException("Not a settings file");
        var changes = new SyncedSettings();
        var taken = new List<string>();
        foreach (var (group, _) in imported.Entries)
        {
            if (imported.Values(group) is not { } values) continue;
            changes.SetGroup(group, (JsonObject)values.DeepClone(), date);
            taken.Add(group);
        }
        if (taken.Count == 0) throw new InvalidDataException("Not a settings file");
        RecordStore.WriteSettings(dataRoot, changes);
        return taken;
    }
}
