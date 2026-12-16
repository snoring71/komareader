using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace KomaReader.App;

/// <summary>
/// The library: a sidebar (Continue Reading, All Books, Unread, Read, Favorites), a search box
/// and a grid of covers. Double-click or Enter opens a book in its own window; right-click for
/// more. Ctrl+F searches, Ctrl+mouse wheel or Ctrl +/- resizes the covers.
/// </summary>
public sealed class LibraryWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    Library? library;
    readonly NavigationView nav = new()
    {
        PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        OpenPaneLength = 240,
    };
    readonly AutoSuggestBox search = new() { PlaceholderText = "Search", QueryIcon = new SymbolIcon(Symbol.Find), Width = 220 };
    readonly GridView grid = new()
    {
        SelectionMode = ListViewSelectionMode.Extended,
        IsItemClickEnabled = false,
        Padding = new Thickness(16, 8, 16, 16),
    };
    readonly TextBlock header = new() { FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(24, 16, 0, 8) };
    readonly TextBlock status = new() { Margin = new Thickness(24, 0, 0, 8), Opacity = 0.6 };
    string section = "all";

    const double BaseWidth = 150;

    public LibraryWindow()
    {
        Title = "Koma Reader";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 1000));

        foreach (var (tag, label, glyph) in new[]
                 {
                     ("continue", "Continue Reading", ""), ("all", "All Books", ""), ("unread", "Unread", ""),
                     ("read", "Read", ""), ("favorites", "Favorites", ""),
                 })
        {
            nav.MenuItems.Add(new NavigationViewItem { Content = label, Tag = tag, Icon = new FontIcon { Glyph = glyph } });
        }
        nav.AutoSuggestBox = search;
        nav.SelectionChanged += (_, e) =>
        {
            if (e.IsSettingsSelected) { ShowSettings(); return; }
            if (e.SelectedItem is NavigationViewItem { Tag: string tag }) { section = tag; ShowGrid(); }
        };
        search.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowGrid(); };

        grid.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel Width="150" Margin="6" Spacing="6">
                <Grid Height="212" CornerRadius="4" Background="{ThemeResource ControlFillColorSecondaryBrush}">
                  <TextBlock Margin="8" TextWrapping="Wrap" VerticalAlignment="Center" HorizontalAlignment="Center" TextAlignment="Center" Opacity="0.6"/>
                  <Image Stretch="UniformToFill"/>
                  <Grid Height="4" VerticalAlignment="Bottom" Background="#55000000">
                    <Rectangle HorizontalAlignment="Left" Fill="{ThemeResource TextFillColorPrimaryBrush}"/>
                  </Grid>
                  <FontIcon Glyph="&#xEB52;" FontSize="16" Foreground="#FFFF4F8B" Margin="6" HorizontalAlignment="Right" VerticalAlignment="Top"/>
                </Grid>
                <TextBlock TextTrimming="CharacterEllipsis" MaxLines="2" TextWrapping="Wrap" FontSize="13"/>
              </StackPanel>
            </DataTemplate>
            """);
        grid.ContainerContentChanging += FillCell;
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

        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.Children.Add(header);
        Grid.SetRow(status, 1);
        page.Children.Add(status);
        Grid.SetRow(grid, 2);
        page.Children.Add(grid);
        nav.Content = page;
        Content = nav;

        var root = (FrameworkElement)Content;
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => search.Focus(FocusState.Keyboard)));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)187, VirtualKeyModifiers.Control, () => Zoom(1.1)));
        root.KeyboardAccelerators.Add(Accelerator((VirtualKey)189, VirtualKeyModifiers.Control, () => Zoom(1 / 1.1)));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = library?.ReloadAsync()));

        Closed += (_, _) => library?.Dispose();
        nav.SelectedItem = nav.MenuItems[1];
        _ = StartAsync();
    }

    static KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { action(); e.Handled = true; };
        return accelerator;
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
        var wanted = Path.GetFullPath(args[0]);
        var book = library.Books.FirstOrDefault(b => string.Equals(Path.GetFullPath(b.File.FullPath), wanted, StringComparison.OrdinalIgnoreCase));
        if (book is not null) Read(book);
    }

    void ShowSetup()
    {
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(32), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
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
        nav.Content = new ScrollViewer { Content = panel };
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

    readonly Grid page = new();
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
        if (!ReferenceEquals(nav.Content, page)) nav.Content = page;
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
        var width = (int)(BaseWidth * settings.GridScale * (Content?.XamlRoot?.RasterizationScale ?? 1));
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

    void Fill(StackPanel cell, LibraryBook book, bool withCover)
    {
        var scale = settings.GridScale;
        cell.Width = BaseWidth * scale;
        var art = (Grid)cell.Children[0];
        art.Height = BaseWidth * scale * 1.414;
        var placeholder = (TextBlock)art.Children[0];
        var image = (Image)art.Children[1];
        var bar = (Grid)art.Children[2];
        var fill = (Microsoft.UI.Xaml.Shapes.Rectangle)bar.Children[0];
        var heart = (FontIcon)art.Children[3];
        var title = (TextBlock)cell.Children[1];

        title.Text = book.Title;
        // Two lines' room for every title, so covers in a row line up.
        title.Height = title.FontSize * 1.33 * 2 + 2;
        placeholder.Text = book.Title;
        heart.Visibility = book.IsFavorite ? Visibility.Visible : Visibility.Collapsed;
        bar.Visibility = book.IsInProgress ? Visibility.Visible : Visibility.Collapsed;
        fill.Width = BaseWidth * scale * book.Fraction;
        image.Opacity = book.IsFinished ? 0.55 : 1;
        var bitmap = withCover ? Bitmap(book) : null;
        image.Source = bitmap;
        placeholder.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        if (!Equals(ToolTipService.GetToolTip(cell), book.File.RelativePath)) ToolTipService.SetToolTip(cell, book.File.RelativePath);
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
