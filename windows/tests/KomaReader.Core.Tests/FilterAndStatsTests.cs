using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

/// <summary>File names, filters, reading history and stats: each must agree with the iPad's.</summary>
public sealed class FilterAndStatsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "koma-stats-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    [Theory]
    [InlineData("ARIA 第02巻", "ARIA", "2")]
    [InlineData("ARIA 第10巻", "ARIA", "10")]
    [InlineData("よつばと! 15巻", "よつばと!", "15")]
    [InlineData("Starfall 3", "Starfall", "3")]
    [InlineData("Saga 001 (2012) (Digital) [Empire]", "Saga", "1")]
    [InlineData("Saga - 054", "Saga", "54")]
    [InlineData("Berserk Vol. 41", "Berserk", "41")]
    [InlineData("Berserk v02", "Berserk", "2")]
    [InlineData("One_Piece_Volume_100", "One Piece", "100")]
    [InlineData("Batman #12", "Batman", "12")]
    [InlineData("20th Century Boys 03", "20th Century Boys", "3")]
    [InlineData("Chainsaw Man ch. 97.5", "Chainsaw Man", "97.5")]
    [InlineData("ＡＲＩＡ 第０２巻", "ARIA", "2")]
    public void FileNamesGiveSeriesAndNumber(string title, string series, string number)
    {
        var data = FileNameReader.Read(title);
        Assert.Equal(series, data.Series);
        Assert.Equal(number, data.Number);
    }

    [Fact]
    public void FileNamesGiveAuthorsYearsAndPublishers()
    {
        var aria = FileNameReader.Read("[天野こずえ] ARIA 第07巻");
        Assert.Equal(["天野こずえ"], aria.Writers!);
        Assert.Equal(("ARIA", "7"), (aria.Series, aria.Number));
        var general = FileNameReader.Read("(一般コミック) [あずまきよひこ] よつばと! v01");
        Assert.Equal(("よつばと!", "1"), (general.Series, general.Number));
        Assert.Equal(["原作 太郎", "作画 花子"], FileNameReader.Read("[原作 太郎×作画 花子] タイトル 第3巻").Writers!);
        var complete = FileNameReader.Read("ARIA 全12巻 第03巻");
        Assert.Equal((12, "3", "ARIA"), (complete.Count, complete.Number, complete.Series));
        var western = FileNameReader.Read("Saga v03 (2019) (Image Comics)");
        Assert.Equal((2019, "Image Comics", "3"), (western.Year, western.Publisher, western.Number));
        var digital = FileNameReader.Read("Saga 001 (2012) (Digital) (Zone-Empire)");
        Assert.Equal((2012, null, "Saga"), (digital.Year, digital.Publisher, digital.Series));
        Assert.Equal(["天野こずえ"], FileNameReader.Read("［天野こずえ］ ARIA 第０２巻").Writers!);
        Assert.Null(FileNameReader.Read("[Group] [Title]").Writers);
        Assert.Equal(("Maus", null), (FileNameReader.Read("Maus").Series, FileNameReader.Read("Maus").Number));
        Assert.Equal("1984", FileNameReader.Read("1984").Series);
        Assert.Equal("Akira", FileNameReader.Read("Akira (Colour) [Kodansha]").Series);
    }

    [Fact]
    public void TheFolderNamesTheSeriesWhenTheFileDoesNot()
    {
        var only = FileNameReader.Read("第07巻", "Manga/[天野こずえ] ARIA");
        Assert.Equal(("ARIA", "7"), (only.Series, only.Number));
        Assert.Equal(["天野こずえ"], only.Writers!);
        Assert.Equal("Berserk", FileNameReader.Read("v02", "Berserk").Series);
        Assert.Equal("1984", FileNameReader.Read("1984", "Orwell").Series);
    }

    [Fact]
    public void TypedSearchBecomesRules()
    {
        var filter = LibraryFilter.Parse("author:\"Kozue Amano\" year:2010-2015 rating:>3 is:favorite not:read status:bogus aria");
        Assert.Equal("aria status:bogus", string.Join(" ", filter.Text!.Split(' ').Order()));
        Assert.Collection(filter.Rules,
            r => Assert.Equal(("author", "contains", "Kozue Amano"), (r.Field, r.Op, r.Values[0])),
            r => Assert.Equal(("year", "between", "2010,2015"), (r.Field, r.Op, string.Join(",", r.Values))),
            r => Assert.Equal(("rating", "atLeast", "4"), (r.Field, r.Op, r.Values[0])),
            r => Assert.Equal(("favorite", "isTrue"), (r.Field, r.Op)),
            r => Assert.Equal(("status", "isNoneOf", "read"), (r.Field, r.Op, r.Values[0])));
        var back = LibraryFilter.FromJson(filter.ToJson());
        Assert.Equal(filter.Rules.Select(r => r.Summary), back.Rules.Select(r => r.Summary));
        Assert.Equal("★ 4+", filter.Rules[2].Summary);
    }

    [Fact]
    public void RulesMatchBooks()
    {
        var record = new BookRecord("B", new FileInfo { Path = "ARIA/[天野こずえ] ARIA 第07巻.cbz" });
        record.Tags = new TagsGroup { Value = ["To Read"], UpdatedAt = DateTimeOffset.UtcNow };
        var book = new LibraryBook(new ScannedBook("C:/Comics/ARIA/[天野こずえ] ARIA 第07巻.cbz", "ARIA/[天野こずえ] ARIA 第07巻.cbz", BookFormat.Zip, 10, null), "B", record);
        var now = DateTimeOffset.UtcNow;
        Assert.True(LibraryFilter.Parse("author:天野 series:aria tag:\"to read\" format:cbz status:unread").Matches(book, now, _ => true));
        Assert.False(LibraryFilter.Parse("is:favorite").Matches(book, now, _ => true));
        Assert.Equal("7", book.Number);
        Assert.Equal("ARIA 7", book.DisplayTitle);
    }

    [Fact]
    public void HistoryIsSavedPerDeviceAndDeletionsHide()
    {
        var store = new ReadingHistoryStore(dir);
        var start = new DateTimeOffset(2026, 12, 18, 20, 0, 0, TimeSpan.Zero);
        var session = new ReadingSession { LibraryId = "L", BookId = "B", Title = "ARIA 第07巻", Series = "ARIA", Number = "7", Start = start, End = start.AddMinutes(10), Seconds = 600, Pages = 40, PageCount = 180 };
        store.Save(session, "windows-1", "Windows");
        session.Seconds = 700;
        store.Save(session, "windows-1", "Windows");
        store.Save(new ReadingSession { Id = "OTHER", LibraryId = "L", BookId = "C", Title = "c", Start = start.AddDays(1), End = start.AddDays(1), Seconds = 30 }, "ipad-2", "Zach's iPad");
        Assert.True(File.Exists(Path.Combine(dir, "History", "windows-1", "2026-12.json")));
        var (sessions, names) = store.Load();
        Assert.Equal(2, sessions.Count);
        Assert.Equal(700, sessions[0].Seconds);
        Assert.Equal("windows-1", sessions[0].Device);
        Assert.Equal("Zach's iPad", names["ipad-2"]);
        store.Delete(["OTHER"], "windows-1", "Windows", start);
        Assert.Single(store.Load().Sessions);
    }

    [Fact]
    public void TrackerCountsPagesTimeAndFinishing()
    {
        var tracker = new ReadingTracker("L", "B") { Title = "b", PageCount = 4 };
        var t = DateTimeOffset.UtcNow;
        tracker.Note([0], atEnd: false, t);
        tracker.Note([1, 2], atEnd: false, t.AddSeconds(20));
        tracker.Note([3], atEnd: true, t.AddMinutes(30));
        var session = tracker.End(t.AddMinutes(30));
        Assert.NotNull(session);
        Assert.Equal(4, session!.Pages);
        Assert.Equal(20 + 300, session.Seconds);
        Assert.True(session.Finished);
        // A glance isn't kept.
        tracker.Note([0], atEnd: false, t);
        Assert.Null(tracker.End(t.AddSeconds(2)));
    }

    [Fact]
    public void StatsCountDaysStreaksAndShares()
    {
        var today = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Local);
        ReadingSession S(int daysBack, int seconds, string series, bool finished = false) => new()
        {
            LibraryId = "L", BookId = series + daysBack, Title = series, Series = series,
            Start = new DateTimeOffset(today.AddDays(-daysBack)), End = new DateTimeOffset(today.AddDays(-daysBack)),
            Seconds = seconds, Pages = seconds / 60, Finished = finished, Device = "windows-1",
        };
        var stats = new ReadingStats([S(0, 600, "ARIA"), S(1, 1200, "ARIA", true), S(2, 300, "Saga"), S(5, 600, "Saga")],
            now: today, firstWeekday: DayOfWeek.Sunday);
        Assert.Equal(3, stats.CurrentStreak!.Days);
        Assert.Equal(3, stats.LongestStreak!.Days);
        var (start, end) = ReadingStats.YearRange(2026);
        Assert.Equal("ARIA", stats.TopSeries(start, end)[0].Name);
        Assert.Equal(1, stats.FinishedPerMonth(2026)[11]);
        Assert.Equal(ReadingStats.UnknownAuthor, stats.TopAuthors(start, end)[0].Name);
        Assert.Equal(4, stats.Review(2026).Totals.DaysRead);
        Assert.Equal(53, stats.HeatmapWeeks(2026).Count);
    }
}
