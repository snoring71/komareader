using System.Text.Json.Nodes;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// The library window in Light, Charcoal (Notion-inspired dark), and Black Dark modes:
/// floating frosted pill top bar above a dedicated scroll region (so the scrollbar never goes
/// behind the top controls), Continue Reading and Up Next horizontal shelves with trailing fade,
/// borderless rounded covers with hover lift + sheen, floating Resume pill, and slide-over sidebar.
/// </summary>
public sealed partial class LibraryWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    Library? library;
    Palette palette = Palette.LightPalette;

    readonly Grid root = new();
    // Covers scroll behind the translucent topBar; the vertical ScrollBar itself is inset below y=68.
    readonly Grid body = new();
    readonly GridView grid = new()
    {
        SelectionMode = ListViewSelectionMode.Extended,
        IsItemClickEnabled = false,
        Padding = new Thickness(20, 0, 20, 96),
    };

    // Scrollable header inside the virtualized GridView: large title, filter chips,
    // Continue Reading shelf, Up Next shelf, SoftDivider, and "All Books" subheading.
    readonly StackPanel headerPanel = new() { Margin = new Thickness(0, 74, 0, 8) };
    readonly TextBlock largeTitle = new()
    {
        Text = "All Books",
        FontSize = 34,
        FontWeight = FontWeights.Bold,
        FontFamily = Look.DisplayFont,
    };
    readonly TextBlock syncStatus = new()
    {
        FontSize = 13,
        FontFamily = Look.Font,
        Margin = new Thickness(0, 2, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    readonly StackPanel titleBlock = new() { Margin = new Thickness(4, 2, 4, 8) };
    readonly StackPanel filterChipsRow = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Margin = new Thickness(4, 4, 4, 8),
        Visibility = Visibility.Collapsed,
    };

    // Horizontal shelves + edge fade overlays (matching iPadOS screenshot 2).
    readonly StackPanel continueSection = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 4) };
    readonly TextBlock continueHeading = new() { Text = "Continue Reading", FontSize = 19, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Margin = new Thickness(4, 0, 4, 10) };
    readonly StackPanel continueRow = new() { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(4, 4, 48, 12) };
    ScrollViewer continueScroller = null!;
    Rectangle continueRightFade = null!, continueLeftFade = null!;

    readonly StackPanel upNextSection = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 4) };
    readonly TextBlock upNextHeading = new() { Text = "Up Next", FontSize = 19, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Margin = new Thickness(4, 0, 4, 10) };
    readonly StackPanel upNextRow = new() { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(4, 4, 48, 12) };
    ScrollViewer upNextScroller = null!;
    Rectangle upNextRightFade = null!, upNextLeftFade = null!;

    readonly StackPanel allBooksHeader = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(4, 12, 4, 6) };
    readonly Border dividerHost = new() { Margin = new Thickness(0, 0, 0, 18) };
    readonly TextBlock allBooksSubheading = new() { Text = "All Books", FontSize = 19, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont };

    // Empty state message.
    readonly StackPanel emptyState = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 8,
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock emptyTitle = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock emptySubtitle = new() { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, TextAlignment = TextAlignment.Center };

    // Top translucent bar (height 68px) that lets scrolling covers softly show through.
    readonly Grid topBar = new() { VerticalAlignment = VerticalAlignment.Top, Height = 68 };
    readonly Border barBackdrop = new() { Opacity = 0, IsHitTestVisible = false };
    readonly Rectangle barDivider = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0, IsHitTestVisible = false };
    readonly Border dragArea = new() { Background = Look.Brush(Colors.Transparent) };
    readonly TextBlock compactTitle = new()
    {
        Text = "All Books",
        FontSize = 16,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.Font,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Opacity = 0,
        IsHitTestVisible = false,
        Margin = new Thickness(0, 4, 0, 0),
    };
    Border leftPill = null!, actionsPill = null!;
    PillButton sidebarBtn = null!, statsBtn = null!, coverInfoBtn = null!, optionsBtn = null!, filterBtn = null!;
    CleanSearchPill searchPill = null!;

    // Current view & filter state. The filter is the same value the iPad's Filter panel and
    // smart lists use; a typed search adds its own rules (author:, year:, is:favorite…).
    string section = "all";
    LibraryFilter filter = new();

    const double BaseWidth = 136;

    public LibraryWindow()
    {
        Title = "Koma Reader";
        AppWindow.Resize(new SizeInt32(1500, 980));
        root.RequestedTheme = Themes.Requested(settings);
        Content = root;

        BuildGrid();
        WireBackNavigation();
        BuildTopBar();
        BuildOverlays();

        body.Children.Add(grid);
        body.Children.Add(emptyState);
        root.Children.Add(body);
        WireLetterIndex();
        root.Children.Add(topBar);
        root.Children.Add(resumePill);
        root.Children.Add(dimmer);
        root.Children.Add(sidebar);
        root.Children.Add(modalBackdrop);
        root.Children.Add(modalCard);

        Look.UseOwnTitleBar(this, dragArea);

        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => searchPill.Focus()));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)187, VirtualKeyModifiers.Control, () => Zoom(1.1)));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)189, VirtualKeyModifiers.Control, () => Zoom(1 / 1.1)));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = RefreshLibraryAsync()));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)188, VirtualKeyModifiers.Control, ShowSettings));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleSidebar));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (Fade.IsShown(modalCard)) CloseModal();
            else if (sidebarOpen) CloseSidebar();
        }));

        Look.ThemeChanged += OnThemePreferenceChanged;
        root.ActualThemeChanged += (_, _) => ApplyTheme();
        root.Loaded += (_, _) =>
        {
            ApplyTheme();
            InsetVerticalScrollBar();
            UpdatePassThrough();
            Log.Info($"Display scale {root.XamlRoot?.RasterizationScale:0.##}");
        };
        root.SizeChanged += (_, _) =>
        {
            UpdatePassThrough();
            UpdateShelfFades();
        };
        topBar.SizeChanged += (_, _) => UpdatePassThrough();
        Closed += (_, _) =>
        {
            Look.ThemeChanged -= OnThemePreferenceChanged;
            searchSoon.Stop();
            library?.Dispose();
        };
        _ = StartAsync();
    }

    void OnThemePreferenceChanged()
    {
        root.RequestedTheme = Themes.Requested(settings);
        ApplyTheme();
    }

    static KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { action(); e.Handled = true; };
        return accelerator;
    }

    // MARK: Grid & Horizontal Shelves with Edge Fade

    (ScrollViewer Scroller, Rectangle LeftFade, Rectangle RightFade) BuildShelfHost(StackPanel sectionHost, TextBlock heading, StackPanel row)
    {
        var scroller = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = row,
        };
        var leftFade = new Rectangle
        {
            Width = 36,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        var rightFade = new Rectangle
        {
            Width = 84,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        leftFade.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };
        rightFade.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };

        void Sync()
        {
            var canScroll = scroller.ScrollableWidth > 4;
            leftFade.Opacity = canScroll && scroller.HorizontalOffset > 4 ? 1 : 0;
            rightFade.Opacity = canScroll && scroller.HorizontalOffset < scroller.ScrollableWidth - 4 ? 1 : 0;
        }
        scroller.ViewChanged += (_, _) => Sync();
        scroller.SizeChanged += (_, _) => Sync();
        row.SizeChanged += (_, _) => Sync();

        var container = new Grid();
        container.Children.Add(scroller);
        container.Children.Add(leftFade);
        container.Children.Add(rightFade);

        sectionHost.Children.Add(heading);
        sectionHost.Children.Add(container);
        return (scroller, leftFade, rightFade);
    }

    void UpdateShelfFades()
    {
        void PaintFade(Rectangle left, Rectangle right, ScrollViewer sv)
        {
            var bg = palette.Background;
            var clear = Color.FromArgb(0, bg.R, bg.G, bg.B);
            var mid = Color.FromArgb(0xC8, bg.R, bg.G, bg.B);

            var rGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            rGrad.GradientStops.Add(new GradientStop { Color = clear, Offset = 0 });
            rGrad.GradientStops.Add(new GradientStop { Color = mid, Offset = 0.65 });
            rGrad.GradientStops.Add(new GradientStop { Color = bg, Offset = 1 });
            right.Fill = rGrad;

            var lGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            lGrad.GradientStops.Add(new GradientStop { Color = bg, Offset = 0 });
            lGrad.GradientStops.Add(new GradientStop { Color = clear, Offset = 1 });
            left.Fill = lGrad;

            var canScroll = sv.ScrollableWidth > 4;
            left.Opacity = canScroll && sv.HorizontalOffset > 4 ? 1 : 0;
            right.Opacity = canScroll && sv.HorizontalOffset < sv.ScrollableWidth - 4 ? 1 : 0;
        }

        PaintFade(continueLeftFade, continueRightFade, continueScroller);
        PaintFade(upNextLeftFade, upNextRightFade, upNextScroller);
    }

    void BuildGrid()
    {
        titleBlock.Children.Add(largeTitle);
        titleBlock.Children.Add(syncStatus);
        headerPanel.Children.Add(titleBlock);
        headerPanel.Children.Add(filterChipsRow);

        (continueScroller, continueLeftFade, continueRightFade) = BuildShelfHost(continueSection, continueHeading, continueRow);
        headerPanel.Children.Add(continueSection);

        (upNextScroller, upNextLeftFade, upNextRightFade) = BuildShelfHost(upNextSection, upNextHeading, upNextRow);
        headerPanel.Children.Add(upNextSection);

        allBooksHeader.Children.Add(dividerHost);
        allBooksHeader.Children.Add(allBooksSubheading);
        headerPanel.Children.Add(allBooksHeader);

        grid.Header = headerPanel;
        grid.ItemContainerStyle = Look.CleanGridItemStyle;
        grid.ItemTemplate = BookCellTemplate();
        grid.ContainerContentChanging += FillCell;

        // Open on the second click's release so Windows does not bring the library back over the reader.
        grid.DoubleTapped += (_, e) =>
        {
            if (FindBook(e.OriginalSource as DependencyObject) is not { } book) return;
            QueueOpen(book, GridContext());
        };
        grid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => OpenPending()), handledEventsToo: true);
        grid.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && grid.SelectedItem is LibraryBook book) { Read(book, GridContext()); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter && grid.SelectedItem is BookGroup group) { Navigate(group.Section); e.Handled = true; }
            else if (e.Key == VirtualKey.Back && backStack.Count > 0) { GoBack(); e.Handled = true; }
        };
        grid.Tapped += (_, e) =>
        {
            if (FindGroup(e.OriginalSource as DependencyObject) is { } group) { Navigate(group.Section); e.Handled = true; }
        };
        grid.RightTapped += (_, e) =>
        {
            if (FindGroup(e.OriginalSource as DependencyObject) is { } group)
            {
                GroupMenu(group).ShowAt(e.OriginalSource as FrameworkElement, e.GetPosition(e.OriginalSource as UIElement));
                e.Handled = true;
                return;
            }
            if (FindBook(e.OriginalSource as DependencyObject) is not { } book) return;
            if (!grid.SelectedItems.Contains(book)) grid.SelectedItem = book;
            ContextMenu(book, inGrid: true).ShowAt(e.OriginalSource as FrameworkElement, e.GetPosition(e.OriginalSource as UIElement));
            e.Handled = true;
        };
        grid.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) return;
            var point = e.GetCurrentPoint(grid);
            Zoom(point.Properties.MouseWheelDelta > 0 ? 1.1 : 1 / 1.1, point.Position);
            e.Handled = true;
        };
        grid.Loaded += (_, _) =>
        {
            if (Scroller is { } sv)
            {
                sv.ViewChanging += (_, e) => UpdateBarOnScroll(e.NextView.VerticalOffset);
                sv.Loaded += (_, _) => InsetVerticalScrollBar();
            }
            InsetVerticalScrollBar();
        };

        emptyState.Children.Add(emptyTitle);
        emptyState.Children.Add(emptySubtitle);
    }

    /// <summary>
    /// Starts the GridView's vertical scrollbar right below the 68px translucent top bar so
    /// dragging the thumb to the top never hides it under the top controls while book covers
    /// still glide behind the frosted header.
    /// </summary>
    void InsetVerticalScrollBar()
    {
        if (Scroller is not { } sv) return;
        if (FindVerticalScrollBar(sv) is { } sb)
            sb.Margin = new Thickness(0, 68, 0, 0);
    }

    static ScrollBar? FindVerticalScrollBar(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is ScrollBar sb && sb.Orientation == Orientation.Vertical) return sb;
            if (FindVerticalScrollBar(child) is { } found) return found;
        }
        return null;
    }

    static LibraryBook? FindBook(DependencyObject? node)
    {
        for (var cur = node; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is FrameworkElement fe && fe.DataContext is LibraryBook book) return book;
        }
        return null;
    }

    // MARK: Top Floating Bar

    void BuildTopBar()
    {
        topBar.Children.Add(barBackdrop);
        topBar.Children.Add(dragArea);
        topBar.Children.Add(compactTitle);
        topBar.Children.Add(barDivider);

        var row = new Grid { Margin = new Thickness(16, 12, 16, 0), VerticalAlignment = VerticalAlignment.Top, Height = 48 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Space for Windows minimize, maximize, close buttons.
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });

        // Left pill: [Sidebar | Reading Stats] — matching iPadOS screenshots.
        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        sidebarBtn = new PillButton(Look.SidebarIcon(20, palette.Text), "Sidebar (Ctrl+Shift+S)", palette, 38);
        sidebarBtn.Button.Click += (_, _) => ToggleSidebar();
        statsBtn = new PillButton(Look.StatsIcon(19, palette.Text), "Reading Stats", palette, 38);
        statsBtn.Button.Click += (_, _) => ShowStatsModal();
        leftStack.Children.Add(sidebarBtn.Button);
        leftStack.Children.Add(statsBtn.Button);
        leftPill = Look.Pill(leftStack, palette, height: 44, horizontalPadding: 5);
        row.Children.Add(leftPill);

        // Right action pill: [(i) Cover Info | ... Options | Filter] — matching iPadOS screenshots.
        var actionStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        coverInfoBtn = new PillButton(Look.InfoCircleIcon(20, palette.Text), "Show Info on Covers", palette, 38);
        coverInfoBtn.Button.Click += (_, _) => SetLibrarySetting("libraryLabels", "library.coverInfo", JsonValue.Create(!ShowCoverInfo));
        // Right-click: what Cover Info shows, as in the iPad's Cover Info menu.
        coverInfoBtn.Button.RightTapped += (_, e) =>
        {
            var menu = new MenuFlyout();
            foreach (var item in CoverInfoMenuItems()) menu.Items.Add(item);
            menu.ShowAt(coverInfoBtn.Button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
            e.Handled = true;
        };
        optionsBtn = new PillButton(Look.EllipsisIcon(20, palette.Text), "Options", palette, 38);
        optionsBtn.Button.Click += (_, _) =>
            OptionsMenu().ShowAt(optionsBtn.Button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        filterBtn = new PillButton(Look.FilterCircleIcon(20, palette.Text), "Filter", palette, 38);
        filterBtn.Button.Click += (_, _) => ShowFilterPopover(filterBtn.Button);

        actionStack.Children.Add(coverInfoBtn.Button);
        actionStack.Children.Add(optionsBtn.Button);
        actionStack.Children.Add(filterBtn.Button);
        actionsPill = Look.Pill(actionStack, palette, height: 44, horizontalPadding: 5);
        actionsPill.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(actionsPill, 2);
        row.Children.Add(actionsPill);

        // Search pill: [🔍 Search books]
        searchPill = new CleanSearchPill(palette, width: 256, height: 44);
        searchPill.TextChanged += _ => SearchChanged();
        searchSoon.Tick += (_, _) => ShowGrid();
        WireSearchSuggestions();
        Grid.SetColumn(searchPill.Pill, 3);
        row.Children.Add(searchPill.Pill);

        topBar.Children.Add(row);
    }

    void UpdatePassThrough()
    {
        // When the sidebar or a modal is open, pass the whole header drag area through (keeping
        // Windows caption buttons intact) so clicking anywhere in the header space dismisses it.
        if (Fade.IsShown(modalCard) || sidebarOpen)
        {
            Look.PassThroughDragArea(this, dragArea);
            return;
        }
        Look.PassThrough(this, new FrameworkElement[] { leftPill, actionsPill, searchPill.Pill });
    }

    void UpdateBarOnScroll(double offset)
    {
        var t = Math.Clamp((offset - 28) / 42, 0, 1);
        barBackdrop.Opacity = t;
        compactTitle.Opacity = t;
        barDivider.Opacity = t * 0.45;
    }

    // MARK: Theme

    void ApplyTheme()
    {
        palette = Palette.For(root, settings);
        var p = palette;

        root.Background = Look.Brush(p.Background);
        topBar.Background = Look.Brush(Colors.Transparent);
        barBackdrop.Background = Look.GlassBrush(
            p.BarTint,
            Color.FromArgb(0xDC, p.BarTint.R, p.BarTint.G, p.BarTint.B),
            p.Dark,
            opacity: p.Dark ? 0.56 : 0.64,
            luminosity: p.Dark ? 0.70 : 0.78);
        grid.Background = Look.Brush(Colors.Transparent);
        largeTitle.Foreground = Look.Brush(p.Text);
        syncStatus.Foreground = Look.Brush(p.Secondary);
        continueHeading.Foreground = Look.Brush(p.Text);
        upNextHeading.Foreground = Look.Brush(p.Text);
        allBooksSubheading.Foreground = Look.Brush(p.Text);
        compactTitle.Foreground = Look.Brush(p.Text);
        emptyTitle.Foreground = Look.Brush(p.Text);
        emptySubtitle.Foreground = Look.Brush(p.Secondary);
        barDivider.Fill = Look.Brush(p.Divider);
        dividerHost.Child = Look.SoftDivider(p);

        Look.PaintPill(leftPill, p);
        Look.PaintPill(actionsPill, p);
        searchPill.ApplyTheme(p);
        UpdateTopIcons();
        UpdateShelfFades();
        PaintOverlays();
        Look.PaintCaptionButtons(this, p);

        if (shown.Count > 0)
        {
            RebuildShelves(force: true);
            RefreshVisibleCells();
        }
    }

    void UpdateTopIcons()
    {
        var p = palette;
        sidebarBtn.ApplyTheme(p);
        sidebarBtn.SetIcon(Look.SidebarIcon(20, p.Text));
        statsBtn.ApplyTheme(p);
        statsBtn.SetIcon(Look.StatsIcon(19, p.Text));

        coverInfoBtn.ApplyTheme(p);
        coverInfoBtn.SetState(ShowCoverInfo);
        coverInfoBtn.SetIcon(Look.InfoCircleIcon(20, ShowCoverInfo ? p.OnAccent : p.Text, filled: ShowCoverInfo));

        optionsBtn.ApplyTheme(p);
        optionsBtn.SetIcon(Look.EllipsisIcon(20, p.Text));

        var hasFilter = HasActiveFilter;
        filterBtn.ApplyTheme(p);
        filterBtn.SetState(hasFilter);
        filterBtn.SetIcon(Look.FilterCircleIcon(20, hasFilter ? p.OnAccent : p.Text, active: hasFilter));
    }

    // MARK: Setup & Open Library

    async Task StartAsync()
    {
        settings.DataRoot ??= DataRootLocator.DefaultICloudDrive() is { } drive
            ? DataRootLocator.Candidates(drive).FirstOrDefault()
            : null;
        // All Libraries needs two libraries; with fewer, the one left opens.
        if (settings.IsAllLibraries && settings.Libraries.Count < 2) settings.LibraryFolder = settings.Libraries.FirstOrDefault()?.Folder;
        if (settings.IsAllLibraries && settings.DataRoot is not null)
        {
            settings.Save();
            await OpenLibraryAsync(await PrepareAllAsync());
            return;
        }
        var place = settings.LibraryFolder is null ? null : settings.CurrentPlace();
        string? networkError = null;
        if (place?.Network is not null)
        {
            syncStatus.Text = $"Connecting to {place.Name}…";
            syncStatus.Visibility = Visibility.Visible;
            networkError = await PrepareNetworkAsync(place);
        }
        if (settings.DataRoot is null || settings.LibraryFolder is null || (place?.Network is null && !Directory.Exists(settings.LibraryFolder)))
        {
            ShowSetup();
            return;
        }
        settings.Save();
        await OpenLibraryAsync(networkError);
    }

    /// <summary>
    /// Gets a network library ready to open: an SMB share is signed in to (so Windows can read
    /// it), a server's downloads folder is made. Returns why the share can't be reached, or null.
    /// </summary>
    static async Task<string?> PrepareNetworkAsync(LibraryPlace place)
    {
        if (place.Network is not { } network || place.Id is not { } id) return null;
        if (network.Downloads)
        {
            Directory.CreateDirectory(place.Folder);
            return null;
        }
        var error = await NetworkShare.ConnectAsync(network, Credentials.Read(id));
        if (error is not null) Log.Info($"SMB: {error}");
        return error;
    }

    /// <summary>Gets every network library shown in All Libraries ready; returns why any can't be reached.</summary>
    async Task<string?> PrepareAllAsync()
    {
        var shown = settings.Libraries.Where(l => l.Network is not null && !settings.HiddenFromAll.Contains(l.Folder, StringComparer.OrdinalIgnoreCase)).ToList();
        if (shown.Count == 0) return null;
        syncStatus.Text = "Connecting to your network libraries…";
        syncStatus.Visibility = Visibility.Visible;
        var errors = await Task.WhenAll(shown.Select(PrepareNetworkAsync));
        var found = errors.OfType<string>().ToList();
        return found.Count == 0 ? null : string.Join(" ", found);
    }

    /// <summary>F5 and Rescan: an SMB share is signed in to again first, a server is listed again.</summary>
    async Task RefreshLibraryAsync()
    {
        if (library is not { } lib) return;
        if (lib.IsAll)
        {
            var problem = await PrepareAllAsync();
            await lib.ReloadAsync();
            if (problem is not null) lib.NetworkError = problem;
            UpdateStatus();
            return;
        }
        if (lib.Network is { Downloads: false } && settings.CurrentPlace() is { } place)
        {
            lib.NetworkError = await PrepareNetworkAsync(place);
            UpdateStatus();
        }
        await lib.ReloadAsync();
    }

    async Task OpenLibraryAsync(string? networkError = null)
    {
        library?.Dispose();
        syncStatus.Text = "Loading your library…";
        syncStatus.Visibility = Visibility.Visible;
        try
        {
            library = await Task.Run(() => Library.Open(settings, DispatcherQueue));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            syncStatus.Text = $"Could not open the library: {e.Message}";
            syncStatus.Visibility = Visibility.Visible;
            return;
        }
        JapaneseReadings.Install(DispatcherQueue);
        covers = new CoverCache(library);
        covers.Ready += id => DispatcherQueue.TryEnqueue(() => RefreshCover(id));
        covers.Outdated += id => DispatcherQueue.TryEnqueue(() => RefreshCover(id));
        downloadingBooks.Clear();
        library.NetworkError = networkError;
        library.DownloadProgress += OnDownloadProgress;
        library.Changed += (structural, changed) =>
        {
            // A cover shape changed on another device: lay every cell out again.
            if (CoverShapeName != laidOutShape) { laidOutShape = CoverShapeName; shown = []; }
            ShowGrid(userAction: false, changed);
            if (structural) _ = library?.MatchNewVolumesAsync();
            if (structural && library is { } lib) JapaneseReadings.Warm(lib.Books.Select(SearchText));
        };
        await library.ReloadAsync();
        JapaneseReadings.Warm(library.Books.Select(SearchText));
        settings.CurrentPlace();
        settings.Save();
        UpdateSidebarTitle();
        OpenFromCommandLine();
        // The CI smoke test's screenshot of Settings › Theme.
        if (Environment.GetEnvironmentVariable("KOMAREADER_SHOW_THEME_SETTINGS") == "1") ShowThemeSettings(ShowSettings);
        // And of Reading Stats: a tab, and how far to scroll it ("overview,320").
        if (Environment.GetEnvironmentVariable("KOMAREADER_SHOW_STATS")?.Split(',') is { } stats)
            ShowStatsModal(stats[0], stats.Length > 1 && double.TryParse(stats[1], out var scroll) ? scroll : 0);
        _ = BackUpIfDueAsync();
    }

    void OpenFromCommandLine()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).Where(a => !a.StartsWith('-')).ToList();
        if (library is null || args.Count == 0) return;
        var wanted = System.IO.Path.GetFullPath(args[0]);
        var book = library.Books.FirstOrDefault(b => string.Equals(System.IO.Path.GetFullPath(b.File.FullPath), wanted, StringComparison.OrdinalIgnoreCase));
        if (book is not null) Read(book);
    }

    void ShowSetup()
    {
        letterIndex.Visibility = Visibility.Collapsed;
        var p = palette;
        var card = new StackPanel
        {
            Spacing = 18,
            MaxWidth = 540,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32, 32, 32, 32),
        };
        card.Children.Add(new TextBlock
        {
            Text = "Choose Your Comics Folder",
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            FontFamily = Look.DisplayFont,
            Foreground = Look.Brush(p.Text),
        });
        card.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14.5,
            LineHeight = 22,
            Foreground = Look.Brush(p.Secondary),
            Text = "Koma Reader shares reading progress, covers, tags, and settings with your iPad and iPhone through iCloud for Windows. Pick the folder that holds your comics and verify the shared data folder.",
        });

        var folderLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Foreground = Look.Brush(p.Secondary) };
        var dataLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Foreground = Look.Brush(p.Secondary) };
        void RefreshLabels()
        {
            folderLabel.Text = settings.IsAllLibraries ? "All Libraries" : settings.LibraryFolder ?? "Not picked yet";
            dataLabel.Text = settings.DataRoot ?? "Not found automatically. Pick iCloudDrive\\iCloud~com~zach~comicreader.";
        }
        RefreshLabels();

        Border FolderCard(string heading, TextBlock pathText, string buttonLabel, Func<Task> onPick)
        {
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock { Text = heading, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });
            stack.Children.Add(pathText);
            var btn = ActionPillButton(buttonLabel, primary: false);
            btn.HorizontalAlignment = HorizontalAlignment.Left;
            btn.Click += async (_, _) => await onPick();
            stack.Children.Add(btn);
            return new Border
            {
                Child = stack,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(18, 14, 18, 16),
                Background = Look.Brush(p.Hover),
                BorderBrush = Look.Brush(p.PillBorder),
                BorderThickness = new Thickness(1),
            };
        }

        var openBtn = ActionPillButton("Open Library", primary: true);
        openBtn.HorizontalAlignment = HorizontalAlignment.Left;
        openBtn.IsEnabled = settings.DataRoot is not null && settings.LibraryFolder is not null;

        card.Children.Add(FolderCard("Comics folder", folderLabel, "Choose Comics Folder…", async () =>
        {
            if (await PickFolderAsync() is not { } path) return;
            settings.LibraryFolder = path;
            settings.LibraryFolderName = null;
            settings.LibrarySourceKey = null;
            RefreshLabels();
            openBtn.IsEnabled = settings.DataRoot is not null;
        }));

        card.Children.Add(FolderCard("Shared data folder (iCloud Drive)", dataLabel, "Choose Data Folder…", async () =>
        {
            if (await PickFolderAsync() is not { } path) return;
            settings.DataRoot = path;
            settings.LibraryFolderName = null;
            RefreshLabels();
            openBtn.IsEnabled = settings.LibraryFolder is not null;
        }));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        openBtn.Click += async (_, _) =>
        {
            settings.Save();
            ShowGrid();
            await OpenLibraryAsync();
        };
        buttons.Children.Add(openBtn);
        if (library is not null)
        {
            var cancel = ActionPillButton("Cancel", primary: false);
            cancel.Click += (_, _) => ShowGrid();
            buttons.Children.Add(cancel);
        }
        card.Children.Add(buttons);

        body.Children.Clear();
        body.Children.Add(new ScrollViewer { Content = card });
        resumePill.Visibility = Visibility.Collapsed;
    }

    Button ActionPillButton(string text, bool primary)
    {
        var p = palette;
        var label = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            FontFamily = Look.Font,
            Foreground = Look.Brush(primary ? p.OnAccent : p.Text),
        };
        return new Button
        {
            Style = Look.PlainButtonStyle,
            Content = label,
            Height = 38,
            Padding = new Thickness(18, 0, 18, 0),
            CornerRadius = new CornerRadius(19),
            Background = Look.Brush(primary ? p.Accent : p.Hover),
            BorderBrush = Look.Brush(primary ? Colors.Transparent : p.PillBorder),
            BorderThickness = new Thickness(primary ? 0 : 1),
        };
    }

    async Task<string?> PickFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }

    // MARK: Grid Data & Sorting

    CoverCache? covers;
    List<object> shown = [];
    string? laidOutShape;
    bool HasActiveFilter => filter.Rules.Count > 0;

    /// <summary>Waits for a pause in the typing before searching: every search builds the whole grid again.</summary>
    readonly DispatcherTimer searchSoon = new() { Interval = TimeSpan.FromMilliseconds(150) };
    /// <summary>The search the grid shows.</summary>
    string? shownQuery;

    void SearchChanged()
    {
        searchSoon.Stop();
        var query = searchPill.Text.Trim();
        // Already showing: cleared by going to another section, or only a space was typed.
        if (query == shownQuery) return;
        // Clearing the search is one step, not typing: the library comes back at once.
        if (query.Length == 0) ShowGrid();
        else searchSoon.Start();
    }

    void ShowGrid() => ShowGrid(userAction: true, Array.Empty<LibraryBook>());

    void ShowGrid(bool userAction, IReadOnlyCollection<LibraryBook> changed)
    {
        if (!body.Children.Contains(grid))
        {
            body.Children.Clear();
            body.Children.Add(grid);
            body.Children.Add(emptyState);
            InsetVerticalScrollBar();
        }
        // A search still waiting is done now, and starts at the top like any other.
        if (searchSoon.IsEnabled) { searchSoon.Stop(); userAction = true; }
        if (library is null) return;

        var query = searchPill.Text.Trim();
        shownQuery = query;
        var smart = section.StartsWith("smart:", StringComparison.Ordinal) ? library.SmartLists.FirstOrDefault(l => l.Id == section[6..]) : null;
        IEnumerable<LibraryBook> books = section switch
        {
            "continue" => library.ContinueReading(),
            "upnext" => library.UpNext(),
            "unread" => library.Books.Where(b => b.Status == "unread"),
            "reading" => library.Books.Where(b => b.Status == "reading"),
            "read" => library.Books.Where(b => b.IsFinished),
            "favorites" => library.Books.Where(b => b.IsFavorite),
            "bookmarked" => library.Books.Where(b => b.HasBookmarks),
            var s when s.StartsWith("tag:", StringComparison.Ordinal) =>
                library.Books.Where(b => b.Tags.Any(t => string.Equals(t, s[4..], StringComparison.OrdinalIgnoreCase))),
            var s when s.StartsWith("list:", StringComparison.Ordinal) =>
                library.ReadingListBooks(s[5..]),
            _ when smart is not null => library.Books.Where(SmartMatch(smart)),
            "series" or "authors" or "publishers" => Array.Empty<LibraryBook>(),
            "folders" => library.Books.Where(b => b.FolderPath.Length == 0),
            var s when s.StartsWith("series:", StringComparison.Ordinal) || s.StartsWith("author:", StringComparison.Ordinal)
                || s.StartsWith("publisher:", StringComparison.Ordinal) || s.StartsWith("folder:", StringComparison.Ordinal) =>
                LibraryCatalog.BooksOf(library.Books, s),
            _ => library.Books,
        };

        // Series, author, publisher and folder tiles, narrowed by the search.
        var groups = GroupsFor(section);
        if (groups.Count > 0 && query.Length > 0)
        {
            var match = SearchQuery.AllWords(query);
            groups = groups.Where(g => match(g.DisplayName)).ToList();
        }

        // The Filter panel's rules and the typed search together, as on the iPad.
        var active = filter.Combined(LibraryFilter.Parse(query));
        if (!active.IsEmpty)
        {
            var now = DateTimeOffset.UtcNow;
            // Kana, katakana, romaji and kanji readings all find the same book, as on the iPad.
            var match = SearchQuery.AllWords(active.Text ?? "");
            books = books.Where(b => active.Matches(b, now, book => match(SearchText(book)), IsDownloaded)).ToList();
        }

        var preserveOrder = section is "continue" or "upnext" || section.StartsWith("list:", StringComparison.Ordinal)
            || section.StartsWith("series:", StringComparison.Ordinal)
            || smart?.Sort is not null && smart.Sort == "listOrder";
        var list = preserveOrder ? books.ToList()
            : smart?.Sort is { } smartSort ? SortBooks(books, smartSort, smart.Ascending ?? DefaultAscending(smartSort))
            : SortBooks(books, settings.SortOrder, IsAscending);
        if (smart?.Limit is int limit and > 0) list = list.Take(limit).ToList();

        var title = SectionTitle(section);
        largeTitle.Text = title;
        compactTitle.Text = title;
        UpdateStatus();

        RebuildFilterChips();
        RebuildShelves();
        UpdateResumePill();
        UpdateTopIcons();
        if (sidebarOpen) BuildSidebarRows();

        UpdateBackButton();
        var items = new List<object>(groups.Count + list.Count);
        items.AddRange(groups);
        items.AddRange(list);
        var sortedBy = smart?.Sort ?? settings.SortOrder;
        var ascending = smart?.Sort is not null ? smart.Ascending ?? DefaultAscending(sortedBy) : IsAscending;
        var groupsByName = groups.Count == 0 || GroupSortFor(section) == "title";
        UpdateLetterIndex(items, query.Length == 0 && groupsByName && (list.Count == 0 || !preserveOrder && sortedBy == "title" && ascending));

        if (items.Count == 0)
        {
            emptyTitle.Text = query.Length > 0 ? $"No results for “{query}”" : HasActiveFilter ? "No Matching Books" : section == "all" ? "No Books" : $"No Books in {title}";
            emptySubtitle.Text = query.Length > 0 || HasActiveFilter ? "Try a different search or clear your filters." : "Books matching this section appear here.";
            emptyState.Visibility = Visibility.Visible;
        }
        else
        {
            emptyState.Visibility = Visibility.Collapsed;
        }

        if (!userAction && items.Count == shown.Count && !items.Where((b, i) => !ReferenceEquals(b, shown[i])).Any())
        {
            foreach (var book in changed) Refresh(book);
            return;
        }

        var keep = keepInPlace;
        keepInPlace = null;
        var offset = userAction ? 0 : Scroller?.VerticalOffset ?? 0;
        var selected = grid.SelectedItems.OfType<LibraryBook>().ToHashSet();
        shown = items;
        grid.ItemsSource = items;
        foreach (var book in list.Where(selected.Contains)) grid.SelectedItems.Add(book);

        if (keep is { } anchor && Scroller is { } keepScroller)
        {
            PutBack(keepScroller, anchor);
        }
        else if (offset > 0)
        {
            grid.UpdateLayout();
            Scroller?.ChangeView(null, offset, null, disableAnimation: true);
        }
        else if (userAction)
        {
            UpdateBarOnScroll(0);
        }
    }

    string SectionTitle(string key) => key switch
    {
        "continue" => "Continue Reading",
        "upnext" => "Up Next",
        "unread" => "Unread",
        "reading" => "Reading",
        "read" => "Read",
        "favorites" => "Favorites",
        "bookmarked" => "Bookmarked",
        var s when s.StartsWith("tag:", StringComparison.Ordinal) => s[4..],
        var s when s.StartsWith("list:", StringComparison.Ordinal) =>
            library?.Lists?.Shown.FirstOrDefault(l => l.Id == s[5..])?.Name ?? "Reading List",
        var s when s.StartsWith("smart:", StringComparison.Ordinal) =>
            library?.Lists?.Shown.FirstOrDefault(l => l.Id == s[6..])?.Name ?? "Smart List",
        "series" => "Series",
        "authors" => "Authors",
        "publishers" => "Publishers",
        "folders" => "Folders",
        var s when s.StartsWith("series:", StringComparison.Ordinal) => s[7..],
        var s when s.StartsWith("author:", StringComparison.Ordinal) => s.Length == 7 ? "Unknown Author" : s[7..],
        var s when s.StartsWith("publisher:", StringComparison.Ordinal) => s.Length == 10 ? "Unknown Publisher" : s[10..],
        var s when s.StartsWith("folder:", StringComparison.Ordinal) => s.Contains('/') ? s[(s.LastIndexOf('/') + 1)..] : s[7..],
        _ => "All Books",
    };

    /// <summary>A to Z, oldest year first; newest date, biggest and best rated first (the iPad's defaults).</summary>
    static bool DefaultAscending(string sort) => sort is "title" or "author" or "releaseYear" or "listOrder";
    bool IsAscending => settings.SortAscending ?? DefaultAscending(settings.SortOrder);

    static List<LibraryBook> SortBooks(IEnumerable<LibraryBook> books, string sort, bool asc)
    {
        // Books with no value for the order go last either way, in title order.
        List<LibraryBook> By<T>(Func<LibraryBook, T?> key) where T : struct, IComparable<T>
        {
            var all = books.ToList();
            var with = all.Where(b => key(b) is not null);
            var ordered = asc
                ? with.OrderBy(b => key(b)!.Value).ThenBy(b => b.Title, NaturalSortKey.Comparer)
                : with.OrderByDescending(b => key(b)!.Value).ThenBy(b => b.Title, NaturalSortKey.Comparer);
            return ordered.Concat(all.Where(b => key(b) is null)).ToList();
        }
        switch (sort)
        {
            case "author":
                // By the first author's name, then series and volume; books with no author last.
                var all = books.ToList();
                var withAuthor = all.Where(b => b.Authors.Count > 0);
                var byAuthor = asc
                    ? withAuthor.OrderBy(b => b.Authors[0], NaturalSortKey.Comparer)
                    : withAuthor.OrderByDescending(b => b.Authors[0], NaturalSortKey.Comparer);
                return byAuthor.ThenBy(b => b.Series, NaturalSortKey.Comparer).ThenBy(b => VolumeNumber(b)).ThenBy(b => b.Title, NaturalSortKey.Comparer)
                    .Concat(all.Where(b => b.Authors.Count == 0)).ToList();
            case "releaseYear": return By(b => b.Year.HasValue ? b.Year.Value * 10_000 + (b.Info.Month ?? 0) * 100 + (b.Info.Day ?? 0) : (int?)null);
            case "recentlyRead": return By(b => b.LastReadAt);
            case "dateFinished": return By(b => b.FinishedAt);
            // This PC has no date a book was added; the file's date stands in for it.
            case "recentlyAdded": return By(b => b.File.Modified);
            case "fileSize": return By(b => b.File.Size);
            case "pageCount": return By(b => b.PageCount);
            case "rating": return By(b => b.Rating);
            default:
                var titled = books.ToList();
                return asc ? titled : Enumerable.Reverse(titled).ToList();
        }
    }

    static double VolumeNumber(LibraryBook book) =>
        double.TryParse(book.Number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : double.MaxValue;

    /// <summary>Everything plain search words are looked for in: titles, series, authors, publishers, folders and tags.</summary>
    static string SearchText(LibraryBook book) => string.Join(" ",
        new[] { book.Title, book.Info.Title, book.Series, book.Author, book.Publisher, book.FolderPath }.Concat(book.Tags).OfType<string>());

    bool IsDownloaded(LibraryBook book) => library?.IsDownloaded(book) ?? !CloudFiles.IsCloudOnly(book.File.FullPath);

    // MARK: Status line

    string? notice;
    DispatcherTimer? noticeTimer;
    readonly Dictionary<string, (string Title, double Fraction)> downloadingBooks = [];

    /// <summary>Shows a message under the title for a few seconds.</summary>
    void ShowNotice(string text)
    {
        notice = text;
        noticeTimer?.Stop();
        noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        noticeTimer.Tick += (_, _) => { noticeTimer?.Stop(); notice = null; UpdateStatus(); };
        noticeTimer.Start();
        UpdateStatus();
    }

    /// <summary>The line under the title: a passing message, a server that can't be reached, downloads, or iCloud still syncing.</summary>
    void UpdateStatus()
    {
        string? text = null;
        if (notice is not null) text = notice;
        else if (library?.NetworkError is { } error) text = error;
        else if (downloadingBooks.Count == 1 && downloadingBooks.Values.First() is var one) text = $"Downloading {one.Title}… {one.Fraction:P0}";
        else if (downloadingBooks.Count > 1) text = $"Downloading {downloadingBooks.Count} books…";
        else if (library is { PendingDownloads: > 0 } lib) text = $"Downloading {lib.PendingDownloads:N0} records from iCloud…";
        syncStatus.Text = text ?? "";
        syncStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnDownloadProgress(LibraryBook book, double? fraction)
    {
        if (fraction is { } f) downloadingBooks[book.BookId] = (book.Title, f);
        else downloadingBooks.Remove(book.BookId);
        UpdateStatus();
    }

    /// <summary>Whether a book is in a smart list (its saved filter).</summary>
    Func<LibraryBook, bool> SmartMatch(LibraryLists.Entry entry)
    {
        var saved = LibraryFilter.FromJson(entry.Filter);
        var now = DateTimeOffset.UtcNow;
        var match = SearchQuery.AllWords(saved.Text ?? "");
        return book => saved.Matches(book, now, b => match(SearchText(b)), IsDownloaded);
    }

    /// <summary>The ids on the shelves last drawn, so a change elsewhere doesn't rebuild them.</summary>
    string? shelvesKey;

    void RebuildShelves(bool force = false)
    {
        var showShelves = library is not null && section == "all" && string.IsNullOrWhiteSpace(searchPill.Text) && !HasActiveFilter;
        var cont = showShelves ? library!.ContinueReading().Take(12).ToList() : [];
        var next = showShelves ? library!.UpNextUnread().Take(12).ToList() : [];
        // Rebuilt only when the books on them change: their cells are refreshed in place otherwise.
        // The zoom is part of the key, so the shelves' covers follow the grid's size.
        var key = $"{settings.GridScale:0.###}|{library?.Shared?.Values("libraryAppearance")?.ToJsonString()}|{library?.Shared?.Values("libraryLabels")?.ToJsonString()}|" + string.Join(",", cont.Select(b => b.BookId)) + "|" + string.Join(",", next.Select(b => b.BookId));
        if (!force && key == shelvesKey) return;
        shelvesKey = key;
        continueRow.Children.Clear();
        upNextRow.Children.Clear();
        if (!showShelves)
        {
            continueSection.Visibility = Visibility.Collapsed;
            upNextSection.Visibility = Visibility.Collapsed;
            allBooksHeader.Visibility = Visibility.Collapsed;
            return;
        }

        continueSection.Visibility = cont.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var book in cont) continueRow.Children.Add(MakeShelfCell(book, upNext: false));

        upNextSection.Visibility = next.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var book in next) upNextRow.Children.Add(MakeShelfCell(book, upNext: true));

        allBooksHeader.Visibility = cont.Count > 0 || next.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        dividerHost.Child = Look.SoftDivider(palette);
        DispatcherQueue.TryEnqueue(UpdateShelfFades);
    }

    ScrollViewer? scroller;
    ScrollViewer? Scroller => scroller ??= FindScroller(grid);

    static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    // Library appearance and Cover Info come from the shared settings (settings.json groups
    // libraryAppearance and libraryLabels), so they are the same on every device, as on the iPad.
    JsonValueReader Appearance => new(library?.Shared?.Values("libraryAppearance"));
    JsonValueReader Labels => new(library?.Shared?.Values("libraryLabels"));

    readonly record struct JsonValueReader(JsonObject? Values)
    {
        public string? Text(string key) => Values?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        public bool? Flag(string key) => Values?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        public double? Number(string key) => Values?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    }

    string CoverShapeName => Appearance.Text("library.coverShape") ?? "comic";
    double CoverAspect => CoverShapeName == "manga" ? 128.0 / 182.0 : 2.0 / 3.0;
    bool UseRoundedCorners => Appearance.Flag("library.roundedCorners") ?? true;
    double CornerRadius => UseRoundedCorners ? 6 : 0;
    double ShadowStrength => Math.Clamp(Appearance.Number("library.coverShadow") ?? 0.35, 0, 1);
    string ShadowDirection => Appearance.Text("library.coverShadowDirection") ?? "around";

    bool ShowCoverInfo => Labels.Flag("library.coverInfo") ?? false;
    bool ShowTitles => Labels.Flag("library.showTitles.books") ?? true;
    /// <summary>The Cover Info name line: none, fileName, title, series, author or publisher.</summary>
    string CoverInfoName => Labels.Text("library.coverInfo.name") ?? "title";
    bool CoverInfoPages => Labels.Flag("library.coverInfo.pages") ?? true;
    bool CoverInfoSize => Labels.Flag("library.coverInfo.size") ?? true;
    bool CoverInfoFormat => Labels.Flag("library.coverInfo.format") ?? true;
    bool CoverInfoLocation => Labels.Flag("library.coverInfo.location") ?? false;
    bool CoverInfoRating => Labels.Flag("library.coverInfo.rating") ?? false;

    /// <summary>Changes a shared library setting (it reaches the iPad too) and redraws the covers.</summary>
    void SetLibrarySetting(string group, string key, JsonNode value, bool relayout = false)
    {
        if (library is null) return;
        library.SetShared(group, values => values[key] = value);
        if (relayout)
        {
            bitmaps.Clear();
            // Forget what's shown, so every cell is laid out again at the new size and shape.
            shown = [];
            ShowGrid(userAction: false, Array.Empty<LibraryBook>());
        }
        else
        {
            RefreshVisibleCells();
        }
        UpdateTopIcons();
    }

    double Snap(double value)
    {
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        return Math.Round(value * scale) / scale;
    }

    /// <summary>
    /// Makes the covers larger or smaller and keeps the library where it was: the cover under the
    /// pointer (Ctrl+wheel), or else the first cover at the top of the window, stays at the same
    /// height on screen. At the very top (shelves showing), the library stays at the top.
    /// </summary>
    void Zoom(double factor, Point? pointer = null)
    {
        var scale = Math.Clamp(settings.GridScale * factor, 0.65, 2.2);
        if (scale == settings.GridScale) return;
        var anchor = ZoomAnchor(pointer);
        settings.GridScale = scale;
        settings.Save();
        bitmaps.Clear();
        keepInPlace = anchor;
        // Forget what's shown, so every cell is laid out again at the new size.
        shown = [];
        ShowGrid(userAction: anchor is null && (Scroller?.VerticalOffset ?? 0) < 1, Array.Empty<LibraryBook>());
    }

    /// <summary>A cover or tile, and how far below the top of the scrolling area it sits.</summary>
    readonly record struct ScreenAnchor(object Item, double Y);

    ScreenAnchor? keepInPlace;

    ScreenAnchor? ZoomAnchor(Point? pointer)
    {
        if (Scroller is not { } sv || sv.VerticalOffset < 1 || grid.ItemsPanelRoot is not { } panel) return null;
        var viewport = sv.ViewportHeight;
        ScreenAnchor? first = null;
        var firstIndex = int.MaxValue;
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement cell || cell.Visibility != Visibility.Visible || cell.ActualHeight <= 0) continue;
            var item = grid.ItemFromContainer(cell);
            if (item is null) continue;
            var bounds = cell.TransformToVisual(grid).TransformBounds(new Rect(0, 0, cell.ActualWidth, cell.ActualHeight));
            var top = cell.TransformToVisual(sv).TransformPoint(new Point(0, 0)).Y;
            if (pointer is { } p && bounds.Contains(p)) return new ScreenAnchor(item, top);
            // The first cover that is at least half on screen.
            var middle = top + cell.ActualHeight / 2;
            if (middle < 0 || middle > viewport) continue;
            var index = grid.IndexFromContainer(cell);
            if (index >= 0 && index < firstIndex) { firstIndex = index; first = new ScreenAnchor(item, top); }
        }
        return first;
    }

    /// <summary>Scrolls so the anchor's cover is back at the height it had before the zoom.</summary>
    void PutBack(ScrollViewer sv, ScreenAnchor anchor)
    {
        grid.ScrollIntoView(anchor.Item, ScrollIntoViewAlignment.Leading);
        grid.UpdateLayout();
        if (grid.ContainerFromItem(anchor.Item) is not UIElement cell) return;
        var top = cell.TransformToVisual(sv).TransformPoint(new Point(0, 0)).Y;
        var target = Math.Clamp(sv.VerticalOffset + top - anchor.Y, 0, sv.ScrollableHeight);
        sv.ChangeView(null, target, null, disableAnimation: true);
        UpdateBarOnScroll(target);
    }

    // MARK: Actions & Context Menu

    (LibraryBook Book, ReadingContext? Context)? pendingOpen;

    /// <summary>
    /// The books in the grid as shown now, for what a book's last page offers next. The Continue
    /// Reading and Up Next shelves have none: books opened there follow their series, as on the iPad.
    /// </summary>
    ReadingContext GridContext() => new(
        section.StartsWith("list:", StringComparison.Ordinal) ? SectionTitle(section) : null,
        shown.OfType<LibraryBook>().ToList());

    void QueueOpen(LibraryBook book, ReadingContext? context = null)
    {
        pendingOpen = (book, context);
        var fallback = DispatcherQueue.CreateTimer();
        fallback.Interval = TimeSpan.FromMilliseconds(450);
        fallback.IsRepeating = false;
        fallback.Tick += (_, _) => OpenPending();
        fallback.Start();
    }

    void OpenPending()
    {
        if (pendingOpen is not { } pending) return;
        pendingOpen = null;
        Read(pending.Book, pending.Context);
    }

    void Read(LibraryBook book, ReadingContext? context = null)
    {
        if (library is { } lib) DispatcherQueue.TryEnqueue(() => ReaderWindow.Show(lib, book, context));
    }

    MenuFlyout ContextMenu(LibraryBook book, bool inUpNext = false, bool inGrid = false)
    {
        var menu = new MenuFlyout();
        var books = grid.SelectedItems.OfType<LibraryBook>().ToList();
        if (books.Count == 0 || !books.Contains(book)) books = [book];

        void Add(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (books.Count == 1)
        {
            Add("Read", "\uE736", () => Read(book, inGrid ? GridContext() : null));
            Add("Book Info", "\uE946", () => ShowBookInfoModal(book, inGrid ? GridContext() : null));
        }
        if (library is not { } lib) return menu;
        AddTopActions(menu, book, books);

        menu.Items.Add(new MenuFlyoutSeparator());
        var favorite = books.Any(b => !b.IsFavorite);
        Add(favorite ? "Favorite" : "Remove from Favorites", favorite ? "\uEB51" : "\uEA92",
            () => Each(books, b => lib.SetFavorite(b, favorite)));
        AddMarkActions(menu, book, books);

        if (books.Any(b => !b.IsFinished)) Add("Mark as Read", "\uE73E", () => Each(books, lib.MarkRead));
        if (books.Any(b => b.Latest is not null)) Add("Mark as Unread", "\uE7C3", () => Each(books, lib.MarkUnread));

        var dirSub = new MenuFlyoutSubItem { Text = "Reading Direction", Icon = new FontIcon { Glyph = "\uE8AB" } };
        var ltr = new MenuFlyoutItem { Text = "Left to Right" };
        ltr.Click += (_, _) => Each(books, b => lib.SetReaderOptions(b, o => o.Direction = "ltr"));
        var rtl = new MenuFlyoutItem { Text = "Right to Left (Manga)" };
        rtl.Click += (_, _) => Each(books, b => lib.SetReaderOptions(b, o => o.Direction = "rtl"));
        dirSub.Items.Add(ltr);
        dirSub.Items.Add(rtl);
        menu.Items.Add(dirSub);

        if (inUpNext)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            // Hides the series from Up Next until a volume of it is read again, as on the iPad.
            Add("Not Interested", "\uE8D8", () =>
            {
                lib.HideFromUpNext(book.Series);
                ShowGrid(userAction: false, Array.Empty<LibraryBook>());
            });
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CoverMenu(book, books));

        if (books.Any(lib.IsFromServer))
        {
            // A server's books: fetch them now, or free their space on this PC.
            var notHere = books.Where(b => lib.IsFromServer(b) && !lib.IsDownloaded(b) && !lib.IsDownloading(b)).ToList();
            var here = books.Where(b => lib.IsFromServer(b) && lib.IsDownloaded(b) && !ReaderWindow.IsOpen(b.BookId)).ToList();
            if (notHere.Count > 0 || here.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            if (notHere.Count > 0) Add(notHere.Count == 1 ? "Download" : $"Download {notHere.Count} Books", "\uE896", () => _ = lib.DownloadAsync(notHere));
            if (here.Count > 0) Add("Remove Download", "\uE74D", () => lib.RemoveDownloads(here));
        }

        if (books.Count == 1 && IsDownloaded(book))
        {
            Add("Show in File Explorer", "\uEC50", () =>
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{book.File.FullPath}\""));
        }
        return menu;
    }

    MenuFlyout OptionsMenu()
    {
        var menu = new MenuFlyout();

        var sortSub = new MenuFlyoutSubItem { Text = "Sort By", Icon = new FontIcon { Glyph = "\uE8CB" } };
        foreach (var (key, label) in new[]
                 {
                     ("title", "Title"), ("author", "Author"), ("releaseYear", "Release Year"), ("recentlyAdded", "Recently Added"),
                     ("recentlyRead", "Recently Read"), ("dateFinished", "Date Finished"), ("fileSize", "File Size"),
                     ("pageCount", "Page Count"), ("rating", "Rating"),
                 })
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "sort", IsChecked = settings.SortOrder == key };
            item.Click += (_, _) =>
            {
                settings.SortOrder = key;
                settings.SortAscending = null;
                settings.Save();
                ShowGrid();
            };
            sortSub.Items.Add(item);
        }
        sortSub.Items.Add(new MenuFlyoutSeparator());
        var ascItem = new RadioMenuFlyoutItem { Text = "Ascending", GroupName = "dir", IsChecked = IsAscending };
        ascItem.Click += (_, _) => { settings.SortAscending = true; settings.Save(); ShowGrid(); };
        var descItem = new RadioMenuFlyoutItem { Text = "Descending", GroupName = "dir", IsChecked = !IsAscending };
        descItem.Click += (_, _) => { settings.SortAscending = false; settings.Save(); ShowGrid(); };
        sortSub.Items.Add(ascItem);
        sortSub.Items.Add(descItem);
        // A grid of series, authors, publishers or folders has its own sort.
        menu.Items.Add(IsGroupGrid(section) || section.StartsWith("folder:", StringComparison.Ordinal) && GroupsFor(section).Count > 0 && !shown.OfType<LibraryBook>().Any()
            ? GroupSortMenu() : sortSub);

        menu.Items.Add(new MenuFlyoutSeparator());
        var larger = new MenuFlyoutItem { Text = "Larger Covers", Icon = new FontIcon { Glyph = "\uE8A3" }, KeyboardAcceleratorTextOverride = "Ctrl++" };
        larger.Click += (_, _) => Zoom(1.15);
        var smaller = new MenuFlyoutItem { Text = "Smaller Covers", Icon = new FontIcon { Glyph = "\uE71F" }, KeyboardAcceleratorTextOverride = "Ctrl+-" };
        smaller.Click += (_, _) => Zoom(1 / 1.15);
        menu.Items.Add(larger);
        menu.Items.Add(smaller);

        menu.Items.Add(new MenuFlyoutSeparator());
        var titles = new ToggleMenuFlyoutItem { Text = "Show Titles", IsChecked = ShowTitles };
        titles.Click += (_, _) => SetLibrarySetting("libraryLabels", "library.showTitles.books", JsonValue.Create(titles.IsChecked));
        menu.Items.Add(titles);

        var coverInfo = new MenuFlyoutSubItem { Text = "Cover Info", Icon = new FontIcon { Glyph = "\uE946" } };
        foreach (var item in CoverInfoMenuItems()) coverInfo.Items.Add(item);
        menu.Items.Add(coverInfo);

        var coverAppearance = new MenuFlyoutItem { Text = "Cover Appearance…", Icon = new FontIcon { Glyph = "\uE790" } };
        coverAppearance.Click += (_, _) => ShowCoverAppearanceModal();
        menu.Items.Add(coverAppearance);

        // Theme: opens Settings › Theme (Match System, or one theme, with previews).
        var themeItem = new MenuFlyoutItem { Text = "Theme…", Icon = new FontIcon { Glyph = "\uE790" } };
        themeItem.Click += (_, _) => ShowThemeSettings(null);
        menu.Items.Add(themeItem);

        menu.Items.Add(new MenuFlyoutSeparator());
        var rescan = new MenuFlyoutItem { Text = library?.Network is { Downloads: true } ? "Refresh from Server" : "Rescan Library", Icon = new FontIcon { Glyph = "\uE72C" }, KeyboardAcceleratorTextOverride = "F5" };
        rescan.Click += (_, _) => _ = RefreshLibraryAsync();
        var folders = new MenuFlyoutItem { Text = "Library Folders…", Icon = new FontIcon { Glyph = "\uE8B7" } };
        folders.Click += (_, _) => ShowSetup();
        menu.Items.Add(Item("New Reading List…", "\uE710", () => _ = NewReadingListAsync(new List<LibraryBook>())));
        menu.Items.Add(rescan);
        menu.Items.Add(folders);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Settings…", Icon = new FontIcon { Glyph = "\uE713" }, KeyboardAcceleratorTextOverride = "Ctrl+," });
        ((MenuFlyoutItem)menu.Items[^1]).Click += (_, _) => ShowSettings();

        return menu;
    }

    /// <summary>Cover Info on or off, its name line, and its fields (the iPad's CoverInfoFieldControls).</summary>
    List<MenuFlyoutItemBase> CoverInfoMenuItems()
    {
        var items = new List<MenuFlyoutItemBase>();
        var on = new ToggleMenuFlyoutItem { Text = "Show Info on Covers", IsChecked = ShowCoverInfo };
        on.Click += (_, _) => SetLibrarySetting("libraryLabels", "library.coverInfo", JsonValue.Create(on.IsChecked));
        items.Add(on);
        items.Add(new MenuFlyoutSeparator());
        var name = new MenuFlyoutSubItem { Text = "Name" };
        foreach (var (key, label) in new[] { ("none", "None"), ("fileName", "File Name"), ("title", "Title"), ("series", "Series"), ("author", "Author"), ("publisher", "Publisher") })
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "coverInfoName", IsChecked = CoverInfoName == key };
            item.Click += (_, _) => SetLibrarySetting("libraryLabels", "library.coverInfo.name", JsonValue.Create(key));
            name.Items.Add(item);
        }
        items.Add(name);
        foreach (var (key, label, value) in new[]
                 {
                     ("library.coverInfo.pages", "Pages", CoverInfoPages), ("library.coverInfo.size", "File Size", CoverInfoSize),
                     ("library.coverInfo.format", "Format", CoverInfoFormat), ("library.coverInfo.location", "Location", CoverInfoLocation),
                     ("library.coverInfo.rating", "Rating", CoverInfoRating),
                 })
        {
            var toggle = new ToggleMenuFlyoutItem { Text = label, IsChecked = value };
            toggle.Click += (_, _) => SetLibrarySetting("libraryLabels", key, JsonValue.Create(toggle.IsChecked));
            items.Add(toggle);
        }
        return items;
    }

    void Each(List<LibraryBook> books, Action<LibraryBook> action)
    {
        foreach (var b in books)
        {
            try { action(b); }
            catch (IOException) { }
        }
        ShowGrid(userAction: false, books);
    }
}
