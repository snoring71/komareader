namespace KomaReader.Core;

/// <summary>A page as the reader shows it: a whole image, or one half of an image holding two pages.</summary>
public readonly record struct DisplayPage(int Page, DisplayPage.Part Half = DisplayPage.Part.Whole)
{
    public enum Part { Whole, Left, Right }

    public bool IsHalf => Half != Part.Whole;

    public override string ToString() => Half switch { Part.Left => $"{Page}L", Part.Right => $"{Page}R", _ => $"{Page}" };
}

/// <summary>
/// Which pages share the screen, the same as the iPad app's <c>SpreadLayout</c>, so a book
/// pairs its pages the same way (and its crops and bookmarks land on the same sides) on both.
/// </summary>
public static class SpreadLayout
{
    /// <summary>
    /// The pages in reading order. An image for which <paramref name="split"/> is true becomes
    /// two pages: its left half first in left-to-right books, its right half first otherwise.
    /// </summary>
    public static List<DisplayPage> DisplayPages(int pageCount, bool rightToLeft, Func<int, bool> split)
    {
        var result = new List<DisplayPage>(Math.Max(0, pageCount));
        for (var page = 0; page < pageCount; page++)
        {
            if (split(page))
            {
                result.Add(new DisplayPage(page, rightToLeft ? DisplayPage.Part.Right : DisplayPage.Part.Left));
                result.Add(new DisplayPage(page, rightToLeft ? DisplayPage.Part.Left : DisplayPage.Part.Right));
            }
            else
            {
                result.Add(new DisplayPage(page));
            }
        }
        return result;
    }

    /// <summary>
    /// Groups display pages into screens, in reading order. In two-page mode the first page
    /// stands alone, the two halves of a split image share a screen, unsplit wide images stand
    /// alone, and other pages pair up. A page in <paramref name="joined"/> shares a screen with
    /// the next page in any layout; a page in <paramref name="alone"/> stands on its own in
    /// two-page mode, so the pairs after it move on by one.
    /// </summary>
    public static List<List<DisplayPage>> Spreads(IReadOnlyList<DisplayPage> pages, bool twoPage, Func<int, bool> isWide,
        IReadOnlySet<int>? joined = null, IReadOnlySet<int>? alone = null)
    {
        joined ??= new HashSet<int>();
        alone ??= new HashSet<int>();
        var result = new List<List<DisplayPage>>();
        if (pages.Count == 0) return result;
        bool JoinsNext(int i) => i + 1 < pages.Count && !pages[i].IsHalf && !pages[i + 1].IsHalf && joined.Contains(pages[i].Page);
        bool HalvesStart(int i) => i + 1 < pages.Count && pages[i].IsHalf && pages[i + 1].IsHalf && pages[i].Page == pages[i + 1].Page;
        bool Pairable(int i) => i < pages.Count && !pages[i].IsHalf && !isWide(pages[i].Page) && !alone.Contains(pages[i].Page);

        var index = 0;
        if (!twoPage)
        {
            while (index < pages.Count)
            {
                if (JoinsNext(index)) { result.Add([pages[index], pages[index + 1]]); index += 2; }
                else { result.Add([pages[index]]); index += 1; }
            }
            return result;
        }
        if (JoinsNext(0) || HalvesStart(0)) { result.Add([pages[0], pages[1]]); index = 2; }
        else { result.Add([pages[0]]); index = 1; }
        while (index < pages.Count)
        {
            if (JoinsNext(index) || HalvesStart(index)
                || (Pairable(index) && Pairable(index + 1) && !JoinsNext(index + 1)))
            {
                result.Add([pages[index], pages[index + 1]]);
                index += 2;
            }
            else
            {
                result.Add([pages[index]]);
                index += 1;
            }
        }
        return result;
    }

    /// <summary>
    /// The page table as the layout uses it: hidden pages (never all of them), joined pages, and
    /// lone pages, with <c>shift</c> making the first shown page after the cover stand alone.
    /// </summary>
    public static (HashSet<int> Hidden, HashSet<int> Joined, HashSet<int> Alone) Table(PageTable? table, int pageCount)
    {
        if (table is null) return ([], [], []);
        var hidden = table.Hidden.Where(p => p < pageCount).ToHashSet();
        if (hidden.Count >= pageCount) hidden = [];
        var alone = table.Alone.ToHashSet();
        if (table.Shift)
        {
            var shown = Enumerable.Range(0, pageCount).Where(p => !hidden.Contains(p)).Skip(1).Take(1).ToList();
            if (shown.Count == 1) alone.Add(shown[0]);
        }
        return (hidden, table.Joined.ToHashSet(), alone);
    }

    /// <summary>The first screen that shows any part of image <paramref name="page"/>.</summary>
    public static int SpreadIndex(int page, IReadOnlyList<List<DisplayPage>> spreads)
    {
        for (var i = 0; i < spreads.Count; i++)
            if (spreads[i].Any(p => p.Page == page)) return i;
        var before = -1;
        for (var i = 0; i < spreads.Count; i++)
            if ((spreads[i].Count > 0 ? spreads[i][0].Page : 0) < page) before = i;
        return Math.Max(0, Math.Min(Math.Max(before, 0), spreads.Count - 1));
    }
}
