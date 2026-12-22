using System.Globalization;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Reading Stats, the same as the iPad's (ReadingStatsView): built from every device's reading
/// sessions in History/, with Overview, History and Year tabs, and reading goals that sync
/// through settings.json (group readingGoals).
/// </summary>
public sealed partial class LibraryWindow
{
    const string GoalsGroup = "readingGoals";
    const string YearlyGoalKey = "stats.yearlyBooksGoal";
    const string DailyGoalKey = "stats.dailyMinutesGoal";
    const int HistoryPageSize = 100;

    sealed class StatsState
    {
        public ReadingStats Stats = new(Array.Empty<ReadingSession>());
        public Dictionary<string, IReadOnlyList<string>> Authors = [];
        public Dictionary<string, string> DeviceNames = [];
        public string Tab = "overview";
        public int Year = DateTime.Now.Year;
        public string Metric = "time";
        public int HistoryShown = HistoryPageSize;
        public ScrollViewer Scroll = new();
        /// <summary>Each book's cover, looked up once however many sessions it has.</summary>
        public Dictionary<string, ImageSource?> Covers = [];
        /// <summary>The covers on screen in History, by book, to fill in when a thumbnail is ready.</summary>
        public Dictionary<string, List<(Image Image, ReadingSession Session)>> CoverImages = [];
        public bool Loaded;
    }

    StatsState? statsState;

    int YearlyGoal => (int)(new JsonValueReader(library?.Shared?.Values(GoalsGroup)).Number(YearlyGoalKey) ?? 0);
    int DailyGoal => (int)(new JsonValueReader(library?.Shared?.Values(GoalsGroup)).Number(DailyGoalKey) ?? 0);

    async void ShowStatsModal(string tab = "overview", double scrollTo = 0)
    {
        if (library is not { } lib) return;
        var p = palette;
        var state = new StatsState { Tab = tab };
        statsState = state;

        var panel = new Grid
        {
            Width = 780,
            Height = Math.Max(420, root.ActualHeight - 110),
            RowSpacing = 14,
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());

        var top = new Grid();
        top.Children.Add(new TextBlock { Text = "Reading Stats", FontSize = 22, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var goals = TextButton("Goals", () => { });
        goals.Height = 34;
        goals.CornerRadius = new CornerRadius(17);
        goals.Padding = new Thickness(14, 0, 14, 0);
        goals.Background = Look.Brush(p.Hover);
        goals.Click += (_, _) => ShowGoalsFlyout(goals, state);
        buttons.Children.Add(goals);
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.Click += (_, _) => CloseModal();
        buttons.Children.Add(close.Button);
        top.Children.Add(buttons);
        panel.Children.Add(top);

        var tabs = new MonoChoiceBar<string>(
            [("overview", "Overview"), ("history", "History"), ("year", "Year")], state.Tab, p,
            tab => { state.Tab = tab; RenderStats(state); });
        tabs.Root.Width = 330;
        tabs.Root.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(tabs.Root, 1);
        panel.Children.Add(tabs.Root);

        state.Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) };
        Grid.SetRow(state.Scroll, 2);
        panel.Children.Add(state.Scroll);
        state.Scroll.Content = StatsText("Loading…", 14, secondary: true);

        // Usually loaded within a moment: the card then opens with its stats in it, rather than
        // swapping them in while it fades in.
        var loading = lib.LoadHistoryAsync();
        await Task.WhenAny(loading, Task.Delay(250));
        if (statsState != state) return;
        var shown = !loading.IsCompleted;
        if (shown) ShowModal(panel, 840);

        List<ReadingSession> sessions;
        Dictionary<string, string> names;
        try
        {
            (sessions, names) = await loading;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Loading reading history", e);
            (sessions, names) = (new List<ReadingSession>(), new Dictionary<string, string>());
        }
        if (statsState != state) return;

        // Authors follow later edits to a book, as on the iPad: read them from the library
        // each time. Sessions from other libraries keep the authors they were saved with.
        foreach (var book in lib.Books) state.Authors[lib.Own(book).LibraryId + "/" + book.BookId] = book.Authors;
        state.DeviceNames = names;
        state.DeviceNames[lib.DeviceId] = "This PC";
        state.Stats = new ReadingStats(sessions, state.Authors);
        state.Loaded = true;
        RenderStats(state);
        if (!shown) ShowModal(panel, 840);
        if (scrollTo > 0) state.Scroll.ChangeView(null, scrollTo, null, true);
    }

    void RenderStats(StatsState state)
    {
        if (!state.Loaded) return;
        var offset = state.Scroll.VerticalOffset;
        if (state.Stats.IsEmpty)
        {
            var empty = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 80, 0, 0) };
            empty.Children.Add(new ContentPresenter { Content = Look.StatsIcon(40, palette.Secondary), HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(StatsText("No Reading Yet", 20, bold: true, center: true));
            empty.Children.Add(StatsText("Time spent reading on this PC and your other devices shows up here.", 13.5, secondary: true, center: true));
            state.Scroll.Content = empty;
            return;
        }
        state.Scroll.Content = state.Tab switch
        {
            "history" => StatsHistory(state),
            "year" => StatsYear(state),
            _ => StatsOverview(state),
        };
        state.Scroll.UpdateLayout();
        state.Scroll.ChangeView(null, offset, null, true);
    }

    // MARK: Overview

    UIElement StatsOverview(StatsState state)
    {
        var p = palette;
        var s = state.Stats;
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(0, 0, 0, 12) };

        // Today, streak, books finished this year and the last 7 days.
        var tiles = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < 4; i++) tiles.ColumnDefinitions.Add(new ColumnDefinition());
        var today = s.Today;
        var dailyGoal = DailyGoal;
        UIElement? ring = dailyGoal > 0 ? Look.ProgressRingIcon(today.Minutes / (double)dailyGoal, p) : null;
        AddTile(tiles, 0, "Today", StatsFormat.Duration(today.Seconds),
            dailyGoal > 0 ? $"Goal {dailyGoal} min" : StatsFormat.Pages(today.Pages), ring);
        var streak = s.CurrentStreak?.Days ?? 0;
        AddTile(tiles, 1, "Streak", StatsFormat.Days(streak), $"Longest {StatsFormat.Days(s.LongestStreak?.Days ?? 0)}");
        var (yearStart, yearEnd) = ReadingStats.YearRange(s.CurrentYear);
        var finished = s.FinishedBooks(yearStart, yearEnd).Count;
        AddTile(tiles, 2, $"Finished in {s.CurrentYear}", finished.ToString("N0"), GoalPace(finished, YearlyGoal, s.Now) ?? (finished == 1 ? "book" : "books"));
        var week = s.LastDays(7);
        AddTile(tiles, 3, "Last 7 Days", StatsFormat.Duration(week.Sum(d => d.Seconds)), StatsFormat.Pages(week.Sum(d => d.Pages)));
        panel.Children.Add(tiles);

        // Year and metric.
        var controls = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        controls.Children.Add(YearPicker(state));
        var metric = new MonoChoiceBar<string>([("pages", "Pages"), ("time", "Time")], state.Metric, p,
            value => { state.Metric = value; RenderStats(state); });
        metric.Root.Width = 200;
        metric.Root.HorizontalAlignment = HorizontalAlignment.Right;
        controls.Children.Add(metric.Root);
        panel.Children.Add(controls);

        Func<ReadingStats.Day, int> value = state.Metric == "pages" ? d => d.Pages : d => d.Minutes;
        string Amount(ReadingStats.Day d) => state.Metric == "pages" ? StatsFormat.Pages(d.Pages) : StatsFormat.Duration(d.Seconds);

        panel.Children.Add(Heatmap(state, value));

        // Last 30 days.
        var days = s.LastDays(30);
        var readingDays = days.Count(d => d.IsReadingDay);
        var average = readingDays == 0 ? "" : state.Metric == "pages"
            ? $"Average {StatsFormat.Pages(days.Sum(d => d.Pages) / readingDays)} a day"
            : $"Average {StatsFormat.Duration(days.Sum(d => d.Seconds) / readingDays)} a day";
        panel.Children.Add(StatsCard("Last 30 Days", BarChart(
            days.Select(d => (double)value(d)).ToList(),
            // Weekly, counted back from today.
            days.Select((d, i) => (days.Count - 1 - i) % 7 == 0 ? d.Date.ToString("MMM d", CultureInfo.CurrentCulture) : null).ToList(),
            days.Select(d => $"{d.Date:D}\n{Amount(d)}").ToList()), average));

        var (start, end) = ReadingStats.YearRange(state.Year);

        // Books finished per month.
        var perMonth = s.FinishedPerMonth(state.Year);
        var monthNames = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames;
        panel.Children.Add(StatsCard($"Books Finished in {state.Year}", BarChart(
            perMonth.Select(n => (double)n).ToList(),
            Enumerable.Range(0, 12).Select(i => (string?)monthNames[i]).ToList(),
            Enumerable.Range(0, 12).Select(i => $"{CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(i + 1)}\n{perMonth[i]} {(perMonth[i] == 1 ? "book" : "books")}").ToList()),
            $"{perMonth.Sum():N0} total"));

        // When.
        var hours = s.Hours(start, end);
        var weekdays = s.Weekdays(start, end);
        var symbols = s.WeekdaySymbols;
        var when = new Grid { ColumnSpacing = 14 };
        when.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        when.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var timeOfDay = StatsCard("Time of Day", BarChart(
            hours.Select(h => (double)h).ToList(),
            Enumerable.Range(0, 24).Select(h => h % 6 == 0 ? HourName(h) : null).ToList(),
            Enumerable.Range(0, 24).Select(h => $"{HourName(h)}\n{StatsFormat.Duration(hours[h])}").ToList()));
        var dayOfWeek = StatsCard("Day of the Week", BarChart(
            weekdays.Select(d => (double)d).ToList(),
            symbols.Select(n => (string?)n).ToList(),
            Enumerable.Range(0, 7).Select(i => $"{symbols[i]}\n{StatsFormat.Duration(weekdays[i])}").ToList()));
        Grid.SetColumn(dayOfWeek, 1);
        when.Children.Add(timeOfDay);
        when.Children.Add(dayOfWeek);
        panel.Children.Add(when);

        // Most read.
        var most = new Grid { ColumnSpacing = 14 };
        most.ColumnDefinitions.Add(new ColumnDefinition());
        most.ColumnDefinitions.Add(new ColumnDefinition());
        var series = StatsCard("Most Read Series", ShareList(s.TopSeries(start, end, 5)));
        var authors = StatsCard("Most Read Authors", ShareList(s.TopAuthors(start, end, 5)));
        Grid.SetColumn(authors, 1);
        most.Children.Add(series);
        most.Children.Add(authors);
        panel.Children.Add(most);

        // All time.
        var all = s.AllTime;
        var first = s.Sessions[0].Start.ToLocalTime();
        var facts = new (string Value, string Label)[]
        {
            (StatsFormat.Duration(all.Seconds), "Reading time"),
            (all.Pages.ToString("N0"), "Pages"),
            (all.Finished.ToString("N0"), "Books finished"),
            (all.Books.ToString("N0"), "Books opened"),
            (all.DaysRead.ToString("N0"), "Days read"),
            (all.Sessions.ToString("N0"), "Sessions"),
            (StatsFormat.Duration(all.AverageSession), "Average session"),
            (StatsFormat.Duration(all.LongestSession), "Longest session"),
            (all.PagesPerHour is { } rate ? rate.ToString("N0") : "–", "Pages per hour"),
            (first.ToString("MMM yyyy", CultureInfo.CurrentCulture), "Since"),
        };
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 14 };
        for (var i = 0; i < 5; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < facts.Length; i++)
        {
            var fact = new StackPanel { Spacing = 1 };
            fact.Children.Add(StatsText(facts[i].Value, 18, bold: true));
            fact.Children.Add(StatsText(facts[i].Label, 12, secondary: true));
            Grid.SetRow(fact, i / 5);
            Grid.SetColumn(fact, i % 5);
            grid.Children.Add(fact);
        }
        panel.Children.Add(StatsCard("All Time", grid));

        // Devices.
        var devices = s.Devices();
        if (devices.Count > 1)
        {
            var list = new StackPanel { Spacing = 10 };
            var most_ = Math.Max(1, devices[0].Seconds);
            foreach (var device in devices)
                list.Children.Add(ShareRow(DeviceName(state, device.Device), $"{StatsFormat.Duration(device.Seconds)} · {StatsFormat.Pages(device.Pages)}", device.Seconds / (double)most_));
            panel.Children.Add(StatsCard("Devices", list));
        }
        return panel;
    }

    static string? GoalPace(int finished, int goal, DateTime now)
    {
        if (goal <= 0) return null;
        if (finished >= goal) return $"of {goal} · Done!";
        var daysInYear = DateTime.IsLeapYear(now.Year) ? 366.0 : 365.0;
        var expected = (int)Math.Round(goal * now.DayOfYear / daysInYear);
        var ahead = finished - expected;
        return ahead switch
        {
            > 0 => $"of {goal} · {ahead} ahead",
            < 0 => $"of {goal} · {-ahead} behind",
            _ => $"of {goal} · On track",
        };
    }

    static string HourName(int hour) => DateTime.Today.AddHours(hour).ToString("h tt", CultureInfo.CurrentCulture).ToLowerInvariant();

    static string DeviceName(StatsState state, string device) =>
        state.DeviceNames.TryGetValue(device, out var name) && !string.IsNullOrWhiteSpace(name) ? name : DeviceIdentity.DisplayName(device);

    void AddTile(Grid tiles, int column, string title, string value, string detail, UIElement? accessory = null)
    {
        var p = palette;
        var content = new Grid();
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(StatsText(title, 12.5, secondary: true));
        text.Children.Add(StatsText(value, 24, bold: true, display: true));
        text.Children.Add(StatsText(detail, 12.5, secondary: true));
        content.Children.Add(text);
        if (accessory is FrameworkElement element)
        {
            element.HorizontalAlignment = HorizontalAlignment.Right;
            element.VerticalAlignment = VerticalAlignment.Top;
            content.Children.Add(element);
        }
        var tile = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Background = Look.Brush(p.Hover),
            Child = content,
        };
        Grid.SetColumn(tile, column);
        tiles.Children.Add(tile);
    }

    ComboBox YearPicker(StatsState state)
    {
        var picker = new ComboBox { MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        foreach (var year in state.Stats.Years) picker.Items.Add(year);
        picker.SelectedItem = state.Year;
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is int year && year != state.Year) { state.Year = year; RenderStats(state); }
        };
        return picker;
    }

    // MARK: Heatmap

    UIElement Heatmap(StatsState state, Func<ReadingStats.Day, int> value)
    {
        var p = palette;
        var s = state.Stats;
        var weeks = s.HeatmapWeeks(state.Year);
        var levels = s.HeatmapLevels(state.Year, value);
        const double legendCell = 11;

        var detail = StatsText("Select a day to see its reading.", 12.5, secondary: true);
        // Placed by hand: grid columns are rounded up to whole pixels one by one at 125% or 150%
        // display scaling, which pushed the last weeks of the year off the card.
        var map = new Canvas();
        var months = new List<(TextBlock Label, int Week)>();
        var squares = new List<(Rectangle Square, int Week, int Day)>();
        var monthNames = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames;
        Rectangle? selected = null;
        for (var w = 0; w < weeks.Count; w++)
        {
            if (weeks[w].FirstOrDefault(d => d is { Date.Day: 1 }) is { } firstOfMonth)
            {
                var label = StatsText(monthNames[firstOfMonth.Date.Month - 1], 10.5, secondary: true);
                label.TextWrapping = TextWrapping.NoWrap;
                months.Add((label, w));
                map.Children.Add(label);
            }
            for (var d = 0; d < 7; d++)
            {
                if (weeks[w][d] is not { } day || day.Date > s.Now.Date) continue;
                var level = ReadingStats.Level(value(day), levels);
                var square = new Rectangle
                {
                    RadiusX = 2.5,
                    RadiusY = 2.5,
                    Fill = Look.Brush(HeatColor(level, p)),
                };
                var text = day.Sessions == 0
                    ? $"{day.Date:D} · No reading"
                    : $"{day.Date:D} · {StatsFormat.Duration(day.Seconds)} · {StatsFormat.Pages(day.Pages)} · {day.Sessions} {(day.Sessions == 1 ? "session" : "sessions")}"
                      + (day.Finished > 0 ? $" · {day.Finished} finished" : "");
                ToolTipService.SetToolTip(square, text);
                square.Tapped += (_, _) =>
                {
                    if (selected is not null) { selected.Stroke = null; }
                    selected = square;
                    square.Stroke = Look.Brush(p.Text);
                    square.StrokeThickness = 1.5;
                    detail.Text = text;
                    detail.Foreground = Look.Brush(p.Text);
                };
                squares.Add((square, w, d));
                map.Children.Add(square);
            }
        }

        const double labelHeight = 19;
        void Place(double width)
        {
            var layout = new HeatmapLayout(weeks.Count, width, root.XamlRoot?.RasterizationScale ?? 1);
            foreach (var (label, week) in months) Canvas.SetLeft(label, layout.Offset(week));
            foreach (var (square, week, day) in squares)
            {
                square.Width = square.Height = layout.Cell;
                Canvas.SetLeft(square, layout.Offset(week));
                Canvas.SetTop(square, labelHeight + layout.Offset(day));
            }
            map.Height = labelHeight + layout.Offset(6) + layout.Cell;
        }
        Place(736); // The card's inner width, until the real one is known.
        map.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) Place(e.NewSize.Width); };

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(StatsText("Less", 11, secondary: true));
        for (var level = 0; level <= 4; level++)
            legend.Children.Add(new Rectangle { Width = legendCell, Height = legendCell, RadiusX = 2.5, RadiusY = 2.5, Fill = Look.Brush(HeatColor(level, p)), Margin = new Thickness(level == 0 ? 4 : 0, 0, level == 4 ? 4 : 0, 0) });
        legend.Children.Add(StatsText("More", 11, secondary: true));
        var footer = new Grid();
        footer.Children.Add(detail);
        footer.Children.Add(legend);

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(map);
        content.Children.Add(footer);
        var (start, end) = ReadingStats.YearRange(state.Year);
        var year = s.TotalsIn(start, end);
        return StatsCard($"{state.Year} at a Glance", content,
            $"{StatsFormat.Days(year.DaysRead)} · {StatsFormat.Duration(year.Seconds)}");
    }

    static Color HeatColor(int level, Palette p)
    {
        byte alpha = level switch { 0 => 0x16, 1 => 0x48, 2 => 0x80, 3 => 0xB8, _ => 0xFF };
        return Color.FromArgb(alpha, p.Accent.R, p.Accent.G, p.Accent.B);
    }

    // MARK: Charts and lists

    UIElement BarChart(IReadOnlyList<double> values, IReadOnlyList<string?> labels, IReadOnlyList<string> tips, double height = 110)
    {
        var p = palette;
        var max = values.Count == 0 ? 0 : values.Max();
        var chart = new Grid { ColumnSpacing = values.Count > 20 ? 3 : 6 };
        chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < values.Count; i++)
        {
            chart.ColumnDefinitions.Add(new ColumnDefinition());
            var track = new Border { Background = Look.Brush(Colors.Transparent) };
            var bar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = max <= 0 ? 2 : Math.Max(values[i] > 0 ? 3 : 2, values[i] / max * height),
                CornerRadius = new CornerRadius(3),
                Background = Look.Brush(values[i] > 0 ? p.Accent : Color.FromArgb(0x1C, p.Text.R, p.Text.G, p.Text.B)),
            };
            track.Child = bar;
            ToolTipService.SetToolTip(track, tips[i]);
            Grid.SetColumn(track, i);
            chart.Children.Add(track);
            if (labels[i] is { } text)
            {
                var label = StatsText(text, 10.5, secondary: true);
                label.Margin = new Thickness(0, 5, 0, 0);
                label.TextWrapping = TextWrapping.NoWrap;
                Grid.SetRow(label, 1);
                // Centered under its bar. Narrow bars borrow room from the bars on both sides; the
                // first and last have a side missing, so they line up with the chart's edge.
                var last = values.Count - 1;
                if (values.Count <= 20)
                {
                    Grid.SetColumn(label, i);
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                }
                else if (i == 0 || i == last)
                {
                    Grid.SetColumn(label, i == 0 ? 0 : last - 3);
                    Grid.SetColumnSpan(label, 4);
                    label.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                }
                else
                {
                    var side = Math.Min(2, Math.Min(i, last - i));
                    Grid.SetColumn(label, i - side);
                    Grid.SetColumnSpan(label, side * 2 + 1);
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                }
                chart.Children.Add(label);
            }
        }
        return chart;
    }

    UIElement ShareList(List<ReadingStats.Share> shares)
    {
        var list = new StackPanel { Spacing = 10 };
        if (shares.Count == 0)
        {
            list.Children.Add(StatsText("No reading this year.", 13, secondary: true));
            return list;
        }
        var most = Math.Max(1, shares[0].Seconds);
        foreach (var share in shares)
        {
            var detail = $"{StatsFormat.Duration(share.Seconds)} · {share.Books} {(share.Books == 1 ? "book" : "books")}";
            list.Children.Add(ShareRow(share.Name, detail, share.Seconds / (double)most));
        }
        return list;
    }

    UIElement ShareRow(string name, string detail, double fraction)
    {
        var p = palette;
        var row = new StackPanel { Spacing = 4 };
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = StatsText(name, 13.5);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        line.Children.Add(title);
        var right = StatsText(detail, 12.5, secondary: true);
        Grid.SetColumn(right, 1);
        line.Children.Add(right);
        row.Children.Add(line);
        var track = new Grid { Height = 5 };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(fraction, 0.02, 1), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - Math.Clamp(fraction, 0.02, 1), GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Look.Brush(p.Accent) });
        row.Children.Add(track);
        return row;
    }

    Border StatsCard(string title, UIElement content, string? trailing = null)
    {
        var p = palette;
        var head = new Grid();
        head.Children.Add(StatsText(title, 15, bold: true));
        if (!string.IsNullOrEmpty(trailing))
        {
            var right = StatsText(trailing, 12.5, secondary: true);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(right);
        }
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(head);
        stack.Children.Add(content);
        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 16),
            Background = Look.Brush(p.Hover),
            Child = stack,
        };
    }

    TextBlock StatsText(string text, double size, bool secondary = false, bool bold = false, bool display = false, bool center = false) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = display ? Look.DisplayFont : Look.Font,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Look.Brush(secondary ? palette.Secondary : palette.Text),
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
    };

    // MARK: History

    UIElement StatsHistory(StatsState state)
    {
        var p = palette;
        var s = state.Stats;
        var panel = new StackPanel { Spacing = 6, Padding = new Thickness(0, 0, 0, 12) };
        state.CoverImages.Clear();
        // Only the newest sessions are laid out: years of reading are thousands of rows. Show More
        // adds the next ones below, leaving the rows already there alone.
        var newest = s.Sessions.Reverse().ToList();
        var shown = 0;
        DateTime? lastDay = null;
        StackPanel rows = new();
        void AddRows(int count)
        {
            foreach (var session in newest.Skip(shown).Take(count))
            {
                var date = session.Start.ToLocalTime().Date;
                if (date != lastDay)
                {
                    var day = s.DayAt(date);
                    var head = new Grid { Margin = new Thickness(4, lastDay is null ? 0 : 14, 4, 2) };
                    head.Children.Add(StatsText(DayTitle(date, s.Now), 14, bold: true));
                    var totals = StatsText($"{StatsFormat.Duration(day.Seconds)} · {StatsFormat.Pages(day.Pages)}", 12.5, secondary: true);
                    totals.HorizontalAlignment = HorizontalAlignment.Right;
                    head.Children.Add(totals);
                    panel.Children.Add(head);
                    rows = new StackPanel();
                    panel.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = Look.Brush(p.Hover), Padding = new Thickness(4), Child = rows });
                    lastDay = date;
                }
                // The line starts at the text, past the cover, as on the iPad.
                if (rows.Children.Count > 0) rows.Children.Add(new Rectangle { Height = 1, Fill = Look.Brush(p.Divider), Margin = new Thickness(64, 0, 12, 0) });
                rows.Children.Add(HistoryRow(state, session));
            }
            shown = Math.Min(newest.Count, shown + count);
        }
        AddRows(state.HistoryShown);
        if (shown < newest.Count)
        {
            Button more = null!;
            more = TextButton("Show More", () =>
            {
                state.HistoryShown += HistoryPageSize;
                panel.Children.Remove(more);
                AddRows(HistoryPageSize);
                if (shown < newest.Count) panel.Children.Add(more);
            });
            more.HorizontalAlignment = HorizontalAlignment.Center;
            more.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(more);
        }
        return panel;
    }

    /// <summary>A session's cover in the history; a plain tile until (or unless) there is one.</summary>
    Border HistoryCover(StatsState state, ReadingSession session)
    {
        var key = session.LibraryId + "/" + session.BookId;
        if (!state.Covers.TryGetValue(key, out var source)) state.Covers[key] = source = SessionCover(session);
        var image = new Image { Source = source, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (!state.CoverImages.TryGetValue(session.BookId, out var images)) state.CoverImages[session.BookId] = images = [];
        images.Add((image, session));
        return new Border
        {
            Width = 40,
            Height = 57,
            CornerRadius = new CornerRadius(4),
            Background = Look.Brush(palette.Divider),
            VerticalAlignment = VerticalAlignment.Center,
            Child = image,
        };
    }

    /// <summary>A book's thumbnail was made or changed: show it on the history rows on screen.</summary>
    void RefreshHistoryCovers(string bookId)
    {
        if (statsState is not { } state) return;
        foreach (var key in state.Covers.Keys.Where(k => k.EndsWith("/" + bookId, StringComparison.Ordinal)).ToList()) state.Covers.Remove(key);
        if (state.Tab != "history" || !state.CoverImages.TryGetValue(bookId, out var images)) return;
        foreach (var (image, session) in images)
        {
            var key = session.LibraryId + "/" + session.BookId;
            if (!state.Covers.TryGetValue(key, out var source)) state.Covers[key] = source = SessionCover(session);
            image.Source = source;
        }
    }

    UIElement HistoryRow(StatsState state, ReadingSession session)
    {
        var p = palette;
        var row = new Grid { Padding = new Thickness(12, 9, 12, 9), ColumnSpacing = 12, Background = Look.Brush(Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(HistoryCover(state, session));
        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = StatsText(session.DisplayTitle, 14);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Children.Add(title);
        var start = session.Start.ToLocalTime();
        var end = session.End.ToLocalTime();
        var detail = $"{start:t}–{end:t}";
        if (session.PageCount > 0) detail += $" · p. {session.FromPage + 1}–{session.ToPage + 1} of {session.PageCount}";
        left.Children.Add(StatsText(detail, 12, secondary: true));
        // The device on its own line, as on the iPad.
        var device = StatsText(DeviceName(state, session.Device), 11.5, secondary: true);
        device.Opacity = 0.75;
        left.Children.Add(device);
        Grid.SetColumn(left, 1);
        row.Children.Add(left);

        var right = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var time = StatsText(StatsFormat.Duration(session.Seconds), 13.5, bold: true);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(time);
        var pages = StatsText(session.Finished ? $"{StatsFormat.Pages(session.Pages)} · Finished" : StatsFormat.Pages(session.Pages), 12, secondary: true);
        pages.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(pages);
        Grid.SetColumn(right, 2);
        row.Children.Add(right);

        var menu = new MenuFlyout();
        var delete = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
        delete.Click += async (_, _) =>
        {
            if (library is not { } lib) return;
            await lib.DeleteSessionsAsync(new[] { session.Id });
            state.Stats = new ReadingStats(state.Stats.Sessions.Where(x => x.Id != session.Id), state.Authors);
            RenderStats(state);
        };
        menu.Items.Add(delete);
        row.ContextFlyout = menu;
        row.PointerEntered += (_, _) => row.Background = Look.Brush(Color.FromArgb(0x10, p.Text.R, p.Text.G, p.Text.B));
        row.PointerExited += (_, _) => row.Background = Look.Brush(Colors.Transparent);
        return row;
    }

    static string DayTitle(DateTime day, DateTime now)
    {
        if (day == now.Date) return "Today";
        if (day == now.Date.AddDays(-1)) return "Yesterday";
        return day.Year == now.Year
            ? day.ToString("dddd, MMMM d", CultureInfo.CurrentCulture)
            : day.ToString("dddd, MMMM d, yyyy", CultureInfo.CurrentCulture);
    }

    // MARK: Year in review

    UIElement StatsYear(StatsState state)
    {
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(YearPicker(state));
        panel.Children.Add(YearReviewCard(state.Stats.Review(state.Year), state.Stats.Now));
        return panel;
    }

    UIElement YearReviewCard(ReadingStats.YearReview review, DateTime now)
    {
        var p = palette;
        // The card is drawn in reverse (light on dark, or dark on light), like the iPad's.
        var ink = p.Background;
        var faded = Color.FromArgb(0xA8, ink.R, ink.G, ink.B);
        TextBlock Ink(string text, double size, bool bold = false, bool dim = false) => new()
        {
            Text = text,
            FontSize = size,
            FontFamily = bold ? Look.DisplayFont : Look.Font,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = Look.Brush(dim ? faded : ink),
            TextWrapping = TextWrapping.Wrap,
        };

        var stack = new StackPanel { Spacing = 18 };
        var head = new StackPanel { Spacing = 0 };
        var caption = Ink("MY YEAR IN READING", 12, dim: true);
        caption.CharacterSpacing = 120;
        head.Children.Add(caption);
        head.Children.Add(Ink(review.Year.ToString(CultureInfo.InvariantCulture), 46, bold: true));
        stack.Children.Add(head);

        var numbers = new Grid { ColumnSpacing = 12 };
        var hours = review.Totals.Seconds / 3600.0;
        var big = new (string Value, string Label)[]
        {
            (review.Totals.Finished.ToString("N0"), review.Totals.Finished == 1 ? "book finished" : "books finished"),
            (review.Totals.Pages.ToString("N0"), "pages"),
            (hours < 10 ? hours.ToString("0.#") : hours.ToString("N0"), "hours"),
        };
        for (var i = 0; i < big.Length; i++)
        {
            numbers.ColumnDefinitions.Add(new ColumnDefinition());
            var cell = new StackPanel();
            cell.Children.Add(Ink(big[i].Value, 30, bold: true));
            cell.Children.Add(Ink(big[i].Label, 13, dim: true));
            Grid.SetColumn(cell, i);
            numbers.Children.Add(cell);
        }
        stack.Children.Add(numbers);

        if (review.Finished.Count > 0)
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var session in review.Finished.Take(9))
            {
                var cover = new Border
                {
                    Width = 58,
                    Height = 86,
                    CornerRadius = new CornerRadius(4),
                    Background = Look.Brush(Color.FromArgb(0x30, ink.R, ink.G, ink.B)),
                    Child = new Image { Source = SessionCover(session), Stretch = Stretch.UniformToFill },
                };
                ToolTipService.SetToolTip(cover, session.DisplayTitle);
                strip.Children.Add(cover);
            }
            stack.Children.Add(strip);
        }

        var facts = new List<(string Label, string Value)>();
        if (review.TopSeries.FirstOrDefault() is { } series) facts.Add(("Most read", series.Name));
        if (review.TopAuthor is { } author) facts.Add(("Top author", author.Name));
        if (review.BestMonth is { } month) facts.Add(("Best month", CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(month)));
        if (review.BestDay is { } day) facts.Add(("Biggest day", $"{day.Date.ToString("MMMM d", CultureInfo.CurrentCulture)} · {StatsFormat.Pages(day.Pages)}"));
        if (review.BestWeekday is { } weekday && review.BestHour is { } hour)
        {
            var name = CultureInfo.CurrentCulture.DateTimeFormat.DayNames[((int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + weekday) % 7];
            facts.Add(("Favorite time", $"{name}s, around {HourName(hour)}"));
        }
        if (review.LongestStreak > 0) facts.Add(("Longest streak", StatsFormat.Days(review.LongestStreak)));
        var daysInYear = review.Year == now.Year ? now.DayOfYear : DateTime.IsLeapYear(review.Year) ? 366 : 365;
        facts.Add(("Days read", $"{review.Totals.DaysRead:N0} of {daysInYear:N0}"));

        var factGrid = new Grid { ColumnSpacing = 16, RowSpacing = 10 };
        factGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        factGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < facts.Count; i++)
        {
            factGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Ink(facts[i].Label, 13.5, dim: true);
            var value = Ink(facts[i].Value, 14.5);
            value.FontWeight = FontWeights.SemiBold;
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            factGrid.Children.Add(label);
            factGrid.Children.Add(value);
        }
        stack.Children.Add(factGrid);

        return new Border
        {
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(28, 26, 28, 28),
            Background = Look.Brush(p.Text),
            MaxWidth = 560,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = stack,
        };
    }

    /// <summary>A finished book's cover: this library's thumbnail, else the synced cover of its library.</summary>
    ImageSource? SessionCover(ReadingSession session)
    {
        if (library is not { } lib) return null;
        if (lib.Member(session.LibraryId) is { } member && member.Books.FirstOrDefault(b => b.BookId == session.BookId) is { } book)
            return Bitmap(book);
        var covers = System.IO.Path.Combine(lib.DataRoot, "Libraries", session.LibraryId, "covers");
        foreach (var name in new[] { session.BookId + ".custom.jpg", session.BookId + ".jpg" })
        {
            var path = System.IO.Path.Combine(covers, name);
            if (File.Exists(path)) return new BitmapImage(new Uri(path)) { DecodePixelWidth = 116 };
        }
        return null;
    }

    // MARK: Goals

    void ShowGoalsFlyout(FrameworkElement anchor, StatsState state)
    {
        var p = palette;
        var flyout = Fade.Fading(new Flyout { FlyoutPresenterStyle = Look.PopoverPresenterStyle(p), Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(18), Width = 300, RequestedTheme = root.ActualTheme };
        panel.Children.Add(StatsText("Reading Goals", 16, bold: true));
        panel.Children.Add(StatsText("Goals are shared with your other devices. Leave a goal at 0 to turn it off.", 12.5, secondary: true));

        NumberBox Box(string header, int value) => new()
        {
            Header = header,
            Value = value,
            Minimum = 0,
            Maximum = 10000,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var yearly = Box($"Books to finish in {DateTime.Now.Year}", YearlyGoal);
        var daily = Box("Minutes to read each day", DailyGoal);
        panel.Children.Add(yearly);
        panel.Children.Add(daily);

        var save = TextButton("Save", () =>
        {
            static int Whole(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(Math.Round(value), 0, 10000);
            library?.SetShared(GoalsGroup, values =>
            {
                values[YearlyGoalKey] = Whole(yearly.Value);
                values[DailyGoalKey] = Whole(daily.Value);
            });
            flyout.Hide();
            RenderStats(state);
        });
        save.HorizontalAlignment = HorizontalAlignment.Right;
        save.Background = Look.Brush(p.Accent);
        if (save.Content is TextBlock label) label.Foreground = Look.Brush(p.OnAccent);
        save.Padding = new Thickness(16, 0, 16, 0);
        save.Height = 32;
        panel.Children.Add(save);

        flyout.Content = panel;
        flyout.ShowAt(anchor);
    }
}

/// <summary>Numbers in the stats, written as the iPad writes them.</summary>
static class StatsFormat
{
    public static string Duration(int seconds)
    {
        if (seconds <= 0) return "0 min";
        var minutes = seconds / 60;
        if (minutes < 1) return "<1 min";
        if (minutes < 60) return $"{minutes} min";
        var hours = minutes / 60;
        var rest = minutes % 60;
        if (hours >= 10 || rest == 0) return $"{hours:N0} h";
        return $"{hours} h {rest} min";
    }

    public static string Pages(int pages) => pages == 1 ? "1 page" : $"{pages:N0} pages";

    public static string Days(int days) => days == 1 ? "1 day" : $"{days:N0} days";
}
