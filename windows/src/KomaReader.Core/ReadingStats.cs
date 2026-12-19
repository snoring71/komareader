using System.Globalization;

namespace KomaReader.Core;

/// <summary>
/// Totals worked out from reading sessions, the same as the iPad's <c>ReadingStats</c>: per
/// day, streaks, months, years, and the breakdowns the stats screen shows. Days are local
/// calendar days, where the session started.
/// </summary>
public sealed class ReadingStats
{
    public sealed class Day(DateTime date)
    {
        public DateTime Date { get; } = date;
        public int Seconds { get; set; }
        public int Pages { get; set; }
        public int Sessions { get; set; }
        public int Finished { get; set; }
        public int Minutes => Seconds / 60;
        /// <summary>Counts toward a streak.</summary>
        public bool IsReadingDay => Sessions > 0 && (Pages > 0 || Seconds >= 60);
    }

    public sealed class Totals
    {
        public int Seconds { get; set; }
        public int Pages { get; set; }
        public int Sessions { get; set; }
        public int Finished { get; set; }
        /// <summary>Different books opened.</summary>
        public int Books { get; set; }
        public int DaysRead { get; set; }
        public int LongestSession { get; set; }
        /// <summary>Pages an hour, when there was enough reading to say.</summary>
        public double? PagesPerHour => Seconds >= 300 ? Pages / (Seconds / 3600.0) : null;
        public int AverageSession => Sessions == 0 ? 0 : Seconds / Sessions;
    }

    public sealed class Share(string id, string name, ReadingSession latest)
    {
        public string Id { get; } = id;
        public string Name { get; set; } = name;
        public int Seconds { get; set; }
        public int Pages { get; set; }
        public int Books { get; set; }
        public int Finished { get; set; }
        /// <summary>The newest session, for its cover.</summary>
        public ReadingSession Latest { get; set; } = latest;
    }

    public sealed record Streak(DateTime Start, DateTime End, int Days);

    public sealed record DeviceShare(string Device, int Seconds, int Pages);

    public sealed class YearReview
    {
        public int Year { get; init; }
        public Totals Totals { get; init; } = new();
        public int LongestStreak { get; init; }
        public int? BestMonth { get; init; }
        public Day? BestDay { get; init; }
        public List<Share> TopSeries { get; init; } = [];
        public Share? TopAuthor { get; init; }
        public List<ReadingSession> Finished { get; init; } = [];
        public int? BestWeekday { get; init; }
        public int? BestHour { get; init; }
    }

    /// <summary>The name the stats give books with no author.</summary>
    public const string UnknownAuthor = "Unknown";
    public const string UnknownAuthorKey = "\0unknown";

    public IReadOnlyList<ReadingSession> Sessions { get; }
    /// <summary>The authors of each book now (by <see cref="ReadingSession.BookKey"/>), where known.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Authors { get; }
    public DateTime Now { get; }
    public DayOfWeek FirstWeekday { get; }
    public IReadOnlyDictionary<DateTime, Day> Days { get; }
    public IReadOnlyList<Streak> Streaks { get; }

    /// <summary>A session's local start time.</summary>
    static DateTime Local(DateTimeOffset date) => date.ToLocalTime().DateTime;

    public ReadingStats(IEnumerable<ReadingSession> sessions, IReadOnlyDictionary<string, IReadOnlyList<string>>? authors = null,
        DateTime? now = null, DayOfWeek? firstWeekday = null)
    {
        Sessions = sessions.OrderBy(s => s.Start).ToList();
        Authors = authors ?? new Dictionary<string, IReadOnlyList<string>>();
        Now = now ?? DateTime.Now;
        FirstWeekday = firstWeekday ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var days = new Dictionary<DateTime, Day>();
        foreach (var session in Sessions)
        {
            var date = Local(session.Start).Date;
            if (!days.TryGetValue(date, out var day)) days[date] = day = new Day(date);
            day.Seconds += session.Seconds;
            day.Pages += session.Pages;
            day.Sessions += 1;
            if (session.Finished) day.Finished += 1;
        }
        Days = days;
        var streaks = new List<Streak>();
        foreach (var date in days.Values.Where(d => d.IsReadingDay).Select(d => d.Date).Order())
        {
            if (streaks.Count > 0 && streaks[^1].End.AddDays(1) == date)
                streaks[^1] = streaks[^1] with { End = date, Days = streaks[^1].Days + 1 };
            else
                streaks.Add(new Streak(date, date, 1));
        }
        Streaks = streaks;
    }

    public bool IsEmpty => Sessions.Count == 0;

    public Day DayAt(DateTime date) => Days.TryGetValue(date.Date, out var day) ? day : new Day(date.Date);

    public Day Today => DayAt(Now);

    // MARK: Streaks

    /// <summary>The streak still going: it ends today, or yesterday when today has no reading yet.</summary>
    public Streak? CurrentStreak => Streaks.Count > 0 && Streaks[^1].End >= Now.Date.AddDays(-1) ? Streaks[^1] : null;

    public Streak? LongestStreak => Streaks.Count == 0 ? null
        : Streaks.Aggregate((best, s) => s.Days > best.Days || s.Days == best.Days && s.End > best.End ? s : best);

    /// <summary>The longest run of days in a row from <paramref name="start"/> up to <paramref name="end"/>.</summary>
    public int LongestStreakIn(DateTime start, DateTime end)
    {
        var best = 0;
        foreach (var streak in Streaks.Where(s => s.End >= start && s.Start < end))
        {
            var from = streak.Start > start.Date ? streak.Start : start.Date;
            var to = streak.End < end.AddTicks(-1) ? streak.End : end.AddTicks(-1).Date;
            best = Math.Max(best, (to.Date - from).Days + 1);
        }
        return best;
    }

    // MARK: Totals

    public IEnumerable<ReadingSession> SessionsIn(DateTime start, DateTime end) =>
        Sessions.Where(s => Local(s.Start) >= start && Local(s.Start) < end);

    public Totals TotalsIn(DateTime start, DateTime end) => TotalsOf(SessionsIn(start, end));

    public Totals AllTime => TotalsOf(Sessions);

    static Totals TotalsOf(IEnumerable<ReadingSession> sessions)
    {
        var totals = new Totals();
        var books = new HashSet<string>();
        var days = new HashSet<DateTime>();
        foreach (var session in sessions)
        {
            totals.Seconds += session.Seconds;
            totals.Pages += session.Pages;
            totals.Sessions += 1;
            if (session.Finished) totals.Finished += 1;
            totals.LongestSession = Math.Max(totals.LongestSession, session.Seconds);
            books.Add(session.BookKey);
            days.Add(Local(session.Start).Date);
        }
        totals.Books = books.Count;
        totals.DaysRead = days.Count;
        return totals;
    }

    /// <summary>From <paramref name="count"/> − 1 days before today through today, oldest first.</summary>
    public List<Day> LastDays(int count) =>
        Enumerable.Range(0, Math.Max(0, count)).Reverse().Select(back => DayAt(Now.Date.AddDays(-back))).ToList();

    // MARK: Calendar periods

    public static (DateTime Start, DateTime End) YearRange(int year) => (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));

    public static (DateTime Start, DateTime End) MonthRange(int year, int month)
    {
        var start = new DateTime(year, month, 1);
        return (start, start.AddMonths(1));
    }

    public int CurrentYear => Now.Year;

    /// <summary>Years with any reading, newest first, always including this one.</summary>
    public List<int> Years => Sessions.Select(s => Local(s.Start).Year).Append(CurrentYear).Distinct().OrderDescending().ToList();

    /// <summary>Books finished in each month of <paramref name="year"/> (12 values).</summary>
    public int[] FinishedPerMonth(int year)
    {
        var counts = new int[12];
        var (start, end) = YearRange(year);
        foreach (var session in SessionsIn(start, end).Where(s => s.Finished)) counts[Local(session.Start).Month - 1] += 1;
        return counts;
    }

    public List<Totals> Months(int year) => Enumerable.Range(1, 12).Select(m => { var (s, e) = MonthRange(year, m); return TotalsIn(s, e); }).ToList();

    /// <summary>The sessions in which books were finished, newest first.</summary>
    public List<ReadingSession> FinishedBooks(DateTime start, DateTime end) => SessionsIn(start, end).Where(s => s.Finished).Reverse().ToList();

    // MARK: When

    /// <summary>Seconds read by the hour the session started (24 values, midnight first).</summary>
    public int[] Hours(DateTime start, DateTime end)
    {
        var hours = new int[24];
        foreach (var session in SessionsIn(start, end)) hours[Local(session.Start).Hour] += session.Seconds;
        return hours;
    }

    /// <summary>Seconds read on each day of the week, starting from the first weekday.</summary>
    public int[] Weekdays(DateTime start, DateTime end)
    {
        var weekdays = new int[7];
        foreach (var session in SessionsIn(start, end))
            weekdays[((int)Local(session.Start).DayOfWeek - (int)FirstWeekday + 7) % 7] += session.Seconds;
        return weekdays;
    }

    /// <summary>Short weekday names in the order <see cref="Weekdays"/> uses.</summary>
    public string[] WeekdaySymbols
    {
        get
        {
            var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
            return Enumerable.Range(0, 7).Select(i => names[((int)FirstWeekday + i) % 7]).ToArray();
        }
    }

    // MARK: What

    public List<Share> TopSeries(DateTime start, DateTime end, int limit = 10) =>
        Shares(SessionsIn(start, end), limit, s => s.SeriesName.ToLowerInvariant(), s => s.SeriesName);

    public List<Share> TopBooks(DateTime start, DateTime end, int limit = 10) =>
        Shares(SessionsIn(start, end), limit, s => s.BookKey, s => s.DisplayTitle);

    /// <summary>A session's book's authors: as the library has them now, else as they were when it was read.</summary>
    public List<string> AuthorsOf(ReadingSession session)
    {
        IEnumerable<string> names = Authors.TryGetValue(session.BookKey, out var now) ? now : session.Authors ?? [];
        var seen = new HashSet<string>();
        return names.Select(n => n.Trim()).Where(n => n.Length > 0 && seen.Add(n.ToLowerInvariant())).ToList();
    }

    /// <summary>The authors read most (by time). A book by two authors counts in full for each; books with no author are under <see cref="UnknownAuthor"/>.</summary>
    public List<Share> TopAuthors(DateTime start, DateTime end, int limit = 10)
    {
        var shares = new Dictionary<string, Share>();
        var books = new Dictionary<string, HashSet<string>>();
        foreach (var session in SessionsIn(start, end))
        {
            var names = AuthorsOf(session);
            var credited = names.Count == 0 ? [(UnknownAuthorKey, UnknownAuthor)] : names.Select(n => (n.ToLowerInvariant(), n)).ToList();
            foreach (var (key, name) in credited)
            {
                if (!shares.TryGetValue(key, out var share)) shares[key] = share = new Share(key, name, session);
                share.Seconds += session.Seconds;
                share.Pages += session.Pages;
                if (session.Finished) share.Finished += 1;
                if (session.Start >= share.Latest.Start) { share.Latest = session; share.Name = name; }
                if (!books.TryGetValue(key, out var set)) books[key] = set = [];
                set.Add(session.BookKey);
                share.Books = set.Count;
            }
        }
        return Sorted(shares.Values, limit);
    }

    /// <summary>Time and pages per device, most first.</summary>
    public List<DeviceShare> Devices() => Sessions.GroupBy(s => s.Device)
        .Select(g => new DeviceShare(g.Key, g.Sum(s => s.Seconds), g.Sum(s => s.Pages)))
        .OrderByDescending(d => d.Seconds).ThenBy(d => d.Device, StringComparer.Ordinal).ToList();

    static List<Share> Shares(IEnumerable<ReadingSession> sessions, int limit, Func<ReadingSession, string> key, Func<ReadingSession, string> name)
    {
        var shares = new Dictionary<string, Share>();
        var books = new Dictionary<string, HashSet<string>>();
        foreach (var session in sessions)
        {
            var id = key(session);
            if (!shares.TryGetValue(id, out var share)) shares[id] = share = new Share(id, name(session), session);
            share.Seconds += session.Seconds;
            share.Pages += session.Pages;
            if (session.Finished) share.Finished += 1;
            if (session.Start >= share.Latest.Start) { share.Latest = session; share.Name = name(session); }
            if (!books.TryGetValue(id, out var set)) books[id] = set = [];
            set.Add(session.BookKey);
            share.Books = set.Count;
        }
        return Sorted(shares.Values, limit);
    }

    static List<Share> Sorted(IEnumerable<Share> shares, int limit) =>
        shares.OrderByDescending(s => s.Seconds).ThenBy(s => s.Name, StringComparer.Ordinal).Take(limit).ToList();

    // MARK: Year in review

    public YearReview Review(int year)
    {
        var (start, end) = YearRange(year);
        var months = Months(year);
        var bestMonthIndex = Enumerable.Range(0, 12).MaxBy(i => months[i].Seconds);
        var bestDay = Days.Values.Where(d => d.Date >= start && d.Date < end && d.Pages > 0)
            .OrderByDescending(d => d.Pages).ThenBy(d => d.Date).FirstOrDefault();
        var weekdays = Weekdays(start, end);
        var hours = Hours(start, end);
        var bestWeekday = Enumerable.Range(0, 7).MaxBy(i => weekdays[i]);
        var bestHour = Enumerable.Range(0, 24).MaxBy(i => hours[i]);
        return new YearReview
        {
            Year = year,
            Totals = TotalsIn(start, end),
            LongestStreak = LongestStreakIn(start, end),
            BestMonth = months[bestMonthIndex].Seconds > 0 ? bestMonthIndex + 1 : null,
            BestDay = bestDay,
            TopSeries = TopSeries(start, end, 3),
            TopAuthor = TopAuthors(start, end, 2).FirstOrDefault(a => a.Id != UnknownAuthorKey),
            Finished = FinishedBooks(start, end).AsEnumerable().Reverse().ToList(),
            BestWeekday = weekdays[bestWeekday] > 0 ? bestWeekday : null,
            BestHour = hours[bestHour] > 0 ? bestHour : null,
        };
    }

    // MARK: Heatmap

    /// <summary>The weeks of <paramref name="year"/> as columns of 7 days (first weekday on top), padded with null.</summary>
    public List<Day?[]> HeatmapWeeks(int year)
    {
        var first = new DateTime(year, 1, 1);
        var lead = ((int)first.DayOfWeek - (int)FirstWeekday + 7) % 7;
        var cells = new List<Day?>(Enumerable.Repeat<Day?>(null, lead));
        for (var date = first; date.Year == year; date = date.AddDays(1)) cells.Add(DayAt(date));
        while (cells.Count % 7 != 0) cells.Add(null);
        return Enumerable.Range(0, cells.Count / 7).Select(w => cells.Skip(w * 7).Take(7).ToArray()).ToList();
    }

    /// <summary>Three limits for the heatmap's four shades, from the year's reading days.</summary>
    public int[] HeatmapLevels(int year, Func<Day, int> value)
    {
        var values = Days.Values.Where(d => d.Date.Year == year).Select(value).Where(v => v > 0).Order().ToList();
        if (values.Count == 0) return [1, 2, 3];
        int At(double fraction) => values[Math.Min(values.Count - 1, (int)((values.Count - 1) * fraction))];
        var levels = new[] { At(0.25), At(0.5), At(0.75) };
        for (var i = 1; i < levels.Length; i++) if (levels[i] <= levels[i - 1]) levels[i] = levels[i - 1] + 1;
        return levels;
    }

    /// <summary>The shade of a day: 0 (none) to 4 (most).</summary>
    public static int Level(int value, int[] limits) => value <= 0 ? 0 : 1 + limits.Count(l => value > l);
}
