using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace KomaReader.App;

/// <summary>
/// The library, laid out like the iPad app: a large title that scrolls away under a bar of
/// rounded controls (sidebar, menu, search), a grid of covers with the iPad's marks above
/// them, and a sidebar that slides in over the grid. Double-click or Enter opens a book in its
/// own window; right-click for more. Ctrl+F searches, Ctrl+mouse wheel or Ctrl +/- resizes
/// the covers.
/// </summary>
public sealed class LibraryWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    Library? library;
    Palette palette = new(false);

    readonly Grid root = new();
    // Where the grid or the setup screen goes.
    readonly Grid body = new();
    readonly GridView grid = new()
    {
        SelectionMode = ListViewSelectionMode.Extended,
        IsItemClickEnabled = false,
        Padding = new Thickness(24, 0, 24, 24),
    };
    readonly StackPanel headerPanel = new() { Margin = new Thickness(8, 104, 0, 12) };
    readonly TextBlock header = new() { FontSize = 34, FontWeight = Microsoft.UI.Text.FontWeights.Bold, FontFamily = Look.DisplayFont };
    readonly TextBlock status = new() { FontSize = 14, Margin = new Thickness(2, 2, 0, 0) };

    // The bar over the top of the grid.
    readonly Grid topBar = new() { VerticalAlignment = VerticalAlignment.Top, Height = 84 };
    readonly Border barBackdrop = new() { Opacity = 0, IsHitTestVisible = false };
    readonly Rectangle barLine = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0 };
    readonly Border topFade = new() { VerticalAlignment = VerticalAlignment.Top, Height = 96, IsHitTestVisible = false };
    readonly Border dragArea = new() { Background = new SolidColorBrush(Colors.Transparent) };
    readonly TextBlock compactTitle = new()
    {
        FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false, Margin = new Thickness(0, 12, 0, 0),
    };
    Border leftPill = null!, menuPill = null!, searchPill = null!;
    readonly TextBox search = new()
    {
        PlaceholderText = "Search books", BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
        VerticalAlignment = VerticalAlignment.Center, FontSize = 15, Padding = new Thickness(4, 6, 4, 6), MinHeight = 0,
    };

    // The sidebar, over the grid.
    readonly Border sidebar = new() { Width = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 10, 0, 10), CornerRadius = new CornerRadius(18), Visibility = Visibility.Collapsed };
    readonly Border dimmer = new() { Background = new SolidColorBrush(Colors.Transparent), Visibility = Visibility.Collapsed };
    readonly StackPanel sidebarRows = new() { Spacing = 2 };
    string section = "all";

    const double BaseWidth = 150;

    static readonly (string Tag, string Label, string Glyph)[] Sections =
    [
        ("continue", "Continue Reading", "\uE768"), ("all", "All Books", "\uE8F1"), ("unread", "Unread", "\uE7C3"),
        ("read", "Read", "\uE73E"), ("favorites", "Favorites", "\uEB51"),
    ];

    public LibraryWindow()
    {
        Title = "Koma Reader";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 1000));
        Content = root;

        grid.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel Width="150" Margin="8,4,8,10" Spacing="5">
                <Grid Height="16">
                  <StackPanel Orientation="Horizontal" Spacing="6" Margin="8,0,0,0" VerticalAlignment="Center">
                    <ContentControl IsTabStop="False"/>
                    <ContentControl IsTabStop="False"/>
                    <ContentControl IsTabStop="False"/>
                  </StackPanel>
                  <TextBlock HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,8,0" FontSize="13" FontWeight="SemiBold"/>
                  <Border HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="0,0,8,-5" CornerRadius="6,6,0,0" Width="34" Height="22">
                    <ContentControl IsTabStop="False" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,2,0,0"/>
                  </Border>
                </Grid>
                <Grid>
                  <Border/>
                  <Border>
                    <Grid>
                      <TextBlock Margin="10" TextWrapping="Wrap" VerticalAlignment="Center" HorizontalAlignment="Center" TextAlignment="Center" FontSize="13"/>
                      <Image Stretch="UniformToFill" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Grid>
                  </Border>
                </Grid>
                <TextBlock TextTrimming="CharacterEllipsis" MaxLines="2" TextWrapping="Wrap" FontSize="14" LineHeight="19" Margin="0,3,0,0"/>
              </StackPanel>
            </DataTemplate>
            """);
        grid.ContainerContentChanging += FillCell;
        grid.Header = headerPanel;
        headerPanel.Children.Add(header);
        headerPanel.Children.Add(status);
        // Open on the second click's release: opening on the press let the release bring the
        // library back in front of the new reader window.
        grid.DoubleTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not LibraryBook book) return;
            pendingOpen = book;
            // In case the release never reaches the grid.
            var fallback = DispatcherQueue.CreateTimer();
            fallback.Interval = TimeSpan.FromMilliseconds(500);
            fallback.IsRepeating = false;
            fallback.Tick += (_, _) => OpenPending();
            fallback.Start();
        };
        grid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => OpenPending()), handledEventsToo: true);
        grid.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && grid.SelectedItem is LibraryBook book) { Read(book); e.Handled = true; }
        };
        grid.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not LibraryBook book) return;
            if (!grid.SelectedItems.Contains(book)) grid.SelectedItem = book;
            ContextMenu(book).ShowAt(e.OriginalSource as FrameworkElement, e.GetPosition(e.OriginalSource as UIElement));
            e.Handled = true;
        };
        grid.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) return;
            Zoom(e.GetCurrentPoint(grid).Properties.MouseWheelDelta > 0 ? 1.1 : 1 / 1.1);
            e.Handled = true;
        };
        grid.Loaded += (_, _) =>
        {
            if (Scroller is { } sv) sv.ViewChanging += (_, e) => UpdateBar(e.NextView.VerticalOffset);
        };
        search.TextChanged += (_, _) => ShowGrid();

        BuildTopBar();
        BuildSidebar();
        body.Children.Add(grid);
        root.Children.Add(body);
        root.Children.Add(topFade);
        root.Children.Add(topBar);
        root.Children.Add(dimmer);
        root.Children.Add(sidebar);
        Look.UseOwnTitleBar(this, dragArea);

        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => search.Focus(FocusState.Keyboard)));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)187, VirtualKeyModifiers.Control, () => Zoom(1.1)));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)189, VirtualKeyModifiers.Control, () => Zoom(1 / 1.1)));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = library?.ReloadAsync()));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleSidebar));

        root.ActualThemeChanged += (_, _) => ApplyTheme();
        root.Loaded += (_, _) =>
        {
            ApplyTheme();
            Log.Info($"Display scale {root.XamlRoot?.RasterizationScale:0.##}");
        };
        root.SizeChanged += (_, _) => UpdatePassThrough();
        topBar.SizeChanged += (_, _) => UpdatePassThrough();
        Closed += (_, _) => library?.Dispose();
        _ = StartAsync();
    }

    static KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { action(); e.Handled = true; };
        return accelerator;
    }

    // MARK: Look

    void BuildTopBar()
    {
        topBar.Children.Add(barBackdrop);
        topBar.Children.Add(barLine);
        topBar.Children.Add(dragArea);
        topBar.Children.Add(compactTitle);

        var row = new Grid { Margin = new Thickness(16, 14, 16, 0), VerticalAlignment = VerticalAlignment.Top, Height = 52 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Room for Windows' minimize, maximize and close buttons.
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });

        var sidebarButton = Look.IconButton(Look.SidebarIcon(22, palette.Text), "Sidebar (Ctrl+Shift+S)", palette);
        sidebarButton.Click += (_, _) => ToggleSidebar();
        leftPill = Look.Pill(sidebarButton, palette, glass: true);
        row.Children.Add(leftPill);

        var more = Look.IconButton(Look.Glyph("\uE712"), "More", palette);
        more.Click += (_, _) => MoreMenu().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        menuPill = Look.Pill(more, palette, glass: true);
        menuPill.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(menuPill, 2);
        row.Children.Add(menuPill);

        var searchRow = new Grid { Width = 300 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition());
        var lens = Look.Glyph("\uE721", 16);
        lens.Margin = new Thickness(10, 0, 4, 0);
        lens.VerticalAlignment = VerticalAlignment.Center;
        searchRow.Children.Add(lens);
        Grid.SetColumn(search, 1);
        searchRow.Children.Add(search);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            search.Resources[key] = new SolidColorBrush(Colors.Transparent);
        searchPill = Look.Pill(searchRow, palette, glass: true);
        Grid.SetColumn(searchPill, 3);
        row.Children.Add(searchPill);
        topBar.Children.Add(row);
    }

    void UpdatePassThrough() => Look.PassThrough(this, new[] { leftPill, menuPill, searchPill });

    /// <summary>The large title scrolls away; once it's gone the bar turns solid and shows a small title, like the iPad.</summary>
    void UpdateBar(double offset)
    {
        var t = Math.Clamp((offset - 40) / 40, 0, 1);
        barBackdrop.Opacity = t;
        barLine.Opacity = t;
        compactTitle.Opacity = t;
        topFade.Opacity = 1 - t;
    }

    void ApplyTheme()
    {
        palette = Palette.For(root);
        var p = palette;
        root.Background = Look.Brush(p.Background);
        grid.Background = Look.Brush(Colors.Transparent);
        header.Foreground = Look.Brush(p.Text);
        // Selection in black and white, not the Windows accent colour.
        foreach (var key in new[] { "GridViewItemBackgroundSelected", "GridViewItemBackgroundSelectedPointerOver", "GridViewItemBackgroundSelectedPressed" })
            grid.Resources[key] = Look.Brush(p.Selected);
        foreach (var key in new[] { "GridViewItemBackgroundPointerOver", "GridViewItemBackgroundPressed" })
            grid.Resources[key] = Look.Brush(p.Hover);
        foreach (var key in new[] { "GridViewItemSelectedBorderBrush", "GridViewItemSelectedPointerOverBorderBrush", "GridViewItemSelectedPressedBorderBrush",
                     "GridViewItemFocusBorderBrush", "SystemControlHighlightAccentBrush", "SystemControlHighlightListAccentLowBrush",
                     "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush" })
            grid.Resources[key] = Look.Brush(p.Text);
        status.Foreground = Look.Brush(p.Secondary);
        compactTitle.Foreground = Look.Brush(p.Text);
        barLine.Fill = Look.Brush(p.Divider);
        barBackdrop.Background = new AcrylicBrush { TintColor = p.Background, TintOpacity = 0.6, TintLuminosityOpacity = 0.9, FallbackColor = p.Background };
        // The page fades out under the controls instead of stopping at a hard edge.
        var fade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        fade.GradientStops.Add(new GradientStop { Color = p.Background, Offset = 0 });
        fade.GradientStops.Add(new GradientStop { Color = p.Background, Offset = 0.45 });
        fade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, p.Background.R, p.Background.G, p.Background.B), Offset = 1 });
        topFade.Background = fade;
        foreach (var pill in new[] { leftPill, menuPill, searchPill })
        {
            Look.Paint(pill, p, glass: true);
            foreach (var button in Descendants<Button>(pill)) Look.StyleButton(button, p);
            foreach (var icon in Descendants<FontIcon>(pill)) icon.Foreground = Look.Brush(p.Text);
            foreach (var shape in Descendants<Path>(pill)) shape.Stroke = Look.Brush(p.Text);
        }
        search.Foreground = Look.Brush(p.Text);
        search.Resources["TextControlPlaceholderForeground"] = Look.Brush(p.Secondary);
        search.Resources["TextControlPlaceholderForegroundPointerOver"] = Look.Brush(p.Secondary);
        search.Resources["TextControlPlaceholderForegroundFocused"] = Look.Brush(p.Secondary);
        sidebar.Background = Look.Brush(p.SidebarFill);
        sidebar.BorderBrush = Look.Brush(p.PillBorder);
        sidebar.BorderThickness = new Thickness(1);
        Look.PaintCaptionButtons(this, p);
        BuildSidebarRows();
        // Cells pick up the new colours.
        if (shown.Count > 0) ShowGrid(userAction: false, []);
        RedrawCells();
    }

    static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    // MARK: Sidebar

    void BuildSidebar()
    {
        var panel = new StackPanel { Padding = new Thickness(12, 64, 12, 12) };
        panel.Children.Add(sidebarRows);
        sidebar.Child = new ScrollViewer { Content = panel };
        sidebar.Shadow = new ThemeShadow();
        sidebar.Translation = new System.Numerics.Vector3(0, 0, 32);
        dimmer.Tapped += (_, _) => ToggleSidebar();
    }

    void BuildSidebarRows()
    {
        sidebarRows.Children.Clear();
        var p = palette;
        sidebarRows.Children.Add(new TextBlock
        {
            Text = "Library", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Look.Brush(p.Text),
            Margin = new Thickness(12, 0, 0, 12),
        });
        foreach (var (tag, label, glyph) in Sections) sidebarRows.Children.Add(SidebarRow(label, glyph, tag == section, () => ShowSection(tag)));
        sidebarRows.Children.Add(new Rectangle { Height = 1, Fill = Look.Brush(p.Divider), Margin = new Thickness(12, 10, 12, 10) });
        sidebarRows.Children.Add(SidebarRow("Library Folders…", "\uE8B7", false, () => { CloseSidebar(); ShowSetup(); }));
    }

    Button SidebarRow(string label, string glyph, bool selected, Action action)
    {
        var p = palette;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, Foreground = Look.Brush(p.Text) });
        content.Children.Add(new TextBlock
        {
            Text = label, FontSize = 15, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center,
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        });
        var button = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
        };
        Look.StyleButton(button, p);
        if (selected) button.Background = Look.Brush(p.Selected);
        button.Click += (_, _) => action();
        return button;
    }

    void ShowSection(string tag)
    {
        section = tag;
        CloseSidebar();
        BuildSidebarRows();
        ShowGrid();
    }

    void ToggleSidebar()
    {
        if (sidebar.Visibility == Visibility.Visible) { CloseSidebar(); return; }
        sidebar.Visibility = Visibility.Visible;
        dimmer.Visibility = Visibility.Visible;
        var slide = new TranslateTransform { X = -300 };
        sidebar.RenderTransform = slide;
        var animation = new DoubleAnimation
        {
            From = -300, To = 0, Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, slide);
        Storyboard.SetTargetProperty(animation, "X");
        var story = new Storyboard();
        story.Children.Add(animation);
        story.Begin();
    }

    void CloseSidebar()
    {
        sidebar.Visibility = Visibility.Collapsed;
        dimmer.Visibility = Visibility.Collapsed;
    }

    MenuFlyout MoreMenu()
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action action, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Larger Covers", "\uE8A3", () => Zoom(1.1), "Ctrl++");
        Add("Smaller Covers", "\uE71F", () => Zoom(1 / 1.1), "Ctrl+-");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Reload Library", "\uE72C", () => _ = library?.ReloadAsync(), "F5");
        Add("Library Folders…", "\uE8B7", ShowSetup);
        return menu;
    }

    // MARK: Setup

    async Task StartAsync()
    {
        settings.DataRoot ??= DataRootLocator.DefaultICloudDrive() is { } drive ? DataRootLocator.Candidates(drive).FirstOrDefault() : null;
        if (settings.DataRoot is null || settings.LibraryFolder is null || !Directory.Exists(settings.LibraryFolder))
        {
            ShowSetup();
            return;
        }
        settings.Save();
        await OpenLibraryAsync();
    }

    async Task OpenLibraryAsync()
    {
        library?.Dispose();
        status.Text = "Loading your library…";
        try
        {
            library = await Task.Run(() => Library.Open(settings, DispatcherQueue));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            status.Text = $"Could not open the library: {e.Message}";
            return;
        }
        covers = new CoverCache(library);
        covers.Ready += id => DispatcherQueue.TryEnqueue(() => RefreshCover(id));
        covers.Outdated += id => DispatcherQueue.TryEnqueue(() => RefreshCover(id));
        library.Changed += (structural, changed) => ShowGrid(userAction: false, changed);
        await library.ReloadAsync();
        OpenFromCommandLine();
    }

    /// <summary>Opens a book named on the command line (a comic double-clicked in File Explorer).</summary>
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
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(40, 104, 40, 40), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = "Set up your library", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Koma Reader shares reading progress, covers, tags and settings with your iPad and iPhone through "
                + "iCloud for Windows. Pick the folder that holds your comics, and check the app's data folder in iCloud Drive.",
        });
        var dataLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        var folderLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        void Refresh()
        {
            dataLabel.Text = settings.DataRoot ?? "Not found. Is iCloud for Windows installed, with iCloud Drive on?";
            folderLabel.Text = settings.LibraryFolder ?? "Not picked yet";
        }
        Refresh();
        var start = new Button { Content = "Open Library", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        start.IsEnabled = settings.DataRoot is not null && settings.LibraryFolder is not null;

        var pickFolder = new Button { Content = "Choose Comics Folder…" };
        pickFolder.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is not { } path) return;
            settings.LibraryFolder = path;
            settings.LibraryFolderName = null;
            settings.LibrarySourceKey = null;
            Refresh();
            start.IsEnabled = settings.DataRoot is not null;
        };
        var pickData = new Button { Content = "Choose Data Folder…" };
        pickData.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is not { } path) return;
            settings.DataRoot = path;
            settings.LibraryFolderName = null;
            Refresh();
            start.IsEnabled = settings.LibraryFolder is not null;
        };
        start.Click += async (_, _) =>
        {
            settings.Save();
            ShowGrid();
            await OpenLibraryAsync();
        };

        panel.Children.Add(new TextBlock { Text = "Comics folder", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(folderLabel);
        panel.Children.Add(pickFolder);
        panel.Children.Add(new TextBlock { Text = "Data folder (shared with the iPad app)", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(dataLabel);
        panel.Children.Add(pickData);
        panel.Children.Add(start);
        body.Children.Clear();
        body.Children.Add(new ScrollViewer { Content = panel });
    }

    async Task<string?> PickFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }

    void ShowSettings()
    {
        ShowSetup();
    }

    // MARK: Grid

    CoverCache? covers;
    List<LibraryBook> shown = [];

    void ShowGrid() => ShowGrid(userAction: true, []);

    /// <summary>
    /// Shows the books of the current section and search. When the same books show as before
    /// (another device's change, or this PC saving progress), only the changed cells are redrawn,
    /// so the grid keeps its place and nothing flickers.
    /// </summary>
    void ShowGrid(bool userAction, IReadOnlyCollection<LibraryBook> changed)
    {
        if (!body.Children.Contains(grid))
        {
            body.Children.Clear();
            body.Children.Add(grid);
        }
        if (library is null) return;
        var query = search.Text?.Trim() ?? "";
        IEnumerable<LibraryBook> books = section switch
        {
            "continue" => library.Books.Where(b => b.IsInProgress).OrderByDescending(b => b.Latest!.Value.Progress.UpdatedAt),
            "unread" => library.Books.Where(b => b.Latest is null),
            "read" => library.Books.Where(b => b.IsFinished),
            "favorites" => library.Books.Where(b => b.IsFavorite),
            _ => library.Books,
        };
        if (query.Length > 0)
        {
            var words = NaturalSortKey.Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            books = books.Where(b =>
            {
                var text = NaturalSortKey.Fold($"{b.Title} {b.File.RelativePath}");
                return words.All(text.Contains);
            });
        }
        var list = books.ToList();
        header.Text = section switch
        {
            "continue" => "Continue Reading", "unread" => "Unread", "read" => "Read", "favorites" => "Favorites", _ => "All Books",
        };
        compactTitle.Text = header.Text;
        status.Text = (list.Count == 1 ? "1 book" : $"{list.Count:N0} books")
            + (library.PendingDownloads > 0 ? $" · getting {library.PendingDownloads:N0} records from iCloud…" : "");

        if (!userAction && list.Count == shown.Count && list.Where((b, i) => !ReferenceEquals(b, shown[i])).Any() == false)
        {
            foreach (var book in changed) Refresh(book);
            return;
        }
        var offset = userAction ? 0 : Scroller?.VerticalOffset ?? 0;
        var selected = grid.SelectedItems.OfType<LibraryBook>().ToHashSet();
        shown = list;
        grid.ItemsSource = list;
        foreach (var book in list.Where(selected.Contains)) grid.SelectedItems.Add(book);
        if (offset > 0)
        {
            grid.UpdateLayout();
            Scroller?.ChangeView(null, offset, null, disableAnimation: true);
        }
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

    void Refresh(LibraryBook book)
    {
        if (grid.ContainerFromItem(book) is SelectorItem { ContentTemplateRoot: StackPanel cell }) Fill(cell, book, withCover: true);
    }

    void RefreshCover(string bookId)
    {
        bitmaps.Remove(bookId);
        var book = shown.FirstOrDefault(b => b.BookId == bookId);
        if (book is not null) Refresh(book);
    }

    // Decoded covers, newest use last, so cells scrolled back into view or redrawn after a resize
    // show their cover at once instead of loading it again.
    readonly Dictionary<string, (BitmapImage Image, long Used)> bitmaps = [];
    long uses;

    BitmapImage? Bitmap(LibraryBook book)
    {
        if (covers?.Get(book) is not { } path) return null;
        var width = (int)(BaseWidth * settings.GridScale * (root.XamlRoot?.RasterizationScale ?? 1));
        if (bitmaps.TryGetValue(book.BookId, out var entry) && entry.Image.DecodePixelWidth >= width)
        {
            bitmaps[book.BookId] = (entry.Image, ++uses);
            return entry.Image;
        }
        // IgnoreImageCache: XAML otherwise keeps showing the old picture for a remade thumbnail
        // at the same path. This class keeps its own cache of decoded covers.
        var image = new BitmapImage
        {
            CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            DecodePixelWidth = width,
            DecodePixelType = DecodePixelType.Physical,
            UriSource = new Uri(path),
        };
        bitmaps[book.BookId] = (image, ++uses);
        if (bitmaps.Count > 800)
        {
            foreach (var old in bitmaps.OrderBy(p => p.Value.Used).Take(200).Select(p => p.Key).ToList()) bitmaps.Remove(old);
        }
        return image;
    }

    void FillCell(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not LibraryBook book || args.ItemContainer.ContentTemplateRoot is not StackPanel cell) return;
        // Handling the event means XAML no longer sets the cell's DataContext, which the
        // click handlers use to find the book.
        cell.DataContext = book;
        if (args.Phase == 0)
        {
            // Text first; the cover comes in the next phase, which is skipped while the
            // scroll bar is dragged quickly, so scrolling stays smooth.
            Fill(cell, book, withCover: bitmaps.ContainsKey(book.BookId));
            args.RegisterUpdateCallback(1, FillCell);
        }
        else
        {
            Fill(cell, book, withCover: true);
        }
        args.Handled = true;
    }

    // The library's look, shared with the iPad through settings.json (Settings › Library Appearance).
    JsonValueReader Appearance => new(library?.Shared?.Values("libraryAppearance"));

    readonly record struct JsonValueReader(System.Text.Json.Nodes.JsonObject? Values)
    {
        public string? Text(string key) => Values?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        public bool? Flag(string key) => Values?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        public double? Number(string key) => Values?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    }

    /// <summary>Width over height: the iPad's Comic 2:3 or Manga B6.</summary>
    double CoverAspect => Appearance.Text("library.coverShape") == "manga" ? 128.0 / 182.0 : 2.0 / 3.0;

    double CornerRadius => Appearance.Flag("library.roundedCorners") ?? true ? 6 : 0;

    double ShadowStrength => Math.Clamp(Appearance.Number("library.coverShadow") ?? 0.35, 0, 1);

    /// <summary>A size in whole screen pixels, so covers and text sit on the pixel grid and stay sharp.</summary>
    double Snap(double value)
    {
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        return Math.Round(value * scale) / scale;
    }

    void RedrawCells()
    {
        if (grid.ItemsPanelRoot is not { } panel) return;
        foreach (var item in panel.Children)
            if (item is SelectorItem { ContentTemplateRoot: StackPanel cell } && cell.DataContext is LibraryBook book) Fill(cell, book, withCover: true);
    }

    void Fill(StackPanel cell, LibraryBook book, bool withCover)
    {
        var p = palette;
        var width = Snap(BaseWidth * settings.GridScale);
        var height = Snap(width / CoverAspect);
        cell.Width = width;
        // The row of marks above the cover, sized with the cover like the iPad's (about a ninth of its width).
        var iconSize = Math.Clamp(width * 0.095, 11, 20);
        var marks = (Grid)cell.Children[0];
        marks.Height = Math.Round(iconSize + 4);
        var slots = (StackPanel)marks.Children[0];
        slots.Margin = new Thickness(CornerRadius + 3, 0, 0, 0);
        slots.Spacing = iconSize * 0.45;
        var hasBookmarks = book.Record?.Flags?.Bookmarked == true || book.Record?.PageBookmarks?.Pages.Count > 0;
        var hasTags = book.Record?.Tags?.Value.Count > 0;
        SetMark((ContentControl)slots.Children[0], book.IsFavorite, iconSize, () => Look.Heart(iconSize, true, p.Text));
        SetMark((ContentControl)slots.Children[1], hasBookmarks, iconSize, () => Look.BookmarkIcon(iconSize, true, p.Text));
        SetMark((ContentControl)slots.Children[2], hasTags, iconSize, () => Look.TagIcon(iconSize));
        var percent = (TextBlock)marks.Children[1];
        percent.FontSize = iconSize;
        percent.Foreground = Look.Brush(p.Secondary);
        percent.Margin = new Thickness(0, 0, CornerRadius + 3, 0);
        percent.Text = book.IsInProgress ? $"{(int)(book.Fraction * 100)}%" : "";
        // Finished: a tab standing on the cover's top edge, where the percentage would be.
        var tab = (Border)marks.Children[2];
        tab.Visibility = book.IsFinished ? Visibility.Visible : Visibility.Collapsed;
        if (book.IsFinished)
        {
            tab.Width = Math.Round(iconSize * 2.6);
            tab.Height = Math.Round(iconSize * 1.75);
            tab.Margin = new Thickness(0, 0, CornerRadius + 3, -5);
            tab.Background = Look.Brush(p.ReadTabFill);
            ((ContentControl)tab.Child).Content = Look.Check(iconSize * 0.95, p.ReadTabCheck);
        }

        var art = (Grid)cell.Children[1];
        art.Width = width;
        art.Height = height;
        var shadowHost = (Border)art.Children[0];
        Shadow(shadowHost, width, height);
        var frame = (Border)art.Children[1];
        frame.CornerRadius = new CornerRadius(CornerRadius);
        frame.Background = Look.Brush(p.Placeholder);
        var inner = (Grid)frame.Child;
        var placeholder = (TextBlock)inner.Children[0];
        var image = (Image)inner.Children[1];
        placeholder.Text = book.Title;
        placeholder.Foreground = Look.Brush(p.Secondary);
        var bitmap = withCover ? Bitmap(book) : null;
        image.Source = bitmap;
        image.Width = width;
        image.Height = height;
        placeholder.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;

        var title = (TextBlock)cell.Children[2];
        title.Text = book.Title;
        title.Foreground = Look.Brush(p.Text);
        title.FontFamily = Look.Font;
        // Two lines' room for every title, so covers in a row line up.
        title.Height = title.LineHeight * 2 + 2;
        if (!Equals(ToolTipService.GetToolTip(cell), book.File.RelativePath)) ToolTipService.SetToolTip(cell, book.File.RelativePath);
    }

    static void SetMark(ContentControl slot, bool shown, double size, Func<UIElement> make)
    {
        // Each mark keeps its slot, shown or not, so a heart, bookmark or tag sits in the same place on every book.
        if (slot.Content is null || !Equals(slot.Tag, size))
        {
            slot.Content = make();
            slot.Tag = size;
        }
        slot.Opacity = shown ? 1 : 0;
    }

    /// <summary>The iPad's cover shadow ("All Around"): a soft glow a little lower than the cover, drawn by the compositor.</summary>
    void Shadow(Border host, double width, double height)
    {
        var s = ShadowStrength;
        host.Width = width;
        host.Height = height;
        if (s <= 0.001)
        {
            ElementCompositionPreview.SetElementChildVisual(host, null);
            return;
        }
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        if (ElementCompositionPreview.GetElementChildVisual(host) is not SpriteVisual sprite)
        {
            sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = compositor.CreateDropShadow();
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
        }
        sprite.Size = new System.Numerics.Vector2((float)width, (float)height);
        sprite.Brush = compositor.CreateColorBrush(palette.Background);
        var shadow = (DropShadow)sprite.Shadow;
        shadow.Color = Colors.Black;
        shadow.BlurRadius = (float)(2 * (2 + 7 * s));
        shadow.Opacity = (float)((0.12 + 0.5 * s) * (palette.Dark ? 1.4 : 1));
        shadow.Offset = new System.Numerics.Vector3(0, (float)(1 + 5 * s), 0);
    }

    void Zoom(double factor)
    {
        settings.GridScale = Math.Clamp(settings.GridScale * factor, 0.6, 2.2);
        settings.Save();
        bitmaps.Clear();
        ShowGrid();
    }

    // MARK: Actions

    LibraryBook? pendingOpen;

    void OpenPending()
    {
        if (pendingOpen is not { } book) return;
        pendingOpen = null;
        Read(book);
    }

    void Read(LibraryBook book)
    {
        // After the click that asked for it is done, so the new window stays on top.
        if (library is { } lib) DispatcherQueue.TryEnqueue(() => ReaderWindow.Show(lib, book));
    }

    MenuFlyout ContextMenu(LibraryBook book)
    {
        var menu = new MenuFlyout();
        var books = grid.SelectedItems.OfType<LibraryBook>().ToList();
        if (books.Count == 0) books = [book];
        void Add(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (books.Count == 1) Add("Read", "", () => Read(book));
        if (library is not { } lib) return menu;
        menu.Items.Add(new MenuFlyoutSeparator());
        if (books.Any(b => !b.IsFinished)) Add("Mark as Read", "", () => Each(books, lib.MarkRead));
        if (books.Any(b => b.Latest is not null)) Add("Mark as Unread", "", () => Each(books, lib.MarkUnread));
        var favorite = books.Any(b => !b.IsFavorite);
        Add(favorite ? "Favorite" : "Remove from Favorites", favorite ? "" : "", () => Each(books, b => lib.SetFavorite(b, favorite)));
        if (books.Count == 1)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Show in File Explorer", "", () =>
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{book.File.FullPath}\""));
        }
        return menu;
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
