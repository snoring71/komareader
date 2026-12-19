namespace KomaReader.Core;

/// <summary>
/// Records one book's reading as a <see cref="ReadingSession"/>, the same way as the iPad's
/// <c>ReadingHistory</c>: time counts while pages are on screen (a long pause on one page counts
/// for at most five minutes), each page once, and finishing only when the last screen is reached
/// on a book that wasn't Read. A glance at a book opened by mistake isn't kept.
/// </summary>
public sealed class ReadingTracker(string libraryId, string bookId)
{
    public string LibraryId { get; } = libraryId;
    public string BookId { get; } = bookId;

    /// <summary>What the book is called, for the session.</summary>
    public string Title { get; set; } = "";
    public string? Series { get; set; }
    public string? Number { get; set; }
    public List<string>? Authors { get; set; }
    public int PageCount { get; set; }
    /// <summary>It was Read when the reader opened it, so reaching the end again doesn't count as finishing.</summary>
    public bool WasFinished { get; set; }

    string id = NewId();
    DateTimeOffset start, lastEvent;
    double seconds;
    readonly HashSet<int> pages = [];
    int fromPage, toPage, screens;
    bool finished, live;

    static string NewId() => Guid.NewGuid().ToString().ToUpperInvariant();

    public bool IsLive => live;

    /// <summary>The reader shows <paramref name="shown"/>; <paramref name="atEnd"/> when the last screen is showing.</summary>
    public void Note(IReadOnlyList<int> shown, bool atEnd, DateTimeOffset now, bool resumed = false)
    {
        if (!live)
        {
            id = NewId();
            live = true;
            start = lastEvent = now;
            seconds = 0;
            pages.Clear();
            fromPage = toPage = shown.Count > 0 ? shown[0] : 0;
            screens = 1;
            finished = false;
            // Back in the window on the page left before, whose pages were counted then.
            if (!resumed) pages.UnionWith(shown);
        }
        else
        {
            seconds += Idle(now);
            lastEvent = now;
            if (shown.Count > 0 && shown[0] != toPage) screens += 1;
            pages.UnionWith(shown);
            if (shown.Count > 0) toPage = shown[0];
        }
        if (atEnd && !WasFinished) finished = true;
    }

    double Idle(DateTimeOffset now) => Math.Min(Math.Max(0, (now - lastEvent).TotalSeconds), ReadingSession.IdleLimit.TotalSeconds);

    /// <summary>The session as it stands now, or null when nothing is being read.</summary>
    public ReadingSession? Current(DateTimeOffset now) => !live ? null : new ReadingSession
    {
        Id = id,
        LibraryId = LibraryId,
        BookId = BookId,
        Title = Title,
        Series = Series,
        Number = Number,
        Authors = Authors is { Count: > 0 } ? Authors : null,
        Start = start,
        End = now,
        Seconds = (int)Math.Round(seconds + Idle(now)),
        Pages = pages.Count,
        FromPage = fromPage,
        ToPage = toPage,
        PageCount = PageCount,
        Finished = finished,
    };

    /// <summary>Worth keeping: some reading, not a glance at a book opened by mistake.</summary>
    public bool IsWorthKeeping(ReadingSession session) =>
        session.Finished || session.Seconds >= 15 || screens > 1 && session.Seconds >= 3;

    /// <summary>Ends the session (the window closed or was left). Returns it when it is worth saving.</summary>
    public ReadingSession? End(DateTimeOffset now)
    {
        if (Current(now) is not { } session) return null;
        live = false;
        // Finishing again in the same window (after leaving it) doesn't count twice.
        if (session.Finished) WasFinished = true;
        return IsWorthKeeping(session) ? session : null;
    }

    /// <summary>The book is being read again (progress reset): finishing it counts again.</summary>
    public void ReadingAgain() => WasFinished = false;
}
