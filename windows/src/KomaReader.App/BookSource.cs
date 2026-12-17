using KomaReader.Core;
using SharpCompress.Archives;

namespace KomaReader.App;

/// <summary>A book's pages, in the shared page order, from an archive, a folder of images or a PDF.</summary>
public abstract class BookSource : IDisposable
{
    public abstract int PageCount { get; }

    /// <summary>The bytes of an image page (PNG for PDF pages).</summary>
    public abstract Task<byte[]?> PageAsync(int index);

    public virtual void Dispose() { }

    public static BookSource Open(ScannedBook book) => book.Format switch
    {
        BookFormat.Folder => new FolderSource(book.FullPath),
        BookFormat.Pdf => new PdfSource(book.FullPath),
        _ => new ArchiveSource(book.FullPath),
    };
}

/// <summary>CBZ, CBR (RAR 4 and 5), CB7 and CBT through SharpCompress.</summary>
sealed class ArchiveSource : BookSource
{
    readonly IArchive archive;
    readonly List<IArchiveEntry> entries;
    readonly SemaphoreSlim gate = new(1, 1);

    public ArchiveSource(string path)
    {
        archive = ArchiveFactory.Open(path);
        var pages = archive.Entries.Where(e => !e.IsDirectory && e.Key is { } key && LibraryScanner.IsPage(key))
            .ToDictionary(e => e.Key!.Replace('\\', '/'), e => e);
        entries = PageOrder.Sorted(pages.Keys).Select(k => pages[k]).ToList();
    }

    public override int PageCount => entries.Count;

    public override async Task<byte[]?> PageAsync(int index)
    {
        if (index < 0 || index >= entries.Count) return null;
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    using var stream = entries[index].OpenEntryStream();
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
                catch (Exception)
                {
                    // One bad page must not blank the whole book.
                    return null;
                }
            });
        }
        finally
        {
            gate.Release();
        }
    }

    public override void Dispose() => archive.Dispose();
}

sealed class FolderSource : BookSource
{
    readonly List<string> files;

    public FolderSource(string folder)
    {
        var names = Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => n is not null && LibraryScanner.IsPage(n)).Cast<string>();
        files = PageOrder.Sorted(names).Select(n => Path.Combine(folder, n)).ToList();
    }

    public override int PageCount => files.Count;

    public override async Task<byte[]?> PageAsync(int index)
    {
        if (index < 0 || index >= files.Count) return null;
        try { return await File.ReadAllBytesAsync(files[index]); }
        catch (IOException) { return null; }
    }
}

/// <summary>PDF pages rendered by Windows (Windows.Data.Pdf).</summary>
sealed class PdfSource : BookSource
{
    readonly Windows.Data.Pdf.PdfDocument document;

    public PdfSource(string path)
    {
        var file = Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask().GetAwaiter().GetResult();
        document = Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask().GetAwaiter().GetResult();
    }

    public override int PageCount => (int)document.PageCount;

    public override async Task<byte[]?> PageAsync(int index)
    {
        if (index < 0 || index >= PageCount) return null;
        using var page = document.GetPage((uint)index);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        // About 2400 px tall: sharp on a 4K screen without being huge.
        var scale = 2400 / Math.Max(1, page.Size.Height);
        await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationHeight = (uint)(page.Size.Height * scale) });
        var bytes = new byte[stream.Size];
        using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
