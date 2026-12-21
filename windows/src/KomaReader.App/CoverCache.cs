using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace KomaReader.App;

/// <summary>
/// Small cover images for the library grid, kept on this PC in
/// %LOCALAPPDATA%\KomaReader\Thumbnails\&lt;bookId&gt;.jpg, like the iPad's thumbnails. Made from,
/// in order: the cover edited on another device (<c>covers\&lt;id&gt;.custom.jpg</c>); the record's
/// cover edit (page, crop, rotation) applied to the synced default cover or the book's page;
/// the synced default cover; or the book's first page. Made again when the record's cover
/// edit is newer than the thumbnail.
/// </summary>
public sealed class CoverCache
{
    public const int Height = 600;

    readonly Library library;
    readonly string directory = Path.Combine(AppSettings.Directory, "Thumbnails");
    readonly SemaphoreSlim workers = new(3, 3);
    readonly HashSet<string> running = [];
    readonly HashSet<string> failed = [];

    // When each thumbnail was made and when each synced cover file last changed, read once from
    // the folders in the background and then kept up to date, so the grid never touches the disk
    // (or iCloud) to decide whether a cover is current.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> made = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> synced = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> outdated = new();
    volatile bool warm;

    /// <summary>Raised on any thread when a book's thumbnail is ready.</summary>
    public event Action<string>? Ready;

    /// <summary>Raised on any thread when a book's thumbnail is out of date and should be asked for again.</summary>
    public event Action<string>? Outdated;

    public CoverCache(Library library)
    {
        this.library = library;
        Directory.CreateDirectory(directory);
        library.CoverFileChanged += SyncedCoverChanged;
        _ = Task.Run(Warm);
    }

    void Warm()
    {
        try
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.jpg"))
                made[Path.GetFileNameWithoutExtension(file.Name)] = file.LastWriteTimeUtc;
            foreach (var file in library.Members.SelectMany(m => new DirectoryInfo(m.Store.CoversDirectory).EnumerateFiles("*.jpg")))
            {
                if (IsCloudOnly(file.Attributes)) continue;
                var id = file.Name.Split('.')[0];
                synced.AddOrUpdate(id, file.LastWriteTimeUtc, (_, old) => old > file.LastWriteTimeUtc ? old : file.LastWriteTimeUtc);
            }
        }
        catch (Exception e) { Log.Error("Reading cover dates", e); }
        warm = true;
    }

    static bool IsCloudOnly(FileAttributes attributes) =>
        ((int)attributes & (0x400000 | 0x40000 | (int)FileAttributes.Offline)) != 0;

    /// <summary>A synced cover arrived, changed or finished downloading: remake that book's thumbnail.</summary>
    void SyncedCoverChanged(string bookId)
    {
        var local = library.Members.SelectMany(m => new[] { m.Store.CoverPath(bookId), m.Store.CoverPath(bookId, custom: true) })
            .Select(p => new System.IO.FileInfo(p))
            .Where(f => f.Exists && !IsCloudOnly(f.Attributes))
            .ToList();
        if (local.Count == 0) return;
        synced[bookId] = local.Max(f => f.LastWriteTimeUtc);
        outdated[bookId] = DateTime.UtcNow;
        lock (running) failed.Remove(bookId);
        Outdated?.Invoke(bookId);
    }

    /// <summary>The book's cover changed here (edited, reset or regenerated): make its thumbnail again.</summary>
    public void Invalidate(string bookId)
    {
        outdated[bookId] = DateTime.UtcNow;
        lock (running) failed.Remove(bookId);
        Outdated?.Invoke(bookId);
    }

    public string PathFor(string bookId) => Path.Combine(directory, $"{bookId}.jpg");

    /// <summary>Where a book's library thumbnail is kept (its edited cover, as the grid shows it).</summary>
    public static string ThumbnailPath(string bookId) => Path.Combine(AppSettings.Directory, "Thumbnails", $"{bookId}.jpg");

    /// <summary>The thumbnail if it is made and up to date; otherwise null (and one is queued).</summary>
    public string? Get(LibraryBook book)
    {
        var path = PathFor(book.BookId);
        DateTime? when = made.TryGetValue(book.BookId, out var known) ? known : null;
        if (when is null && !warm)
        {
            var info = new System.IO.FileInfo(path);
            if (info.Exists) when = made[book.BookId] = info.LastWriteTimeUtc;
        }
        if (when is { } m && !IsStale(book, m)) return path;
        Request(book);
        return when is null ? null : path;
    }

    bool IsStale(LibraryBook book, DateTime madeAt)
    {
        if (outdated.ContainsKey(book.BookId)) return true;
        if (book.Record?.Cover?.UpdatedAt is { } edited && edited.UtcDateTime > madeAt && edited != CoverEdit.AutomaticDate) return true;
        // A cover synced since the thumbnail was made.
        return synced.TryGetValue(book.BookId, out var changed) && changed > madeAt;
    }

    void Request(LibraryBook book)
    {
        lock (running)
        {
            if (failed.Contains(book.BookId) || !running.Add(book.BookId)) return;
        }
        _ = Task.Run(async () =>
        {
            await workers.WaitAsync();
            var started = DateTime.UtcNow;
            try
            {
                var jpeg = await MakeAsync(book);
                if (jpeg is null)
                {
                    lock (running) failed.Add(book.BookId);
                    return;
                }
                AtomicFile.Write(PathFor(book.BookId), jpeg);
                // Dated from the start, so a change that landed while it was being made still counts as newer.
                made[book.BookId] = started;
                if (outdated.TryGetValue(book.BookId, out var marked) && marked < started)
                    outdated.TryRemove(new KeyValuePair<string, DateTime>(book.BookId, marked));
                Ready?.Invoke(book.BookId);
            }
            catch (Exception e)
            {
                lock (running) failed.Add(book.BookId);
                Log.Error($"Cover for {book.File.RelativePath}", e);
            }
            finally
            {
                workers.Release();
                lock (running) running.Remove(book.BookId);
            }
        });
    }

    async Task<byte[]?> MakeAsync(LibraryBook book)
    {
        // In All Libraries, from the book's own library.
        var store = library.Own(book).Store;
        var custom = store.CoverPath(book.BookId, custom: true);
        if (File.Exists(custom)) return await ScaleAsync(await File.ReadAllBytesAsync(custom), null);

        var edit = book.Record?.Cover;
        var defaultCover = store.CoverPath(book.BookId);
        var hasDefault = File.Exists(defaultCover);
        if (edit is not null && !edit.IsDefault)
        {
            // The edit's page, from the synced default cover (page 0) or the book itself.
            byte[]? page = edit.Page == 0 && hasDefault ? await File.ReadAllBytesAsync(defaultCover) : await PageAsync(book, edit.Page);
            if (page is not null) return await ScaleAsync(page, edit);
        }
        if (hasDefault) return await ScaleAsync(await File.ReadAllBytesAsync(defaultCover), null);
        // Komga and Kavita have covers of their own, so their books aren't downloaded for one.
        if (await library.ServerCoverAsync(book) is { Length: > 0 } server) return await ScaleAsync(server, null);
        return await PageAsync(book, 0) is { } first ? await ScaleAsync(first, null) : null;
    }

    /// <summary>A page of the book, fetching a network library's book for the purpose when it isn't downloaded.</summary>
    Task<byte[]?> PageAsync(LibraryBook book, int page) => library.WithBookFileAsync(book, file => BookPageAsync(file, page));

    public static Task<byte[]?> BookPageAsync(LibraryBook book, int page) => BookPageAsync(book.File, page);

    public static async Task<byte[]?> BookPageAsync(ScannedBook file, int page)
    {
        using var source = BookSource.Open(file);
        return await source.PageAsync(Math.Min(page, Math.Max(0, source.PageCount - 1)));
    }

    /// <summary>Rotates, crops (fractions of the rotated page) and scales an image to <see cref="Height"/>.</summary>
    public static async Task<byte[]> ScaleAsync(byte[] image, CoverEdit? edit, int targetHeight = Height)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(image.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        var rotation = ((edit?.Rotation ?? 0) % 360 + 360) % 360;
        var turned = rotation is 90 or 270;
        double width = turned ? decoder.OrientedPixelHeight : decoder.OrientedPixelWidth;
        double height = turned ? decoder.OrientedPixelWidth : decoder.OrientedPixelHeight;
        var crop = edit?.Crop is { Length: 4 } c ? c : [0, 0, 1, 1];
        // Scale so the cropped part comes out Height pixels tall (never enlarged).
        var scale = Math.Min(1, targetHeight / Math.Max(1, height * crop[3]));
        var scaledW = Math.Max(1, (uint)Math.Round(width * scale));
        var scaledH = Math.Max(1, (uint)Math.Round(height * scale));
        var transform = new BitmapTransform
        {
            // Scaled size is before rotation.
            ScaledWidth = turned ? scaledH : scaledW,
            ScaledHeight = turned ? scaledW : scaledH,
            Rotation = rotation switch
            {
                90 => BitmapRotation.Clockwise90Degrees,
                180 => BitmapRotation.Clockwise180Degrees,
                270 => BitmapRotation.Clockwise270Degrees,
                _ => BitmapRotation.None,
            },
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var x = (uint)Math.Clamp(Math.Round(crop[0] * scaledW), 0, scaledW - 1);
        var y = (uint)Math.Clamp(Math.Round(crop[1] * scaledH), 0, scaledH - 1);
        transform.Bounds = new BitmapBounds
        {
            X = x, Y = y,
            Width = (uint)Math.Clamp(Math.Round(crop[2] * scaledW), 1, scaledW - x),
            Height = (uint)Math.Clamp(Math.Round(crop[3] * scaledH), 1, scaledH - y),
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
            new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.85, Windows.Foundation.PropertyType.Single) });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform.Bounds.Width, transform.Bounds.Height, 96, 96,
            pixels.DetachPixelData());
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
