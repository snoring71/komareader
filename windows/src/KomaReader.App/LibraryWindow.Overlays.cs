using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Library overlays matching iPadOS: full-height frosted sidebar with count pills,
/// floating inverted Resume pill, vertical Letter Index scrubber with floating bubble,
/// Filter popover, Reading Stats modal, and Book Info modal.
/// </summary>
public sealed partial class LibraryWindow
{
    // Full-height frosted sidebar overlay (matches SidebarOverlay.swift).
    readonly Border dimmer = new()
    {
        Background = Look.Brush(Color.FromArgb(0x47, 0, 0, 0)),
        Visibility = Visibility.Collapsed,
    };
    readonly Border sidebar = new()
    {
        Width = 300,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Stretch,
        BorderThickness = new Thickness(0, 0, 1, 0),
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock sidebarTitle = new()
    {
        Text = "Library",
        FontSize = 19,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.DisplayFont,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    PillButton sidebarCloseBtn = null!;
    readonly StackPanel sidebarRows = new() { Spacing = 1, Padding = new Thickness(0, 0, 0, 24) };

    // Floating inverted Resume pill (bottom-right, matches ResumeButton in RootView.swift).
    readonly Border resumePill = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 34, 24),
        Height = 52,
        CornerRadius = new CornerRadius(26),
        Padding = new Thickness(18, 0, 20, 0),
        Visibility = Visibility.Collapsed,
    };
    readonly ContentControl resumeIcon = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock resumeHeading = new() { Text = "Resume", FontSize = 14.5, FontWeight = FontWeights.SemiBold, FontFamily = Look.Font };
    readonly TextBlock resumeTitle = new() { FontSize = 12, FontFamily = Look.Font, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200, Opacity = 0.85 };
    LibraryBook? resumeBook;

    // Vertical Letter Index scrubber along right (or left) edge (matches LetterIndex in LibraryGridView.swift).
    readonly Grid letterIndexHost = new()
    {
        Width = 26,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Stretch,
        Margin = new Thickness(0, 82, 2, 16),
        Background = Look.Brush(Colors.Transparent),
        Visibility = Visibility.Collapsed,
    };
    readonly StackPanel letterStrip = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Canvas letterBubbleLayer = new() { IsHitTestVisible = false };
    readonly Border letterBubble = new()
    {
        Width = 62,
        Height = 62,
        CornerRadius = new CornerRadius(31),
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock letterBubbleText = new()
    {
        FontSize = 30,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.DisplayFont,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    List<(string Key, LibraryBook Anchor)> letterAnchors = [];
    bool scrubbingIndex;
    string? activeIndexKey;

    // Reusable centered modal overlay for Reading Stats and Book Info.
    readonly Border modalBackdrop = new()
    {
        Background = Look.Brush(Color.FromArgb(0x66, 0, 0, 0)),
        Visibility = Visibility.Collapsed,
    };
    readonly Border modalCard = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(20),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(24),
        MaxWidth = 520,
        MinWidth = 360,
        Visibility = Visibility.Collapsed,
    };

    void BuildOverlays()
    {
        // Sidebar shell.
        var sidebarGrid = new Grid();
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebarGrid.RowDefinitions.Add(new RowDefinition());

        var header = new Grid { Height = 64, Padding = new Thickness(16, 12, 14, 6) };
        header.Children.Add(sidebarTitle);
        sidebarCloseBtn = new PillButton(Look.SidebarIcon(18, palette.Text), "Close Sidebar", palette, 36);
        sidebarCloseBtn.Button.HorizontalAlignment = HorizontalAlignment.Right;
        sidebarCloseBtn.Button.Click += (_, _) => CloseSidebar();
        header.Children.Add(sidebarCloseBtn.Button);
        sidebarGrid.Children.Add(header);

        var scroll = new ScrollViewer { Content = sidebarRows };
        Grid.SetRow(scroll, 1);
        sidebarGrid.Children.Add(scroll);
        sidebar.Child = sidebarGrid;
        dimmer.Tapped += (_, _) => CloseSidebar();

        // Resume pill.
        var resumeStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var resumeTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        resumeTextStack.Children.Add(resumeHeading);
        resumeTextStack.Children.Add(resumeTitle);
        resumeStack.Children.Add(resumeIcon);
        resumeStack.Children.Add(resumeTextStack);
        resumePill.Child = resumeStack;
        resumePill.Tapped += (_, _) => { if (resumeBook is not null) Read(resumeBook); };
        resumePill.RightTapped += (_, e) =>
        {
            if (library is null) return;
            var recent = library.RecentBooks(8);
            if (recent.Count == 0) return;
            var menu = new MenuFlyout();
            foreach (var b in recent)
            {
                var item = new MenuFlyoutItem
                {
                    Text = b.Title,
                    Icon = new FontIcon { Glyph = b.IsFinished ? "\uE73E" : "\uE736" },
                };
                item.Click += (_, _) => Read(b);
                menu.Items.Add(item);
            }
            menu.ShowAt(resumePill, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedRight });
            e.Handled = true;
        };

        // Letter index strip + floating bubble.
        letterIndexHost.Children.Add(letterStrip);
        letterBubble.Child = letterBubbleText;
        letterBubbleLayer.Children.Add(letterBubble);
        letterIndexHost.PointerPressed += (s, e) =>
        {
            if (!e.GetCurrentPoint(letterIndexHost).Properties.IsLeftButtonPressed) return;
            scrubbingIndex = true;
            letterIndexHost.CapturePointer(e.Pointer);
            ScrubLetterIndex(e.GetCurrentPoint(letterIndexHost).Position.Y);
            e.Handled = true;
        };
        letterIndexHost.PointerMoved += (s, e) =>
        {
            if (!scrubbingIndex) return;
            ScrubLetterIndex(e.GetCurrentPoint(letterIndexHost).Position.Y);
            e.Handled = true;
        };
        letterIndexHost.PointerReleased += (s, e) =>
        {
            if (!scrubbingIndex) return;
            scrubbingIndex = false;
            letterIndexHost.ReleasePointerCapture(e.Pointer);
            activeIndexKey = null;
            letterBubble.Visibility = Visibility.Collapsed;
            e.Handled = true;
        };
        letterIndexHost.PointerCaptureLost += (_, _) =>
        {
            scrubbingIndex = false;
            activeIndexKey = null;
            letterBubble.Visibility = Visibility.Collapsed;
        };

        // Modal backdrop dismiss.
        modalBackdrop.Tapped += (_, _) => CloseModal();
    }

    void PaintOverlays()
    {
        var p = palette;
        sidebar.Background = Look.GlassBrush(p.SidebarTint, p.SidebarFallback, p.Dark, opacity: p.Dark ? 0.85 : 0.88);
        sidebar.BorderBrush = Look.Brush(p.PillBorder);
        sidebarTitle.Foreground = Look.Brush(p.Text);
        sidebarCloseBtn.ApplyTheme(p);
        sidebarCloseBtn.SetIcon(Look.SidebarIcon(18, p.Text));
        BuildSidebarRows();

        // Inverted high-contrast Resume pill (black in light mode, white in dark mode).
        resumePill.Background = Look.Brush(p.Text);
        resumeIcon.Content = Look.BookFillIcon(20, p.OnAccent);
        resumeHeading.Foreground = Look.Brush(p.OnAccent);
        resumeTitle.Foreground = Look.Brush(p.OnAccent);

        Look.PaintPill(letterBubble, p);
        letterBubbleText.Foreground = Look.Brush(p.Text);
        RebuildLetterIndex();

        modalCard.Background = Look.Brush(p.PanelFill);
        modalCard.BorderBrush = Look.Brush(p.PanelBorder);
    }

    // MARK: Sidebar

    void ToggleSidebar()
    {
        if (sidebar.Visibility == Visibility.Visible) CloseSidebar();
        else OpenSidebar();
    }

    void OpenSidebar()
    {
        BuildSidebarRows();
        dimmer.Visibility = Visibility.Visible;
        sidebar.Visibility = Visibility.Visible;
        UpdatePassThrough();
    }

    void CloseSidebar()
    {
        dimmer.Visibility = Visibility.Collapsed;
        sidebar.Visibility = Visibility.Collapsed;
        UpdatePassThrough();
    }

    void SelectSection(string key)
    {
        section = key;
        CloseSidebar();
        ShowGrid();
    }

    void BuildSidebarRows()
    {
        sidebarRows.Children.Clear();
        var p = palette;
        var all = library?.Books ?? [];
        var contCount = library?.ContinueReading().Count ?? 0;
        var upNextCount = library?.UpNext().Count ?? 0;
        var unreadCount = all.Count(b => b.Latest is null);
        var readingCount = all.Count(b => b.IsInProgress);
        var readCount = all.Count(b => b.IsFinished);
        var favCount = all.Count(b => b.IsFavorite);
        var markCount = all.Count(b => b.HasBookmarks);

        void AddSectionHeader(string title)
        {
            sidebarRows.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                FontFamily = Look.Font,
                Foreground = Look.Brush(p.Text),
                Margin = new Thickness(18, 20, 18, 6),
            });
        }

        void AddRow(string key, string label, string glyph, int? count, Action? customAction = null)
        {
            var selected = customAction is null && section == key;
            var row = new Grid { Height = 38, Padding = new Thickness(18, 0, 18, 0) };
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Look.Brush(p.Text), Width = 22 });
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontFamily = Look.Font,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Look.Brush(p.Text),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 175,
            });
            if (count is > 0)
            {
                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(7, 1, 7, 1),
                    Background = Look.Brush(p.CountPill),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = $"{count.Value:N0}",
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        FontFamily = Look.Font,
                        Foreground = Look.Brush(Colors.White),
                    },
                });
            }
            row.Children.Add(stack);

            var btn = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Look.Brush(selected ? p.Selected : Colors.Transparent),
            };
            btn.PointerEntered += (_, _) => { if (!selected) btn.Background = Look.Brush(p.Hover); };
            btn.PointerExited += (_, _) => { if (!selected) btn.Background = Look.Brush(Colors.Transparent); };
            btn.Click += (_, _) =>
            {
                if (customAction is not null) customAction();
                else SelectSection(key);
            };
            sidebarRows.Children.Add(btn);
        }

        // Primary group.
        AddRow("all", "All Books", "\uE8F1", all.Count);
        AddRow("continue", "Continue Reading", "\uE768", contCount);
        AddRow("upnext", "Up Next", "\uE893", upNextCount);

        // Status group.
        AddSectionHeader("Status");
        AddRow("unread", "Unread", "\uE7C3", unreadCount);
        AddRow("reading", "Reading", "\uE736", readingCount);
        AddRow("read", "Read", "\uE73E", readCount);
        AddRow("favorites", "Favorites", "\uEB51", favCount);
        AddRow("bookmarked", "Bookmarked", "\uE8A4", markCount);

        // Synced Reading Lists (lists.json).
        var readingLists = library?.Lists?.Shown.Where(l => l.Kind == "reading").ToList() ?? [];
        if (readingLists.Count > 0)
        {
            AddSectionHeader("Reading Lists");
            foreach (var list in readingLists)
                AddRow($"list:{list.Id}", list.Name, "\uE8FD", list.BookIds?.Count ?? 0);
        }

        // Synced Tags (tags.json & book tags).
        var tags = library?.TagSummary() ?? [];
        if (tags.Count > 0)
        {
            AddSectionHeader("Tags");
            foreach (var (name, count) in tags)
                AddRow($"tag:{name}", name, "\uE8EC", count);
        }

        // Footer actions.
        sidebarRows.Children.Add(new Rectangle
        {
            Height = 1,
            Fill = Look.Brush(p.Divider),
            Margin = new Thickness(18, 14, 18, 10),
        });
        AddRow("_stats", "Reading Stats…", "\uE9D2", null, () => { CloseSidebar(); ShowStatsModal(); });
        AddRow("_setup", "Library Folders…", "\uE8B7", null, () => { CloseSidebar(); ShowSetup(); });
    }

    // MARK: Resume Pill

    void UpdateResumePill()
    {
        if (library is null || !body.Children.Contains(grid))
        {
            resumeBook = null;
            resumePill.Visibility = Visibility.Collapsed;
            return;
        }
        var last = library.RecentBooks(1).FirstOrDefault();
        resumeBook = last;
        if (last is null)
        {
            resumePill.Visibility = Visibility.Collapsed;
            return;
        }
        resumeTitle.Text = last.Title;
        resumePill.Visibility = Visibility.Visible;
    }

    // MARK: Letter Index Scrubber

    void RebuildLetterIndex()
    {
        letterStrip.Children.Clear();
        letterAnchors.Clear();

        var allowIndex = settings.SortOrder == "title"
            && string.IsNullOrWhiteSpace(searchPill.Text)
            && section is not ("continue" or "upnext")
            && !section.StartsWith("list:", StringComparison.Ordinal)
            && shown.Count > 24;

        if (!allowIndex)
        {
            letterIndexHost.Visibility = Visibility.Collapsed;
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var book in shown)
        {
            var key = book.IndexLetter;
            if (seen.Add(key)) letterAnchors.Add((key, book));
        }

        if (letterAnchors.Count <= 1)
        {
            letterIndexHost.Visibility = Visibility.Collapsed;
            return;
        }

        letterIndexHost.HorizontalAlignment = settings.IndexOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        letterIndexHost.Margin = settings.IndexOnLeft ? new Thickness(4, 82, 0, 16) : new Thickness(0, 82, 2, 16);
        letterIndexHost.Visibility = Visibility.Visible;

        var availHeight = Math.Max(200, root.ActualHeight - 120);
        const double minRow = 14;
        const double maxRow = 18;
        var slots = CompressIndexSlots(letterAnchors.Select(a => a.Key).ToList(), availHeight, minRow);
        var rowH = Math.Min(maxRow, availHeight / Math.Max(1, slots.Count));
        var brush = Look.Brush(palette.Text);

        foreach (var slot in slots)
        {
            letterStrip.Children.Add(new TextBlock
            {
                Text = slot ?? "•",
                FontSize = slot is null ? 8 : 10.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = Look.Font,
                Foreground = brush,
                Height = rowH,
                Width = 20,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
    }

    static List<string?> CompressIndexSlots(List<string> keys, double height, double minRow)
    {
        var fits = (int)(height / minRow);
        if (keys.Count <= fits || fits < 3) return keys.Cast<string?>().ToList();
        var count = fits % 2 == 1 ? fits : fits - 1;
        var letters = (count + 1) / 2;
        var result = new List<string?>(count);
        for (var i = 0; i < letters; i++)
        {
            var idx = letters == 1 ? 0 : (int)Math.Round((double)i * (keys.Count - 1) / (letters - 1));
            if (i > 0) result.Add(null);
            result.Add(keys[idx]);
        }
        return result;
    }

    void ScrubLetterIndex(double y)
    {
        if (letterAnchors.Count == 0 || letterStrip.ActualHeight <= 0) return;
        var top = (letterIndexHost.ActualHeight - letterStrip.ActualHeight) / 2;
        var frac = Math.Clamp((y - top) / Math.Max(1, letterStrip.ActualHeight), 0, 1);
        var index = Math.Clamp((int)Math.Floor(frac * letterAnchors.Count), 0, letterAnchors.Count - 1);
        var (key, anchor) = letterAnchors[index];

        letterBubbleText.Text = key;
        letterBubble.Visibility = Visibility.Visible;
        var hostOrigin = letterIndexHost.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0));
        var bx = settings.IndexOnLeft ? hostOrigin.X + letterIndexHost.ActualWidth + 14 : hostOrigin.X - letterBubble.Width - 14;
        var by = Math.Clamp(hostOrigin.Y + y - letterBubble.Height / 2, 80, Math.Max(80, root.ActualHeight - letterBubble.Height - 20));
        Canvas.SetLeft(letterBubble, bx);
        Canvas.SetTop(letterBubble, by);

        if (key != activeIndexKey)
        {
            activeIndexKey = key;
            grid.ScrollIntoView(anchor, ScrollIntoViewAlignment.Leading);
        }
    }

    // MARK: Filter Popover & Active Chips

    void ShowFilterPopover(FrameworkElement anchor)
    {
        var p = palette;
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = Look.PopoverPresenterStyle(p),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        };

        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(18), Width = 310, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock { Text = "Filter Books", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });

        var statusChoice = new MonoChoiceBar<string>(
            new[] { ("any", "Any"), ("unread", "Unread"), ("reading", "Reading"), ("read", "Read") },
            filterStatus ?? "any",
            p,
            v => { filterStatus = v == "any" ? null : v; ShowGrid(); });
        panel.Children.Add(statusChoice.Root);

        panel.Children.Add(new MonoToggleRow("Favorites Only", filterFavoritesOnly, p, on => { filterFavoritesOnly = on; ShowGrid(); }).Root);
        panel.Children.Add(new MonoToggleRow("Bookmarked Only", filterBookmarkedOnly, p, on => { filterBookmarkedOnly = on; ShowGrid(); }).Root);

        var tags = library?.TagSummary() ?? [];
        if (tags.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Tag", FontSize = 13.5, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Secondary) });
            var tagCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "Any tag",
            };
            tagCombo.Items.Add("Any tag");
            foreach (var (name, _) in tags) tagCombo.Items.Add(name);
            tagCombo.SelectedIndex = filterTag is null ? 0 : Math.Max(0, tags.FindIndex(t => string.Equals(t.Name, filterTag, StringComparison.OrdinalIgnoreCase)) + 1);
            tagCombo.SelectionChanged += (_, _) =>
            {
                filterTag = tagCombo.SelectedIndex <= 0 ? null : tags[tagCombo.SelectedIndex - 1].Name;
                ShowGrid();
            };
            panel.Children.Add(tagCombo);
        }

        if (HasActiveFilter)
        {
            var clear = ActionPillButton("Clear Filters", primary: false);
            clear.HorizontalAlignment = HorizontalAlignment.Stretch;
            clear.Click += (_, _) =>
            {
                filterStatus = null;
                filterFavoritesOnly = false;
                filterBookmarkedOnly = false;
                filterTag = null;
                flyout.Hide();
                ShowGrid();
            };
            panel.Children.Add(clear);
        }

        flyout.Content = panel;
        flyout.ShowAt(anchor);
    }

    void RebuildFilterChips()
    {
        filterChipsRow.Children.Clear();
        if (!HasActiveFilter)
        {
            filterChipsRow.Visibility = Visibility.Collapsed;
            return;
        }
        var p = palette;
        void AddChip(string text, Action onClear)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.OnAccent) });
            stack.Children.Add(Look.CloseIcon(10, p.OnAccent));
            var btn = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = stack,
                Height = 28,
                Padding = new Thickness(12, 0, 10, 0),
                CornerRadius = new CornerRadius(14),
                Background = Look.Brush(p.Text),
            };
            btn.Click += (_, _) => { onClear(); ShowGrid(); };
            filterChipsRow.Children.Add(btn);
        }

        if (filterStatus is { } s) AddChip(s switch { "unread" => "Unread", "reading" => "Reading", _ => "Read" }, () => filterStatus = null);
        if (filterFavoritesOnly) AddChip("Favorites", () => filterFavoritesOnly = false);
        if (filterBookmarkedOnly) AddChip("Bookmarked", () => filterBookmarkedOnly = false);
        if (filterTag is { } t) AddChip($"Tag: {t}", () => filterTag = null);
        filterChipsRow.Visibility = Visibility.Visible;
    }

    // MARK: Reading Stats & Book Info Modals

    void ShowModal(UIElement content)
    {
        modalCard.Child = content;
        modalCard.Background = Look.Brush(palette.PanelFill);
        modalCard.BorderBrush = Look.Brush(palette.PanelBorder);
        modalBackdrop.Visibility = Visibility.Visible;
        modalCard.Visibility = Visibility.Visible;
        UpdatePassThrough();
    }

    void CloseModal()
    {
        modalBackdrop.Visibility = Visibility.Collapsed;
        modalCard.Visibility = Visibility.Collapsed;
        modalCard.Child = null;
        UpdatePassThrough();
    }

    void ShowStatsModal()
    {
        var p = palette;
        var all = library?.Books ?? [];
        var finished = all.Count(b => b.IsFinished);
        var inProgress = all.Count(b => b.IsInProgress);
        var unread = all.Count(b => b.Latest is null);
        var favorites = all.Count(b => b.IsFavorite);
        var pagesRead = all.Sum(b => b.Latest is { } l ? (l.Progress.Finished ? l.Progress.PageCount : l.Progress.Page + 1) : 0);

        var rootPanel = new StackPanel { Spacing = 18 };
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = "Reading Stats", FontSize = 22, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.HorizontalAlignment = HorizontalAlignment.Right;
        close.Button.Click += (_, _) => CloseModal();
        top.Children.Add(close.Button);
        rootPanel.Children.Add(top);

        var statsGrid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        statsGrid.RowDefinitions.Add(new RowDefinition());
        statsGrid.RowDefinitions.Add(new RowDefinition());
        statsGrid.RowDefinitions.Add(new RowDefinition());

        Border Tile(string value, string label) => new()
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Background = Look.Brush(p.Hover),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Foreground = Look.Brush(p.Text) },
                    new TextBlock { Text = label, FontSize = 13, Foreground = Look.Brush(p.Secondary) },
                },
            },
        };

        var tiles = new[]
        {
            ($"{all.Count:N0}", "Total Books"),
            ($"{finished:N0}", "Finished"),
            ($"{inProgress:N0}", "Reading"),
            ($"{unread:N0}", "Unread"),
            ($"{favorites:N0}", "Favorites"),
            ($"{pagesRead:N0}", "Pages Read"),
        };
        for (var i = 0; i < tiles.Length; i++)
        {
            var tile = Tile(tiles[i].Item1, tiles[i].Item2);
            Grid.SetRow(tile, i / 2);
            Grid.SetColumn(tile, i % 2);
            statsGrid.Children.Add(tile);
        }
        rootPanel.Children.Add(statsGrid);
        ShowModal(rootPanel);
    }

    void ShowBookInfoModal(LibraryBook book)
    {
        var p = palette;
        var panel = new StackPanel { Spacing = 16, Width = 440 };
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = "Book Info", FontSize = 20, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.HorizontalAlignment = HorizontalAlignment.Right;
        close.Button.Click += (_, _) => CloseModal();
        top.Children.Add(close.Button);
        panel.Children.Add(top);

        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var thumb = new Border
        {
            Width = 84,
            Height = 124,
            CornerRadius = new CornerRadius(6),
            Background = Look.Brush(p.Placeholder),
            Child = new Image { Source = Bitmap(book), Stretch = Stretch.UniformToFill },
        };
        header.Children.Add(thumb);

        var meta = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = book.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text), TextWrapping = TextWrapping.Wrap, MaxLines = 3 });
        if (!string.IsNullOrWhiteSpace(book.Series))
            meta.Children.Add(new TextBlock { Text = book.Series, FontSize = 13.5, Foreground = Look.Brush(p.Secondary) });
        if (!string.IsNullOrWhiteSpace(book.Author))
            meta.Children.Add(new TextBlock { Text = book.Author, FontSize = 13, Foreground = Look.Brush(p.Secondary) });
        var statusLine = book.IsFinished ? "Read" : book.IsInProgress ? $"Reading · {(int)(book.Fraction * 100)}%" : "Unread";
        meta.Children.Add(new TextBlock { Text = statusLine, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Text), Margin = new Thickness(0, 6, 0, 0) });
        Grid.SetColumn(meta, 1);
        header.Children.Add(meta);
        panel.Children.Add(header);

        var details = new StackPanel { Spacing = 6 };
        void Detail(string k, string v)
        {
            var r = new Grid();
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            r.ColumnDefinitions.Add(new ColumnDefinition());
            r.Children.Add(new TextBlock { Text = k, FontSize = 13, Foreground = Look.Brush(p.Secondary) });
            var val = new TextBlock { Text = v, FontSize = 13, Foreground = Look.Brush(p.Text), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(val, 1);
            r.Children.Add(val);
            details.Children.Add(r);
        }
        Detail("Format", book.File.Format.ToString().ToUpperInvariant());
        if (book.File.Size is { } sz) Detail("Size", FormatFileSize(sz));
        if (book.PageCount is { } pc and > 0) Detail("Pages", $"{pc}");
        if (book.Tags.Count > 0) Detail("Tags", string.Join(", ", book.Tags));
        Detail("Location", book.File.RelativePath);
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Background = Look.Brush(p.Hover),
            Child = details,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var readBtn = ActionPillButton("Read Now", primary: true);
        readBtn.Click += (_, _) => { CloseModal(); Read(book); };
        var exploreBtn = ActionPillButton("Show in Explorer", primary: false);
        exploreBtn.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{book.File.FullPath}\"");
        actions.Children.Add(readBtn);
        actions.Children.Add(exploreBtn);
        panel.Children.Add(actions);

        ShowModal(panel);
    }
}
