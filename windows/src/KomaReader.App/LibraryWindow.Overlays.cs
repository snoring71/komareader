using System.Numerics;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Text.Json.Nodes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Library overlays: animated slide-in/slide-out full-height frosted sidebar with count pills,
/// floating inverted Resume pill, Filter popover, Reading Stats modal, and Book Info modal.
/// </summary>
public sealed partial class LibraryWindow
{
    const float SidebarHiddenX = -312f;

    // Animated slide-over sidebar + smooth dimmed backdrop.
    readonly Border dimmer = new()
    {
        Background = Look.Brush(Color.FromArgb(0x52, 0, 0, 0)),
        Opacity = 0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    readonly Border sidebar = new()
    {
        Width = 300,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Stretch,
        BorderThickness = new Thickness(0, 0, 1, 0),
        Translation = new Vector3(SidebarHiddenX, 0, 0),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    readonly DispatcherTimer sidebarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    bool sidebarOpen;

    readonly TextBlock sidebarTitle = new()
    {
        Text = "Library",
        FontSize = 19,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.DisplayFont,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly FontIcon sidebarTitleChevron = new() { Glyph = "\uE70D", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    PillButton sidebarCloseBtn = null!;
    readonly StackPanel sidebarRows = new() { Spacing = 1, Padding = new Thickness(0, 0, 0, 24) };

    // Floating inverted Resume pill (bottom-right, clear of the scrollbar).
    readonly Border resumePill = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 26, 24),
        Height = 52,
        CornerRadius = new CornerRadius(26),
        Padding = new Thickness(18, 0, 20, 0),
        Visibility = Visibility.Collapsed,
    };
    readonly ContentControl resumeIcon = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock resumeHeading = new() { Text = "Resume", FontSize = 14.5, FontWeight = FontWeights.SemiBold, FontFamily = Look.Font };
    readonly TextBlock resumeTitle = new() { FontSize = 12, FontFamily = Look.Font, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200, Opacity = 0.85 };
    LibraryBook? resumeBook;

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
        // Smooth compositor slide & fade transitions for the sidebar overlay.
        sidebar.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(260) };
        dimmer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        sidebarHideTimer.Tick += (_, _) =>
        {
            sidebarHideTimer.Stop();
            if (sidebarOpen) return;
            sidebar.Visibility = Visibility.Collapsed;
            dimmer.Visibility = Visibility.Collapsed;
        };

        // Sidebar shell.
        var sidebarGrid = new Grid();
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebarGrid.RowDefinitions.Add(new RowDefinition());

        var header = new Grid { Height = 64, Padding = new Thickness(16, 12, 14, 6) };
        // The title is the open library's name; with several libraries it is a menu to switch (as on the iPad).
        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleStack.Children.Add(sidebarTitle);
        titleStack.Children.Add(sidebarTitleChevron);
        var titleButton = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = titleStack,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(10),
            MaxWidth = 200,
        };
        titleButton.Click += (_, _) =>
        {
            if (settings.Libraries.Count > 1) LibrariesMenu().ShowAt(titleButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Bottom });
        };
        header.Children.Add(titleButton);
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
            var menu = Fade.Menu();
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

        modalBackdrop.Tapped += (_, _) => CloseModal();
        Fade.Attach(modalBackdrop);
        Fade.Attach(modalCard);
    }

    void PaintOverlays()
    {
        var p = palette;
        sidebar.Background = Look.GlassBrush(p.SidebarTint, p.SidebarFallback, p.Dark, opacity: p.Dark ? 0.88 : 0.88);
        sidebar.BorderBrush = Look.Brush(p.PillBorder);
        sidebarTitle.Foreground = Look.Brush(p.Text);
        sidebarTitleChevron.Foreground = Look.Brush(p.Secondary);
        sidebarCloseBtn.ApplyTheme(p);
        sidebarCloseBtn.SetIcon(Look.SidebarIcon(18, p.Text));
        BuildSidebarRows();

        resumePill.Background = Look.Brush(p.Accent);
        resumeIcon.Content = Look.BookFillIcon(20, p.OnAccent);
        resumeHeading.Foreground = Look.Brush(p.OnAccent);
        resumeTitle.Foreground = Look.Brush(p.OnAccent);

        modalCard.Background = Look.PanelGlass(p);
        modalCard.BorderBrush = Look.Brush(p.PanelBorder);
    }

    // MARK: Animated Sidebar

    void ToggleSidebar()
    {
        if (sidebarOpen) CloseSidebar();
        else OpenSidebar();
    }

    void OpenSidebar()
    {
        sidebarHideTimer.Stop();
        sidebarOpen = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        BuildSidebarRows();
        // In the log, so a slow sidebar can be traced to its rows or to the slide-in.
        Log.Info($"Sidebar rows built in {timer.ElapsedMilliseconds} ms");

        var wasHidden = sidebar.Visibility != Visibility.Visible;
        if (wasHidden)
        {
            // Place off-screen before making visible so the compositor animates cleanly from left to 0.
            sidebar.TranslationTransition = null;
            sidebar.Translation = new Vector3(SidebarHiddenX, 0, 0);
            dimmer.OpacityTransition = null;
            dimmer.Opacity = 0;
            dimmer.Visibility = Visibility.Visible;
            sidebar.Visibility = Visibility.Visible;
            sidebar.UpdateLayout();
            sidebar.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(260) };
            dimmer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        }

        sidebar.IsHitTestVisible = true;
        dimmer.IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!sidebarOpen) return;
            sidebar.Translation = Vector3.Zero;
            dimmer.Opacity = 1;
        });
        UpdatePassThrough();
    }

    void CloseSidebar()
    {
        if (!sidebarOpen) return;
        sidebarOpen = false;
        sidebar.IsHitTestVisible = false;
        dimmer.IsHitTestVisible = false;
        sidebar.Translation = new Vector3(SidebarHiddenX, 0, 0);
        dimmer.Opacity = 0;
        sidebarHideTimer.Stop();
        sidebarHideTimer.Start();
        UpdatePassThrough();
    }

    void SelectSection(string key)
    {
        backStack.Clear();
        section = key;
        CloseSidebar();
        ShowGrid();
    }

    string? sidebarCountsKey;
    readonly Dictionary<string, int> sidebarCounts = [];

    void BuildSidebarRows()
    {
        sidebarRows.Children.Clear();
        var p = palette;
        var all = library?.Books ?? [];
        // The counts are kept until the books, lists, pins or hidden Up Next series change, so
        // opening the sidebar again is only building its rows.
        var countsKey = string.Join("|", library?.Version ?? -1, all.Count, string.Join(",", settings.Pinned), settings.UpNextHidden.Count,
            string.Join(",", (library?.SmartLists ?? []).Select(l => l.Id + (l.Filter?.ToJsonString() ?? "") + l.Limit)));
        if (countsKey != sidebarCountsKey)
        {
            sidebarCounts.Clear();
            sidebarCountsKey = countsKey;
        }
        int Count(string key, Func<int> compute)
        {
            if (!sidebarCounts.TryGetValue(key, out var value)) sidebarCounts[key] = value = compute();
            return value;
        }
        var contCount = Count("continue", () => library?.ContinueReading().Count ?? 0);
        var upNextCount = Count("upnext", () => library?.UpNext().Count ?? 0);
        var unreadCount = Count("unread", () => all.Count(b => b.Status == "unread"));
        var readingCount = Count("reading", () => all.Count(b => b.Status == "reading"));
        var readCount = Count("read", () => all.Count(b => b.IsFinished));
        var favCount = Count("favorites", () => all.Count(b => b.IsFavorite));
        var markCount = Count("bookmarked", () => all.Count(b => b.HasBookmarks));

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

        Button AddRow(string key, string label, string glyph, int? count, Action? customAction = null)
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
                    Height = 20,
                    MinWidth = 22,
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(7, 0, 7, 0),
                    Background = Look.Brush(p.CountPill),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = $"{count.Value:N0}",
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        FontFamily = Look.Font,
                        LineHeight = 12,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 1.5),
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
            return btn;
        }

        AddRow("all", "All Books", "\uE8F1", all.Count);
        AddRow("continue", "Continue Reading", "\uE768", contCount);
        AddRow("upnext", "Up Next", "\uE893", upNextCount);
        if (library is { } catalogLib)
        {
            AddRow("series", "Series", GlyphFor("series"), Count("series", () => catalogLib.SeriesGroups.Count));
            AddRow("authors", "Authors", GlyphFor("authors"), Count("authors", () => catalogLib.AuthorGroups.Count(g => g.Name.Length > 0)));
            AddRow("publishers", "Publishers", GlyphFor("publishers"), Count("publishers", () => catalogLib.PublisherGroups.Count(g => g.Name.Length > 0)));
            AddRow("folders", "Folders", GlyphFor("folders"), Count("folders", () => LibraryCatalog.Subfolders(all, "").Count));
        }

        // Series, authors, publishers and folders pinned here, in the order they were pinned.
        var pins = settings.Pinned.Where(key => Count("pin?" + key, () => LibraryCatalog.BooksOf(all, key).Count > 0 || GroupsFor(key).Count > 0 ? 1 : 0) > 0).ToList();
        if (pins.Count > 0)
        {
            AddSectionHeader("Pinned");
            foreach (var key in pins)
            {
                var count = Count("pin:" + key, () => key.StartsWith("folder:", StringComparison.Ordinal)
                    ? all.Count(b => b.FolderPath == key[7..] || b.FolderPath.StartsWith(key[7..] + "/", StringComparison.Ordinal))
                    : LibraryCatalog.BooksOf(all, key).Count);
                var row = AddRow(key, SectionTitle(key), GlyphFor(key), count);
                var menu = Fade.Menu();
                var unpin = new MenuFlyoutItem { Text = "Unpin from Sidebar", Icon = new FontIcon { Glyph = "\uE77A" } };
                var pinKey = key;
                unpin.Click += (_, _) => SetPinned(pinKey, false);
                menu.Items.Add(unpin);
                row.ContextFlyout = menu;
            }
        }

        AddSectionHeader("Status");
        AddRow("unread", "Unread", "\uE7C3", unreadCount);
        AddRow("reading", "Reading", "\uE736", readingCount);
        AddRow("read", "Read", "\uE73E", readCount);
        AddRow("favorites", "Favorites", "\uEB51", favCount);
        AddRow("bookmarked", "Bookmarked", "\uE8A4", markCount);

        // Smart lists saved here or on the iPad (Filter › Save as Smart List…).
        var smartLists = library?.SmartLists ?? [];
        if (smartLists.Count > 0 && library is { } lib)
        {
            AddSectionHeader("Smart Lists");
            foreach (var list in smartLists)
            {
                var matches = Count("smart:" + list.Id, () => all.Count(SmartMatch(list)));
                var row = AddRow($"smart:{list.Id}", list.Name, "\uE71C", list.Limit is > 0 and var limit ? Math.Min(limit, matches) : matches);
                row.ContextFlyout = ListMenu(list);
            }
        }

        var readingLists = library?.ReadingLists ?? [];
        if (readingLists.Count > 0)
        {
            AddSectionHeader("Reading Lists");
            foreach (var list in readingLists)
                AddRow($"list:{list.Id}", list.Name, "\uE8FD", list.BookIds?.Count ?? 0).ContextFlyout = ListMenu(list);
        }

        var tags = library?.TagSummary() ?? [];  // one pass over the books
        if (tags.Count > 0)
        {
            AddSectionHeader("Tags");
            foreach (var (name, count) in tags)
                AddRow($"tag:{name}", name, "\uE8EC", count);
        }

        // All Libraries: which libraries it shows (the iPad's Libraries section), with their books.
        if (settings.IsAllLibraries && settings.Libraries.Count > 1)
        {
            AddSectionHeader("Libraries");
            var parts = library?.Parts ?? Array.Empty<Library>();
            foreach (var place in settings.Libraries)
            {
                var shown = !settings.HiddenFromAll.Contains(place.Folder, StringComparer.OrdinalIgnoreCase);
                var part = parts.FirstOrDefault(l => string.Equals(l.Folder, place.Folder, StringComparison.OrdinalIgnoreCase));
                var target = place;
                var row = AddRow($"_library:{place.Folder}", place.Name, shown ? "\uE73A" : "\uE739", part?.Books.Count, () => _ = ToggleInAllAsync(target));
                ToolTipService.SetToolTip(row, shown ? "Shown in All Libraries: click to hide" : "Hidden from All Libraries: click to show");
            }
        }

        sidebarRows.Children.Add(new Rectangle
        {
            Height = 1,
            Fill = Look.Brush(p.Divider),
            Margin = new Thickness(18, 14, 18, 10),
        });
        AddRow("_stats", "Reading Stats…", "\uE9D2", null, () => { CloseSidebar(); ShowStatsModal(); });
        AddRow("_covers", "Cover Appearance…", "\uE790", null, () => { CloseSidebar(); ShowCoverAppearanceModal(); });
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

    // MARK: Reading Stats & Book Info Modals

    void ShowModal(UIElement content, double maxWidth = 520)
    {
        modalCard.MaxWidth = maxWidth;
        modalCard.Child = content;
        modalCard.Background = Look.PanelGlass(palette);
        modalCard.BorderBrush = Look.Brush(palette.PanelBorder);
        modalBackdrop.Visibility = Visibility.Visible;
        modalCard.Visibility = Visibility.Visible;
        UpdatePassThrough();
    }

    void CloseModal()
    {
        modalBackdrop.Visibility = Visibility.Collapsed;
        modalCard.Visibility = Visibility.Collapsed;
        Fade.ClearWhenHidden(modalCard, modalCard);
        statsState = null;
        UpdatePassThrough();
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

    /// <summary>
    /// Cover Appearance modal matching iOS SettingsView / CoverStyle:
    /// Cover Shadow on/off toggle, strength slider (0–100%), four shadow directions
    /// (All Around, Below, Below Right, Below Left), cover shape, and rounded corners.
    /// </summary>
    void ShowCoverAppearanceModal()
    {
        var p = palette;
        var panel = new StackPanel { Spacing = 16, Width = 440, RequestedTheme = root.ActualTheme };

        var top = new Grid();
        top.Children.Add(new TextBlock
        {
            Text = "Cover Appearance",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            FontFamily = Look.DisplayFont,
            Foreground = Look.Brush(p.Text),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.HorizontalAlignment = HorizontalAlignment.Right;
        close.Button.Click += (_, _) => CloseModal();
        top.Children.Add(close.Button);
        panel.Children.Add(top);

        var syncing = false;
        var pendingShadow = ShadowStrength;
        var shadowWrite = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        var lastNonZeroShadow = ShadowStrength > 0.001 ? ShadowStrength : 0.35;

        var strengthValueLabel = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Text),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var strengthSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 5,
            Value = Math.Round(ShadowStrength * 100),
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var directionSection = new StackPanel { Spacing = 8 };
        MonoToggleRow shadowToggle = null!;
        MonoChoiceBar<string> directionChoice = null!;
        MonoChoiceBar<string> shapeChoice = null!;
        MonoToggleRow roundedToggle = null!;

        void SyncShadowControls(double strength)
        {
            var on = strength > 0.001;
            strengthValueLabel.Text = on ? $"{Math.Round(strength * 100):0}%" : "Off";
            directionSection.Opacity = on ? 1.0 : 0.4;
            directionSection.IsHitTestVisible = on;
        }

        shadowToggle = new MonoToggleRow("Cover Shadow", ShadowStrength > 0.001, p, on =>
        {
            if (syncing) return;
            syncing = true;
            var next = on ? lastNonZeroShadow : 0.0;
            SetLibrarySetting("libraryAppearance", "library.coverShadow", JsonValue.Create(next));
            strengthSlider.Value = Math.Round(next * 100);
            SyncShadowControls(next);
            syncing = false;
            RefreshVisibleCells();
        });
        panel.Children.Add(shadowToggle.Root);

        var strengthSection = new StackPanel { Spacing = 4 };
        var strengthHeader = new Grid();
        strengthHeader.Children.Add(new TextBlock
        {
            Text = "Shadow Strength",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Secondary),
            VerticalAlignment = VerticalAlignment.Center,
        });
        strengthHeader.Children.Add(strengthValueLabel);
        strengthSection.Children.Add(strengthHeader);
        strengthSlider.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            var s = Math.Round(strengthSlider.Value) / 100.0;
            if (s > 0.001) lastNonZeroShadow = s;
            pendingShadow = s;
            // Written once the slider rests, so dragging doesn't rewrite the synced file at every step.
            shadowWrite.Stop();
            shadowWrite.Start();
            shadowToggle.IsOn = s > 0.001;
            SyncShadowControls(s);
            syncing = false;
        };
        shadowWrite.Tick += (_, _) =>
        {
            shadowWrite.Stop();
            SetLibrarySetting("libraryAppearance", "library.coverShadow", JsonValue.Create(pendingShadow));
        };
        strengthSection.Children.Add(strengthSlider);
        panel.Children.Add(strengthSection);

        directionSection.Children.Add(new TextBlock
        {
            Text = "Shadow Direction",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Secondary),
        });
        directionChoice = new MonoChoiceBar<string>(
            new[]
            {
                ("around", "All Around"),
                ("below", "Below"),
                ("belowRight", "Below Right"),
                ("belowLeft", "Below Left"),
            },
            ShadowDirection,
            p,
            dir => SetLibrarySetting("libraryAppearance", "library.coverShadowDirection", JsonValue.Create(dir)));
        directionSection.Children.Add(directionChoice.Root);
        SyncShadowControls(ShadowStrength);
        panel.Children.Add(directionSection);

        panel.Children.Add(Look.SoftDivider(p));

        var shapeSection = new StackPanel { Spacing = 8 };
        shapeSection.Children.Add(new TextBlock
        {
            Text = "Cover Shape",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Secondary),
        });
        shapeChoice = new MonoChoiceBar<string>(
            new[] { ("comic", "Comic (2:3)"), ("manga", "Manga (B6)") },
            CoverShapeName,
            p,
            shape => SetLibrarySetting("libraryAppearance", "library.coverShape", JsonValue.Create(shape), relayout: true));
        shapeSection.Children.Add(shapeChoice.Root);
        panel.Children.Add(shapeSection);

        roundedToggle = new MonoToggleRow("Rounded Corners", UseRoundedCorners, p, on =>
            SetLibrarySetting("libraryAppearance", "library.roundedCorners", JsonValue.Create(on)));
        panel.Children.Add(roundedToggle.Root);

        var footer = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        var resetBtn = ActionPillButton("Reset to Defaults", primary: false);
        resetBtn.HorizontalAlignment = HorizontalAlignment.Left;
        resetBtn.Click += (_, _) =>
        {
            syncing = true;
            shadowWrite.Stop();
            // The iPad's defaults, for every device.
            library?.SetShared("libraryAppearance", values =>
            {
                values["library.coverShadow"] = 0.35;
                values["library.coverShadowDirection"] = "around";
                values["library.coverShape"] = "comic";
                values["library.roundedCorners"] = true;
            });
            var effStrength = ShadowStrength;
            if (effStrength > 0.001) lastNonZeroShadow = effStrength;
            shadowToggle.IsOn = effStrength > 0.001;
            strengthSlider.Value = Math.Round(effStrength * 100);
            SyncShadowControls(effStrength);
            directionChoice.SetSelection(ShadowDirection);
            shapeChoice.SetSelection(CoverShapeName);
            roundedToggle.IsOn = UseRoundedCorners;
            syncing = false;
            bitmaps.Clear();
            ShowGrid(userAction: false, Array.Empty<LibraryBook>());
        };
        var doneBtn = ActionPillButton("Done", primary: true);
        doneBtn.HorizontalAlignment = HorizontalAlignment.Right;
        doneBtn.Click += (_, _) => CloseModal();
        footer.Children.Add(resetBtn);
        footer.Children.Add(doneBtn);
        panel.Children.Add(footer);

        ShowModal(panel);
    }
}
