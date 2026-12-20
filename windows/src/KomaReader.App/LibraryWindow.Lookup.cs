using System.Globalization;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KomaReader.App;

/// <summary>
/// Look Up Online (#173, #174), as on the iPad: searches the sources turned on in Settings ›
/// Online Lookup, then shows what a chosen match would change, field by field, before anything
/// is written. A series match fills every book in the series and can pair volumes from a volume
/// source with the books by number.
/// </summary>
public sealed partial class LibraryWindow
{
    /// <summary>One lookup: the books, what was searched and found, and details fetched so far (each fetched once).</summary>
    sealed class LookupState
    {
        public required List<string> BookIds { get; init; }
        public string? SeriesName { get; init; }
        public string Query { get; set; } = "";
        public string Searched { get; set; } = "";
        public Dictionary<string, List<LookupResult>> Results { get; } = [];
        public Dictionary<string, string> Errors { get; } = [];
        public HashSet<string> Searching { get; } = [];
        public Dictionary<string, Task<LoadedMatch>> Details { get; } = [];
        public CancellationTokenSource Cancel { get; set; } = new();
    }

    sealed record LoadedMatch(LookupResult Result, List<LookupResult> Volumes, LookupSource? VolumeSource, string? Problem);

    LookupState? lookup;

    static readonly (string Id, string Label)[] LookupFields =
    [
        ("series", "Series"), ("title", "Title"), ("number", "Number"), ("people", "Creators"), ("publisher", "Publisher"),
        ("released", "Released"), ("count", "Books in Series"), ("genres", "Genres"), ("summary", "Summary"), ("isbn", "ISBN"),
        ("language", "Language"), ("ageRating", "Age Rating"), ("web", "Web Page"), ("direction", "Reads Right to Left"),
    ];

    static string? FieldText(string field, OnlineValues v) => field switch
    {
        "series" => v.Series,
        "title" => v.Title,
        "number" => v.Number,
        "people" => v.CreatorNames() is { Count: > 0 } names ? string.Join(", ", names) : null,
        "publisher" => v.Publisher,
        "released" => v.Year is not { } y ? null
            : v.Month is { } m ? new DateTime(y, m, v.Day ?? 1).ToString(v.Day is null ? "Y" : "D", CultureInfo.CurrentCulture) : y.ToString(CultureInfo.InvariantCulture),
        "count" => v.Count?.ToString(CultureInfo.InvariantCulture),
        "genres" => v.Genres is { Count: > 0 } g ? string.Join(", ", g) : null,
        "summary" => v.Summary,
        "isbn" => v.Isbn,
        "language" => v.Language is { } code ? LanguageName(code) : null,
        "ageRating" => v.AgeRating,
        "web" => v.Web,
        "direction" => v.RightToLeft == true ? "Yes" : null,
        _ => null,
    };

    static string LanguageName(string code)
    {
        try { return CultureInfo.GetCultureInfo(code).DisplayName; }
        catch (CultureNotFoundException) { return code; }
    }

    static void ClearField(string field, OnlineValues v)
    {
        switch (field)
        {
            case "series": v.Series = null; v.Extra?.Remove("seriesReading"); break;
            case "title": v.Title = null; v.Extra?.Remove("titleReading"); break;
            case "number": v.Number = null; v.Volume = null; break;
            case "people":
                v.Writers = v.Pencillers = v.Inkers = v.Colorists = v.Letterers = v.CoverArtists = v.Editors = v.Translators = null;
                v.Extra?.Remove("authorReading");
                break;
            case "publisher": v.Publisher = null; v.Imprint = null; break;
            case "released": v.Year = v.Month = v.Day = null; break;
            case "count": v.Count = null; break;
            case "genres": v.Genres = null; v.Tags = null; break;
            case "summary": v.Summary = null; break;
            case "isbn": v.Isbn = null; break;
            case "language": v.Language = null; break;
            case "ageRating": v.AgeRating = null; break;
            case "web": v.Web = null; break;
            case "direction": v.RightToLeft = null; break;
        }
    }

    List<LibraryBook> BooksInSeries(string series) =>
        library is null ? [] : LibraryCatalog.BooksOf(library.Books, "series:" + series).ToList();

    /// <summary>Opens Look Up Online for some books, or (with <paramref name="seriesName"/>) a whole series.</summary>
    void ShowLookup(IReadOnlyList<LibraryBook> books, string? seriesName = null)
    {
        if (library is null || books.Count == 0) return;
        lookup?.Cancel.Cancel();
        var names = books.Select(b => b.Series).Distinct().ToList();
        var query = seriesName ?? (names.Count == 1 ? names[0] : books[0].Info.Title ?? books[0].Title);
        lookup = new LookupState { BookIds = books.Select(b => b.BookId).ToList(), SeriesName = seriesName, Query = query };
        StartLookupSearch(query);
    }

    void StartLookupSearch(string text)
    {
        if (lookup is not { } state || library is not { } lib) return;
        text = text.Trim();
        state.Query = text;
        if (text.Length == 0) { ShowLookupResults(); return; }
        state.Cancel.Cancel();
        state.Cancel = new CancellationTokenSource();
        var cancel = state.Cancel.Token;
        state.Searched = text;
        state.Results.Clear();
        state.Errors.Clear();
        state.Details.Clear();
        var settingsNow = lib.LookupSettings;
        var sources = settingsNow.Enabled;
        state.Searching.Clear();
        foreach (var s in sources) state.Searching.Add(s.Id);
        var books = state.BookIds.Select(id => lib.Books.FirstOrDefault(b => b.BookId == id)).OfType<LibraryBook>().ToList();
        var one = books.Count == 1 ? books[0] : null;
        var query = new LookupQuery(text, one?.Number);
        if (LookupText.Isbn(text) is { } isbn) query = query with { Isbn = isbn };
        ShowLookupResults();
        foreach (var source in sources)
        {
            _ = SearchOne(source);
        }

        async Task SearchOne(LookupSource source)
        {
            try
            {
                var found = await Lookup.Provider(source).Search(query, settingsNow.NameStyle, cancel);
                if (cancel.IsCancellationRequested) return;
                state.Results[source.Id] = LookupMatcher.Rank(found, text);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is LookupException or System.Net.Http.HttpRequestException)
            {
                if (cancel.IsCancellationRequested) return;
                state.Errors[source.Id] = e.Message;
            }
            state.Searching.Remove(source.Id);
            if (ReferenceEquals(lookup, state) && lookupPage == "results") ShowLookupResults();
        }
    }

    string lookupPage = "results";

    void ShowLookupResults()
    {
        if (lookup is not { } state || library is not { } lib) return;
        lookupPage = "results";
        var p = palette;
        var sources = lib.LookupSettings.Enabled;
        var body = new StackPanel { Spacing = 14 };

        // Search box: title, or ISBN.
        var box = new TextBox
        {
            Text = state.Query,
            PlaceholderText = "Title, or ISBN",
            FontSize = 14,
            Style = Look.BorderlessTextBoxStyle,
            Foreground = Look.Brush(p.Text),
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            StartLookupSearch(box.Text);
        };
        var searchRow = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 4, 6, 4) };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition());
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Look.SearchIcon(16, p.Secondary);
        searchRow.Children.Add(icon);
        Grid.SetColumn(box, 1);
        searchRow.Children.Add(box);
        var go = ActionPillButton("Search", primary: true);
        go.Height = 32;
        go.Click += (_, _) => StartLookupSearch(box.Text);
        Grid.SetColumn(go, 2);
        searchRow.Children.Add(go);
        body.Children.Add(SettingsCard(searchRow));
        var scope = state.SeriesName is { } s ? $"A match fills in every book in {s}."
            : state.BookIds.Count > 1 ? $"A match fills in the {state.BookIds.Count} selected books."
            : "Searches " + string.Join(", ", sources.Select(x => x.Name)) + ".";
        body.Children.Add(SettingsFooter(scope));

        if (sources.Count == 0)
            body.Children.Add(SettingsCard(SettingsNavRow("Every source is turned off. Turn one on in Settings › Online Lookup.", null, ShowLookupSettings)));

        foreach (var source in sources)
        {
            body.Children.Add(SettingsHeader(source.Name));
            var rows = new List<UIElement>();
            if (state.Searching.Contains(source.Id))
            {
                var busy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(14, 12, 14, 12) };
                busy.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
                busy.Children.Add(SettingsText("Searching…", 13.5, secondary: true));
                rows.Add(busy);
            }
            else if (state.Errors.TryGetValue(source.Id, out var error)) rows.Add(SettingsValueRow(error, ""));
            else if (state.Results.TryGetValue(source.Id, out var found))
            {
                if (found.Count == 0) rows.Add(SettingsValueRow("Nothing found.", ""));
                foreach (var result in found.Take(8))
                {
                    var r = result;
                    rows.Add(LookupResultButton(r, () => ShowLookupMatch(r)));
                }
            }
            if (rows.Count > 0) body.Children.Add(SettingsCard(rows));
        }
        if (sources.Count > 0) body.Children.Add(SettingsFooter(string.Join(" ", sources.Select(x => x.Credit))));

        var title = state.SeriesName is { } name ? $"Look Up {name}" : "Look Up Online";
        ShowSettingsPage(title, body, null);
        box.Loaded += (_, _) => { if (state.Results.Count == 0 && state.Searching.Count == 0) box.Focus(FocusState.Programmatic); };
    }

    /// <summary>One series or volume in the results: its cover, title, other titles and details.</summary>
    Grid LookupResultRow(LookupResult result)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var cover = new Border
        {
            Width = 44, Height = 62, CornerRadius = new CornerRadius(4), Background = Look.Brush(palette.PillBorder),
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (result.CoverUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            cover.Child = new Image { Source = new BitmapImage(uri) { DecodePixelWidth = 88 }, Stretch = Stretch.UniformToFill };
        grid.Children.Add(cover);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = SettingsText(result.Title, 14.5, bold: true);
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(title);
        if (result.OtherTitles.Count > 0) text.Children.Add(SettingsText(string.Join(" · ", result.OtherTitles.Take(2)), 12.5, secondary: true, wrap: false));
        if (result.Detail.Length > 0)
        {
            var d = SettingsText(result.Detail, 12, secondary: true);
            d.MaxLines = 2;
            d.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(d);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    Button LookupResultButton(LookupResult result, Action click)
    {
        var button = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = LookupResultRow(result),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 8, 14, 8),
            Background = Look.Brush(Colors.Transparent),
        };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Everything the source has on a result, AniList's Japanese names and genres where wanted, and a volume source's volumes.</summary>
    async Task<LoadedMatch> FetchMatchDetails(LookupResult result, LookupSettings prefs, CancellationToken cancel)
    {
        string? problem = null;
        var volumes = new List<LookupResult>();
        LookupSource? volumeSource = null;
        var style = prefs.NameStyle;
        var full = result;
        try { full = await Lookup.Provider(result.Source).Details(result, style, cancel); }
        catch (LookupException e) { problem = e.Message; }
        // MangaBaka and MangaUpdates give names in romaji; AniList has them in Japanese, and genres when the match has none.
        var wantsNames = style == NameStyle.Japanese;
        var wantsGenres = full.Values.Genres is not { Count: > 0 };
        if ((wantsNames || wantsGenres) && full.Source != LookupSource.AniList && full.Links.TryGetValue(LookupSource.AniList.Id, out var aniId))
        {
            try
            {
                if (await new AniListSource(LookupHttp.Shared).Series(aniId, style, cancel) is { } aniList)
                {
                    var values = full.Values;
                    if (wantsNames) values = LookupMatcher.WithNames(aniList, values);
                    full = full.With(LookupMatcher.WithGenres(aniList, values));
                }
            }
            catch (LookupException) { }
        }
        if (full.IsSeries && prefs.Enabled.FirstOrDefault(s => !s.IsSeries) is { } vs && Lookup.Provider(vs) is IVolumeLookupProvider provider)
        {
            volumeSource = vs;
            // Volume catalogues are searched by the title as published.
            var titles = new[] { full.Title }.Concat(full.OtherTitles);
            var title = (style == NameStyle.Japanese ? titles.FirstOrDefault(LookupText.HasJapanese) : null) ?? full.Title;
            try { volumes = await provider.Volumes(title, null, style, cancel); }
            catch (LookupException e) { problem = e.Message; }
        }
        return new LoadedMatch(full, volumes, volumeSource, problem);
    }

    void ShowLookupMatch(LookupResult result)
    {
        if (lookup is not { } state || library is not { } lib) return;
        lookupPage = "match";
        var prefs = lib.LookupSettings;
        if (!state.Details.TryGetValue(result.Key, out var task))
        {
            task = FetchMatchDetails(result, prefs, state.Cancel.Token);
            state.Details[result.Key] = task;
        }
        var excluded = new HashSet<string>();
        var wholeSeries = true;
        var fillVolumes = true;
        LoadedMatch? loaded = task.IsCompletedSuccessfully ? task.Result : null;

        var single = state.BookIds.Count == 1 && state.SeriesName is null
            ? lib.Books.FirstOrDefault(b => b.BookId == state.BookIds[0]) : null;
        var seriesBooks = single is not null ? BooksInSeries(single.Series) : [];

        List<string> TargetIds()
        {
            var match = loaded?.Result ?? result;
            if (single is null || !wholeSeries || !match.IsSeries) return state.BookIds;
            return seriesBooks.Select(b => b.BookId).Union(state.BookIds).ToList();
        }

        Dictionary<string, LookupMatcher.Match> Matches()
        {
            var match = loaded?.Result ?? result;
            var refs = TargetIds().Select(id => lib.Books.FirstOrDefault(b => b.BookId == id)).OfType<LibraryBook>()
                .Select(b => new LookupMatcher.BookRef(b.BookId, b.Number)).ToList();
            if (!match.IsSeries)
                // A volume match fills the books it was looked up for, as it is.
                return refs.ToDictionary(r => r.Id, _ => new LookupMatcher.Match(match.Source, match.SourceId, match.Url, match.Values.Copy()));
            return LookupMatcher.Matches(refs, match, fillVolumes ? loaded?.Volumes ?? [] : [], null);
        }

        void Render()
        {
            if (!ReferenceEquals(lookup, state) || lookupPage != "match") return;
            var p = palette;
            var match = loaded?.Result ?? result;
            var found = Matches();
            var preview = match.IsSeries ? LookupMatcher.SeriesValues(match.Values) : match.Values;
            var body = new StackPanel { Spacing = 14 };

            var top = new List<UIElement> { new Border { Child = LookupResultRow(match), Padding = new Thickness(14, 10, 14, 10) } };
            if (match.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                top.Add(SettingsNavRow($"Open on {match.Source.Name}", null, () => _ = Windows.System.Launcher.LaunchUriAsync(uri)));
            body.Children.Add(SettingsCard(top));

            if (loaded is null)
            {
                var busy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(14, 12, 14, 12) };
                busy.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
                busy.Children.Add(SettingsText("Getting details…", 13.5, secondary: true));
                body.Children.Add(SettingsCard(busy));
            }
            if (loaded?.Problem is { } problem) body.Children.Add(SettingsCard(SettingsValueRow(problem, "")));

            if (match.IsSeries && seriesBooks.Count > 1)
            {
                body.Children.Add(SettingsCard(SettingsToggle($"All {seriesBooks.Count} Books in the Series", wholeSeries, on => { wholeSeries = on; Render(); })));
                body.Children.Add(SettingsFooter("Off fills in this book only, and leaves its series name as it is so it stays with the rest of the series."));
            }

            body.Children.Add(SettingsHeader(match.IsSeries ? "For Every Book" : "Fills In"));
            var fieldRows = new List<UIElement>();
            foreach (var (id, label) in LookupFields)
            {
                if (FieldText(id, preview) is not { } value) continue;
                var field = id;
                var shown = value.Length > 300 ? value[..300] + "…" : value;
                fieldRows.Add(SettingsToggle(label, !excluded.Contains(field), on => { if (on) excluded.Remove(field); else excluded.Add(field); }, shown));
            }
            if (fieldRows.Count > 0) body.Children.Add(SettingsCard(fieldRows));
            body.Children.Add(SettingsFooter("Your own edits still come first. Matched data syncs to your other devices and can be removed with Remove Online Match."));

            if (match.IsSeries && loaded?.VolumeSource is { } volumeSource)
            {
                var rows = new List<UIElement>
                {
                    SettingsToggle($"Volumes from {volumeSource.Name}", fillVolumes, on => { fillVolumes = on; Render(); }),
                };
                if (fillVolumes)
                {
                    var targets = TargetIds();
                    var paired = targets.Count(id => found.TryGetValue(id, out var m) && (m.Values.Isbn is not null || m.Values.Year is not null));
                    rows.Add(SettingsValueRow("Volumes Found", loaded.Volumes.Count.ToString(CultureInfo.CurrentCulture)));
                    rows.Add(SettingsValueRow("Books Paired", $"{paired} of {targets.Count}"));
                }
                body.Children.Add(SettingsCard(rows));
                body.Children.Add(SettingsFooter("Adds each volume's own title, release date, publisher and ISBN, paired with your books by volume number."));
            }

            var apply = ActionPillButton("Apply", primary: true);
            apply.HorizontalAlignment = HorizontalAlignment.Left;
            apply.IsEnabled = loaded is not null && found.Count > 0;
            apply.Opacity = apply.IsEnabled ? 1 : 0.45;
            apply.Click += (_, _) =>
            {
                var now = DateTimeOffset.UtcNow;
                var keepSeriesName = match.IsSeries && single is not null && !wholeSeries && seriesBooks.Count > 1;
                var online = new Dictionary<string, Online>();
                foreach (var (id, m) in Matches())
                {
                    var values = m.Values.Copy();
                    foreach (var field in excluded) ClearField(field, values);
                    if (keepSeriesName) ClearField("series", values);
                    var group = m.Online(now);
                    group.Values = values.IsEmpty() ? null : values;
                    online[id] = group;
                }
                lib.ApplyOnlineMatches(online);
                lookup = null;
                CloseModal();
            };
            body.Children.Add(apply);
            ShowSettingsPage(match.IsSeries ? "Match Series" : "Match Book", body, ShowLookupResults);
        }

        Render();
        if (loaded is null)
        {
            _ = Wait();
            async Task Wait()
            {
                try { loaded = await task; }
                catch (OperationCanceledException) { return; }
                catch (Exception e) when (e is System.Net.Http.HttpRequestException)
                {
                    loaded = new LoadedMatch(result, [], null, e.Message);
                }
                Render();
            }
        }
    }
}
