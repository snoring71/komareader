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

    /// <summary>Raised on any thread when a book's thumbnail is ready.</summary>
    public event Action<string>? Ready;

    public CoverCache(Library library)
    {
        this.library = library;
        Directory.CreateDirectory(directory);
    }

    public string PathFor(string bookId) => Path.Combine(directory, $"{bookId}.jpg");

    /// <summary>The thumbnail if it is made and up to date; otherwise null (and one is queued).</summary>
    public string? Get(LibraryBook book)
    {
        var path = PathFor(book.BookId);
        var info = new System.IO.FileInfo(path);
        if (info.Exists && !IsStale(book, info.LastWriteTimeUtc)) return path;
        Request(book);
        return info.Exists ? path : null;
    }

    bool IsStale(LibraryBook book, DateTime made)
    {
        if (book.Record?.Cover?.UpdatedAt is { } edited && edited.UtcDateTime > made && edited != CoverEdit.AutomaticDate) return true;
        // A cover synced since the thumbnail was made from something else.
        var custom = library.Store.CoverPath(book.BookId, custom: true);
        return File.Exists(custom) && !CloudFiles.IsCloudOnly(custom) && File.GetLastWriteTimeUtc(custom) > made;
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
            try
            {
                var jpeg = await MakeAsync(book);
                if (jpeg is null)
                {
                    lock (running) failed.Add(book.BookId);
                    return;
                }
                AtomicFile.Write(PathFor(book.BookId), jpeg);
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
        var store = library.Store;
        var custom = store.CoverPath(book.BookId, custom: true);
        if (File.Exists(custom)) return await ScaleAsync(await File.ReadAllBytesAsync(custom), null);

        var edit = book.Record?.Cover;
        var defaultCover = store.CoverPath(book.BookId);
        var hasDefault = File.Exists(defaultCover);
        if (edit is not null && !edit.IsDefault)
        {
            // The edit's page, from the synced default cover (page 0) or the book itself.
            byte[]? page = edit.Page == 0 && hasDefault ? await File.ReadAllBytesAsync(defaultCover) : await BookPageAsync(book, edit.Page);
            if (page is not null) return await ScaleAsync(page, edit);
        }
        if (hasDefault) return await ScaleAsync(await File.ReadAllBytesAsync(defaultCover), null);
        return await BookPageAsync(book, 0) is { } first ? await ScaleAsync(first, null) : null;
    }

    static async Task<byte[]?> BookPageAsync(LibraryBook book, int page)
    {
        using var source = BookSource.Open(book.File);
        return await source.PageAsync(Math.Min(page, Math.Max(0, source.PageCount - 1)));
    }

    /// <summary>Rotates, crops (fractions of the rotated page) and scales an image to <see cref="Height"/>.</summary>
    static async Task<byte[]> ScaleAsync(byte[] image, CoverEdit? edit)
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
        var scale = Math.Min(1, Height / Math.Max(1, height * crop[3]));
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
            [new KeyValuePair<string, BitmapTypedValue>("ImageQuality", new BitmapTypedValue(0.85, Windows.Foundation.PropertyType.Single))]);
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
