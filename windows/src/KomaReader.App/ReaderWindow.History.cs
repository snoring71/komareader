using KomaReader.Core;
using Microsoft.UI.Xaml;

namespace KomaReader.App;

/// <summary>
/// Records reading sessions in this PC's History/ folder, as the iPad does, so reading on the
/// PC counts in Reading Stats on every device. A session runs while the window is in front;
/// it is saved every 3 minutes and when the window is left or closed.
/// </summary>
public sealed partial class ReaderWindow
{
    ReadingTracker? tracker;
    readonly DispatcherTimer checkpoint = new() { Interval = TimeSpan.FromMinutes(3) };

    void StartTracking()
    {
        if (source is null || tracker is not null) return;
        tracker = new ReadingTracker(library.LibraryId, book.BookId)
        {
            Title = book.Title,
            Series = string.IsNullOrWhiteSpace(book.Series) ? null : book.Series,
            Number = book.Number,
            Authors = book.Authors.ToList(),
            PageCount = source.PageCount,
            WasFinished = book.IsFinished,
        };
        checkpoint.Tick += (_, _) => SaveCheckpoint();
        checkpoint.Start();
    }

    /// <summary>The reader shows the current spread (a page turn, or back in the window).</summary>
    void NoteReading(bool resumed = false)
    {
        if (tracker is null || spreads.Count == 0 || current >= spreads.Count) return;
        var shown = spreads[current].Select(p => p.Page).Distinct().ToList();
        tracker.Note(shown, current == spreads.Count - 1, DateTimeOffset.Now, resumed);
    }

    /// <summary>The window was left or closed: the session ends and is saved if worth keeping.</summary>
    void EndReading()
    {
        if (tracker?.End(DateTimeOffset.Now) is { } session) library.SaveSession(session);
    }

    void SaveCheckpoint()
    {
        if (tracker?.Current(DateTimeOffset.Now) is { } session && tracker.IsWorthKeeping(session))
            library.SaveSession(session);
    }
}
