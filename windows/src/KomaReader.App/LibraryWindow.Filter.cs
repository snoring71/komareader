using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace KomaReader.App;

/// <summary>
/// The Filter panel and its chips, the same as the iPad's (FilterBar.swift): status, on this
/// PC, favorites, bookmarked, rating, format, tags (any or all), author, publisher and release
/// year. Every choice is a rule of the same <see cref="LibraryFilter"/> smart lists save, so a
/// filter can be kept as a smart list and works on every device.
/// </summary>
public sealed partial class LibraryWindow
{
    void FilterChanged()
    {
        ShowGrid();
        UpdateTopIcons();
    }

    void ShowFilterPopover(FrameworkElement anchor)
    {
        var p = palette;
        var flyout = new Flyout
        {
            AreOpenCloseAnimationsEnabled = false,
            FlyoutPresenterStyle = Look.PopoverPresenterStyle(p),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(18), Width = 340, RequestedTheme = root.ActualTheme };
        var scroll = new ScrollViewer { Content = panel, MaxHeight = Math.Max(320, root.ActualHeight - 120), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        TextBlock Heading(string text) => new()
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Secondary),
            Margin = new Thickness(0, 6, 0, 0),
        };

        void Rebuild()
        {
            panel.Children.Clear();
            panel.Children.Add(new TextBlock { Text = "Filter", FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = Look.Font, Foreground = Look.Brush(p.Text) });

            // Status: any of the three, each on or off.
            panel.Children.Add(Heading("Status"));
            foreach (var (value, label) in new[] { ("unread", "Unread"), ("reading", "Reading"), ("read", "Read") })
                panel.Children.Add(new MonoToggleRow(label, Chosen(LibraryFilter.Fields.Status, value), p,
                    on => { Choose(LibraryFilter.Fields.Status, value, on, LibraryFilter.Ops.IsAnyOf); FilterChanged(); }).Root);

            panel.Children.Add(Look.SoftDivider(p));
            var downloaded = filter.RuleFor(LibraryFilter.Fields.Downloaded) is { } d ? d.Op == LibraryFilter.Ops.IsTrue ? "yes" : "no" : "any";
            panel.Children.Add(Heading("On This PC"));
            panel.Children.Add(new MonoChoiceBar<string>([("any", "Any"), ("yes", "Downloaded"), ("no", "In iCloud Only")], downloaded, p, v =>
            {
                if (v == "any") filter.Remove(LibraryFilter.Fields.Downloaded);
                else filter.Set(LibraryFilter.Fields.Downloaded, v == "yes" ? LibraryFilter.Ops.IsTrue : LibraryFilter.Ops.IsFalse);
                FilterChanged();
            }).Root);
            panel.Children.Add(new MonoToggleRow("Favorites Only", Flag(LibraryFilter.Fields.Favorite), p,
                on => { SetFlag(LibraryFilter.Fields.Favorite, on); FilterChanged(); }).Root);
            panel.Children.Add(new MonoToggleRow("Bookmarked Only", Flag(LibraryFilter.Fields.Bookmarked), p,
                on => { SetFlag(LibraryFilter.Fields.Bookmarked, on); FilterChanged(); }).Root);

            // Rating: at least N stars, or not rated.
            panel.Children.Add(Heading("Rating"));
            var ratingRule = filter.RuleFor(LibraryFilter.Fields.Rating);
            var rating = ratingRule is null ? 0 : ratingRule.Op == LibraryFilter.Ops.AtLeast && int.TryParse(ratingRule.Values.FirstOrDefault(), out var n) ? n : -1;
            var ratingChoices = new List<(int, string)> { (0, "Any") };
            for (var stars = 1; stars <= 5; stars++) ratingChoices.Add((stars, new string('★', stars) + (stars < 5 ? " or more" : "")));
            ratingChoices.Add((-1, "Not Rated"));
            panel.Children.Add(Combo(ratingChoices, rating, v =>
            {
                switch (v)
                {
                    case 0: filter.Remove(LibraryFilter.Fields.Rating); break;
                    case -1: filter.Set(LibraryFilter.Fields.Rating, LibraryFilter.Ops.AtMost, new[] { "0" }); break;
                    default: filter.Set(LibraryFilter.Fields.Rating, LibraryFilter.Ops.AtLeast, new[] { v.ToString() }); break;
                }
                FilterChanged();
            }));

            // Author, publisher and release year: searched rather than listed, since a library
            // can have thousands of authors.
            panel.Children.Add(Look.SoftDivider(p));
            panel.Children.Add(Heading("Author"));
            panel.Children.Add(NameSearch(LibraryFilter.Fields.Author, "Any author", () => library?.Books.SelectMany(b => b.Authors) ?? Enumerable.Empty<string>()));
            panel.Children.Add(Heading("Publisher"));
            panel.Children.Add(NameSearch(LibraryFilter.Fields.Publisher, "Any publisher", () => library?.Books.Select(b => b.Publisher).OfType<string>() ?? Enumerable.Empty<string>()));
            panel.Children.Add(Heading("Release Year"));
            panel.Children.Add(YearRange());

            // Formats, when the library has more than one.
            var formats = library?.Books.Select(b => b.File.Format).Distinct().Order().ToList() ?? [];
            if (formats.Count > 1)
            {
                panel.Children.Add(Heading("Format"));
                foreach (var format in formats)
                {
                    var name = LibraryFilter.FormatName(format);
                    panel.Children.Add(new MonoToggleRow(LibraryFilter.FormatDisplayName(format), Chosen(LibraryFilter.Fields.Format, name), p,
                        on => { Choose(LibraryFilter.Fields.Format, name, on, LibraryFilter.Ops.IsAnyOf); FilterChanged(); }).Root);
                }
            }

            // Tags: any or all of the ones picked.
            var tags = library?.TagSummary() ?? [];
            if (tags.Count > 0)
            {
                panel.Children.Add(Heading("Tags"));
                var tagOp = filter.RuleFor(LibraryFilter.Fields.Tag)?.Op ?? LibraryFilter.Ops.IsAnyOf;
                panel.Children.Add(new MonoChoiceBar<string>([(LibraryFilter.Ops.IsAnyOf, "Any of These"), (LibraryFilter.Ops.IsAllOf, "All of These")], tagOp, p, op =>
                {
                    if (filter.RuleFor(LibraryFilter.Fields.Tag) is { } rule) filter.Set(LibraryFilter.Fields.Tag, op, rule.Values);
                    FilterChanged();
                }).Root);
                foreach (var (name, _) in tags)
                    panel.Children.Add(new MonoToggleRow(name, Chosen(LibraryFilter.Fields.Tag, name), p, on =>
                    {
                        Choose(LibraryFilter.Fields.Tag, name, on, filter.RuleFor(LibraryFilter.Fields.Tag)?.Op ?? LibraryFilter.Ops.IsAnyOf);
                        FilterChanged();
                    }).Root);
            }

            if (HasActiveFilter)
            {
                var clear = ActionPillButton("Clear All Filters", primary: false);
                clear.HorizontalAlignment = HorizontalAlignment.Stretch;
                clear.Margin = new Thickness(0, 8, 0, 0);
                clear.Click += (_, _) =>
                {
                    filter = new LibraryFilter();
                    FilterChanged();
                    Rebuild();
                };
                panel.Children.Add(clear);
            }
        }

        bool Chosen(string field, string value) =>
            filter.RuleFor(field)?.Values.Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)) == true;

        void Choose(string field, string value, bool on, string op)
        {
            var values = filter.RuleFor(field)?.Values.ToList() ?? [];
            values.RemoveAll(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
            if (on) values.Add(value);
            filter.Set(field, op, values);
        }

        bool Flag(string field) => filter.RuleFor(field)?.Op == LibraryFilter.Ops.IsTrue;

        void SetFlag(string field, bool on)
        {
            if (on) filter.Set(field, LibraryFilter.Ops.IsTrue);
            else filter.Remove(field);
        }

        ComboBox Combo<T>(List<(T Value, string Label)> choices, T current, Action<T> picked)
        {
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var (_, label) in choices) combo.Items.Add(label);
            combo.SelectedIndex = Math.Max(0, choices.FindIndex(c => EqualityComparer<T>.Default.Equals(c.Value, current)));
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex >= 0) picked(choices[combo.SelectedIndex].Value);
            };
            return combo;
        }

        // Type to find an author or publisher; picking one filters by it, clearing the box removes it.
        AutoSuggestBox NameSearch(string field, string placeholder, Func<IEnumerable<string>> source)
        {
            List<string>? names = null;
            List<string> Names() => names ??= source().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(NaturalSortKey.Comparer).ToList();
            var box = new AutoSuggestBox
            {
                PlaceholderText = placeholder,
                Text = filter.RuleFor(field)?.Values.FirstOrDefault() ?? "",
                QueryIcon = new SymbolIcon(Symbol.Find),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            void Suggest(string text)
            {
                var folded = LibraryFilter.Fold(text.Trim());
                var query = new SearchQuery(text);
                box.ItemsSource = folded.Length == 0
                    ? Names().Take(30).ToList()
                    : Names().Where(n => query.Matches(SearchKey.For(n)))
                        .OrderBy(n => LibraryFilter.Fold(n).StartsWith(folded, StringComparison.Ordinal) ? 0 : 1).Take(30).ToList();
            }
            void Pick(string name)
            {
                if (name.Length == 0) filter.Remove(field);
                else filter.Set(field, LibraryFilter.Ops.Is, new[] { name });
                FilterChanged();
            }
            box.GotFocus += (_, _) => { Suggest(box.Text); box.IsSuggestionListOpen = true; };
            box.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                Suggest(box.Text);
                if (box.Text.Trim().Length == 0 && filter.RuleFor(field) is not null) Pick("");
            };
            box.SuggestionChosen += (_, e) => box.Text = e.SelectedItem as string ?? "";
            box.QuerySubmitted += (_, e) =>
            {
                var typed = (e.ChosenSuggestion as string ?? e.QueryText).Trim();
                // A typed name picks the matching one, as written in the library.
                var match = typed.Length == 0 ? "" : Names().FirstOrDefault(n => string.Equals(n, typed, StringComparison.OrdinalIgnoreCase))
                    ?? Names().FirstOrDefault(n => LibraryFilter.Fold(n).Contains(LibraryFilter.Fold(typed), StringComparison.Ordinal)) ?? typed;
                box.Text = match;
                Pick(match);
            };
            return box;
        }

        Grid YearRange()
        {
            var rule = filter.RuleFor(LibraryFilter.Fields.Year);
            string from = "", to = "";
            if (rule is not null)
            {
                switch (rule.Op)
                {
                    case LibraryFilter.Ops.Between: from = rule.Values.ElementAtOrDefault(0) ?? ""; to = rule.Values.ElementAtOrDefault(1) ?? ""; break;
                    case LibraryFilter.Ops.AtLeast: from = rule.Values.FirstOrDefault() ?? ""; break;
                    case LibraryFilter.Ops.AtMost: to = rule.Values.FirstOrDefault() ?? ""; break;
                    default: from = to = rule.Values.FirstOrDefault() ?? ""; break;
                }
            }
            var fromBox = new TextBox { PlaceholderText = "From", Text = from, MaxLength = 4 };
            var toBox = new TextBox { PlaceholderText = "To", Text = to, MaxLength = 4 };
            void Apply()
            {
                int? a = int.TryParse(fromBox.Text, out var x) ? x : null, b = int.TryParse(toBox.Text, out var y) ? y : null;
                if (a is { } lo && b is { } hi) filter.Set(LibraryFilter.Fields.Year, LibraryFilter.Ops.Between, new[] { Math.Min(lo, hi).ToString(), Math.Max(lo, hi).ToString() });
                else if (a is { } only) filter.Set(LibraryFilter.Fields.Year, LibraryFilter.Ops.AtLeast, new[] { only.ToString() });
                else if (b is { } upTo) filter.Set(LibraryFilter.Fields.Year, LibraryFilter.Ops.AtMost, new[] { upTo.ToString() });
                else filter.Remove(LibraryFilter.Fields.Year);
                FilterChanged();
            }
            // Applied once a year is complete (or cleared), not on every digit.
            void Changed(TextBox box) { var t = box.Text.Trim(); if (t.Length == 0 || t.Length == 4) Apply(); }
            fromBox.TextChanged += (_, _) => Changed(fromBox);
            toBox.TextChanged += (_, _) => Changed(toBox);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(fromBox);
            var dash = new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Brush(p.Secondary) };
            Grid.SetColumn(dash, 1);
            row.Children.Add(dash);
            Grid.SetColumn(toBox, 2);
            row.Children.Add(toBox);
            return row;
        }

        Rebuild();
        flyout.Content = scroll;
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// The active filters as chips under the title, each with a remove button; rules typed in the
    /// search field shown outlined (they go by editing the search); then Clear All and Save as
    /// Smart List….
    /// </summary>
    void RebuildFilterChips()
    {
        filterChipsRow.Children.Clear();
        var typed = LibraryFilter.Parse(searchPill.Text.Trim());
        if (!HasActiveFilter && typed.Rules.Count == 0 && editingSmartList is null)
        {
            filterChipsRow.Visibility = Visibility.Collapsed;
            return;
        }
        var p = palette;

        foreach (var rule in filter.Rules.ToList())
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = rule.Summary, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.OnAccent) });
            stack.Children.Add(Look.CloseIcon(10, p.OnAccent));
            var chip = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = stack,
                Height = 28,
                Padding = new Thickness(12, 0, 10, 0),
                CornerRadius = new CornerRadius(14),
                Background = Look.Brush(p.Accent),
            };
            ToolTipService.SetToolTip(chip, $"Remove {rule.Summary}");
            chip.Click += (_, _) =>
            {
                filter.Rules.RemoveAll(r => r.Id == rule.Id);
                FilterChanged();
            };
            filterChipsRow.Children.Add(chip);
        }
        foreach (var rule in typed.Rules)
        {
            filterChipsRow.Children.Add(new Border
            {
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(14),
                BorderBrush = Look.Brush(p.PillBorder),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = rule.Summary,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Look.Brush(p.Secondary),
                },
            });
        }
        if (HasActiveFilter)
        {
            filterChipsRow.Children.Add(TextButton("Clear All", () =>
            {
                filter = new LibraryFilter();
                FilterChanged();
            }));
        }
        if (editingSmartList is { } editing)
        {
            // Editing a smart list's rules: the filter is its rules until Update or Cancel.
            var update = TextButton($"Update “{editing.Name}”", UpdateEditedSmartList);
            update.Background = Look.Brush(p.Accent);
            if (update.Content is TextBlock label) label.Foreground = Look.Brush(p.OnAccent);
            update.Padding = new Thickness(12, 0, 12, 0);
            filterChipsRow.Children.Add(update);
            filterChipsRow.Children.Add(TextButton("Cancel", () =>
            {
                editingSmartList = null;
                filter = new LibraryFilter();
                searchPill.Text = "";
                SelectSection("smart:" + editing.Id);
                FilterChanged();
            }));
        }
        else
        {
            filterChipsRow.Children.Add(TextButton("Save as Smart List…", () => _ = SaveSmartListAsync()));
        }
        filterChipsRow.Visibility = Visibility.Visible;
    }

    Button TextButton(string text, Action action)
    {
        var button = new Button
        {
            Style = Look.PlainButtonStyle,
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(14),
            Background = Look.Brush(Colors.Transparent),
            Content = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Look.Brush(palette.Text) },
        };
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Asks for a name and saves the filter (and any typed rules) as a smart list in lists.json.</summary>
    async Task SaveSmartListAsync()
    {
        if (library is null) return;
        var saved = filter.Combined(LibraryFilter.Parse(searchPill.Text.Trim()));
        if (saved.IsEmpty) return;
        var nameBox = new TextBox { PlaceholderText = "Name", Text = saved.Rules.FirstOrDefault()?.Summary ?? "Smart List" };
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.ActualTheme,
            Title = "New Smart List",
            Content = nameBox,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var name = nameBox.Text.Trim();
        if (name.Length == 0) name = "Smart List";
        try
        {
            var id = library.SaveSmartList(name, saved);
            // The list shows the same books: its rules replace the filter and search.
            filter = new LibraryFilter();
            searchPill.Text = "";
            section = "smart:" + id;
            FilterChanged();
        }
        catch (IOException e)
        {
            Log.Error("Saving a smart list", e);
        }
    }
}
