using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace KomaReader.App;

/// <summary>
/// Suggestions under the search field, as on the iPad: recent searches while it is empty, the
/// typed prefixes (author:, series:…) as one is typed, then known values for a prefix.
/// </summary>
public sealed partial class LibraryWindow
{
    const int SearchHistoryLimit = 50;
    Flyout? suggestions;
    StackPanel? suggestionList;
    bool applyingSuggestion;

    void WireSearchSuggestions()
    {
        var box = searchPill.Box;
        box.GotFocus += (_, _) => ShowSuggestions();
        box.TextChanged += (_, _) => { if (!applyingSuggestion) ShowSuggestions(); };
        box.LostFocus += (_, _) => RememberSearch();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { RememberSearch(); suggestions?.Hide(); e.Handled = true; }
            else if (e.Key == Windows.System.VirtualKey.Escape) suggestions?.Hide();
        };
    }

    void RememberSearch()
    {
        var term = searchPill.Text.Trim();
        if (term.Length == 0) return;
        var history = settings.SearchHistory;
        history.RemoveAll(t => string.Equals(t, term, StringComparison.OrdinalIgnoreCase));
        history.Insert(0, term);
        if (history.Count > SearchHistoryLimit) history.RemoveRange(SearchHistoryLimit, history.Count - SearchHistoryLimit);
        settings.Save();
    }

    /// <summary>What to offer for the text typed so far: (label, the whole search it gives, is a recent search).</summary>
    List<(string Label, string Completion, bool Recent)> SuggestionsFor(string text)
    {
        var result = new List<(string, string, bool)>();
        if (text.Trim().Length == 0)
        {
            foreach (var term in settings.SearchHistory.Take(10)) result.Add((term, term, true));
            return result;
        }
        var endsWithSpace = char.IsWhiteSpace(text[^1]);
        var tokens = LibraryFilter.Tokens(text);
        var last = endsWithSpace || tokens.Count == 0 ? "" : tokens[^1];
        var before = endsWithSpace ? text : text[..^last.Length];
        var colon = last.IndexOf(':');
        if (colon > 0)
        {
            var key = last[..colon].ToLowerInvariant();
            var typed = last[(colon + 1)..].Replace("\"", "");
            foreach (var value in ValuesFor(key, typed))
            {
                var quoted = value.Contains(' ') ? $"\"{value}\"" : value;
                result.Add((value, before + key + ":" + quoted + " ", false));
            }
        }
        else if (last.Length > 0)
        {
            foreach (var prefix in LibraryFilter.Prefixes.Where(p => p.StartsWith(last, StringComparison.OrdinalIgnoreCase) && !p.Equals(last, StringComparison.OrdinalIgnoreCase)))
                result.Add((prefix, before + prefix, false));
            // Recent searches that start the same way.
            foreach (var term in settings.SearchHistory.Where(t => t.StartsWith(text, StringComparison.OrdinalIgnoreCase) && t.Length > text.Length).Take(5))
                result.Add((term, term, true));
        }
        return result;
    }

    /// <summary>Up to eight known values for a prefix, those starting with the typed text first.</summary>
    IEnumerable<string> ValuesFor(string key, string typed)
    {
        if (library is not { } lib) return Array.Empty<string>();
        IEnumerable<string> all = key switch
        {
            "author" or "writer" or "by" => lib.AuthorGroups.Where(g => g.Name.Length > 0).Select(g => g.Name),
            "publisher" => lib.PublisherGroups.Where(g => g.Name.Length > 0).Select(g => g.Name),
            "series" => lib.SeriesGroups.Select(g => g.Name),
            "tag" => lib.TagSummary().Select(t => t.Name),
            "genre" => lib.Books.SelectMany(b => b.Info.Genres).Distinct(StringComparer.OrdinalIgnoreCase).Order(NaturalSortKey.Comparer),
            "format" => lib.Books.Select(b => LibraryFilter.FormatDisplayName(b.File.Format).ToLowerInvariant()).Distinct().Order(),
            "status" => new[] { "unread", "reading", "read" },
            "is" => new[] { "favorite", "bookmarked", "downloaded", "cloud", "rated", "unread", "reading", "read" },
            "rating" => new[] { ">=5", ">=4", ">=3", ">=2", ">=1" },
            _ => Array.Empty<string>(),
        };
        if (typed.Length == 0) return all.Take(8).ToList();
        var folded = LibraryFilter.Fold(typed);
        var query = new SearchQuery(typed);
        var list = all.Select(v => (Value: v, Key: LibraryFilter.Fold(v))).Where(v => query.Matches(SearchKey.For(v.Value))).ToList();
        return list.Where(v => v.Key.StartsWith(folded, StringComparison.Ordinal))
            .Concat(list.Where(v => !v.Key.StartsWith(folded, StringComparison.Ordinal)))
            .Select(v => v.Value).Take(8).ToList();
    }

    void ShowSuggestions()
    {
        var items = SuggestionsFor(searchPill.Text);
        if (items.Count == 0) { suggestions?.Hide(); return; }
        var p = palette;
        if (suggestions is null)
        {
            suggestionList = new StackPanel { Spacing = 0, Padding = new Thickness(6), Width = 300 };
            suggestions = new Flyout
            {
                AreOpenCloseAnimationsEnabled = false,
                Content = suggestionList,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Transient,
                AllowFocusOnInteraction = false,
            };
        }
        suggestions.FlyoutPresenterStyle = Look.PopoverPresenterStyle(p);
        suggestionList!.RequestedTheme = root.ActualTheme;
        suggestionList.Children.Clear();

        var recent = items.Any(i => i.Recent) && searchPill.Text.Trim().Length == 0;
        if (recent)
        {
            var head = new Grid { Margin = new Thickness(8, 4, 4, 4) };
            head.Children.Add(new TextBlock { Text = "Recent Searches", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Secondary), VerticalAlignment = VerticalAlignment.Center });
            var clear = TextButton("Clear", () =>
            {
                settings.SearchHistory.Clear();
                settings.Save();
                suggestions.Hide();
            });
            clear.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(clear);
            suggestionList.Children.Add(head);
        }
        foreach (var (label, completion, isRecent) in items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new FontIcon { Glyph = isRecent ? "\uE81C" : "\uE721", FontSize = 13, Foreground = Look.Brush(p.Secondary) });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Foreground = Look.Brush(p.Text), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 });
            var button = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(8),
                Background = Look.Brush(Colors.Transparent),
            };
            button.PointerEntered += (_, _) => button.Background = Look.Brush(p.Hover);
            button.PointerExited += (_, _) => button.Background = Look.Brush(Colors.Transparent);
            button.Click += (_, _) =>
            {
                applyingSuggestion = true;
                searchPill.Text = completion;
                searchPill.Box.SelectionStart = completion.Length;
                applyingSuggestion = false;
                searchPill.Box.Focus(FocusState.Programmatic);
                if (isRecent || completion.EndsWith(' ')) RememberSearch();
                ShowSuggestions();
            };
            suggestionList.Children.Add(button);
        }
        if (!suggestions.IsOpen) suggestions.ShowAt(searchPill.Pill, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient });
    }
}
