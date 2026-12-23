namespace KomaReader.Core;

/// <summary>Which decoded pages the reader lets go of. Pages are kept by how much memory they take, not only by how many there are.</summary>
public static class PageMemory
{
    public const int MaxPages = 12;
    /// <summary>12 ordinary scans fit in this; big or upscaled ones (about 36 MB each) don't.</summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>
    /// The pages to let go, farthest from <paramref name="current"/> first, until the rest fit.
    /// Pages in <paramref name="needed"/> (on screen, or decoded ahead for the next turns) always
    /// stay, even over the limit: letting them go would only mean decoding them again.
    /// </summary>
    public static List<int> ToDrop(IReadOnlyDictionary<int, long> pages, int current, IReadOnlySet<int> needed,
        int maxPages = MaxPages, long maxBytes = MaxBytes)
    {
        var count = pages.Count;
        var bytes = pages.Values.Sum();
        var drop = new List<int>();
        foreach (var (page, size) in pages.Where(p => !needed.Contains(p.Key)).OrderByDescending(p => Math.Abs(p.Key - current)))
        {
            if (count <= maxPages && bytes <= maxBytes) break;
            drop.Add(page);
            count--;
            bytes -= size;
        }
        return drop;
    }
}
