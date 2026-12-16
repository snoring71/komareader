using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace KomaReader.App;

/// <summary>The reader's panels: another device's place, the end of the book, the page table and the crop.</summary>
public sealed partial class ReaderWindow
{
    readonly Border handOffBar = Card(HorizontalAlignment.Center, VerticalAlignment.Top);
    readonly TextBlock handOffText = new() { Foreground = White, VerticalAlignment = VerticalAlignment.Center };
    readonly Button handOffGo = new();
    int handOffPage;

    readonly Border endPanel = Card(HorizontalAlignment.Center, VerticalAlignment.Center);
    readonly TextBlock endText = new() { Foreground = White, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Margin = new Thickness(0, 0, 0, 16) };
    readonly Button endNext = new() { Content = "Read Next Book" };
    LibraryBook? nextBook;

    readonly Grid pageTablePanel = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x12, 0x12, 0x12)) };
    readonly GridView pageGrid = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Padding = new Thickness(16) };
    readonly ToggleSwitch shiftSwitch = new() { OnContent = "Shift pairs by one", OffContent = "Shift pairs by one", Foreground = White };
    bool updatingShift;

    readonly Border cropPanel = Card(HorizontalAlignment.Right, VerticalAlignment.Center);
    readonly Slider cropTop = CropSlider("Top"), cropBottom = CropSlider("Bottom"), cropOuter = CropSlider("Outer edge"), cropInner = CropSlider("Inner edge");
    PageCrop? editingCrop;
    bool updatingCrop;

    bool PanelOpen => pageTablePanel.Visibility == Visibility.Visible;

    static Border Card(HorizontalAlignment h, VerticalAlignment v) => new()
    {
        HorizontalAlignment = h, VerticalAlignment = v, Margin = new Thickness(24), Padding = new Thickness(20, 14, 20, 14),
        CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE8, 0x1C, 0x1C, 0x1C)),
        Visibility = Visibility.Collapsed,
    };

    static Slider CropSlider(string header)
    {
        var slider = new Slider { Header = new TextBlock { Text = header, Foreground = White }, Minimum = 0, Maximum = 30, StepFrequency = 0.25, Width = 240 };
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            slider.Resources[key] = White;
        return slider;
    }

    static Button Plain(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
        button.Click += click;
        return button;
    }

    void BuildOverlays()
    {
        // Another device's place.
        var handOff = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        handOff.Children.Add(handOffText);
        handOffGo.Click += (_, _) => { handOffBar.Visibility = Visibility.Collapsed; GoTo(SpreadLayout.SpreadIndex(handOffPage, spreads)); };
        handOff.Children.Add(handOffGo);
        handOff.Children.Add(Plain("Stay Here", (_, _) => handOffBar.Visibility = Visibility.Collapsed));
        handOffBar.Child = handOff;
        root.Children.Add(handOffBar);

        // The end of the book.
        var end = new StackPanel();
        end.Children.Add(new TextBlock { Text = "End of book", Foreground = White, FontSize = 20, Margin = new Thickness(0, 0, 0, 6) });
        end.Children.Add(endText);
        var endButtons = new StackPanel { Orientation = Orientation.Horizontal };
        endNext.Margin = new Thickness(0, 0, 8, 0);
        endNext.Click += (_, _) =>
        {
            if (nextBook is null) return;
            Show(library, nextBook);
            Close();
        };
        endButtons.Children.Add(endNext);
        endButtons.Children.Add(Plain("Close Book", (_, _) => Close()));
        end.Children.Add(endButtons);
        endPanel.Child = end;
        root.Children.Add(endPanel);

        BuildPageTable();
        BuildCropPanel();
    }

    // MARK: Hand-off

    /// <summary>Another device moved on since this window last saved or looked: offer to go there.</summary>
    void OfferHandOff()
    {
        if (book.Record?.LatestProgress is not { } latest || latest.Device == library.DeviceId) return;
        if (latest.Progress.UpdatedAt <= handledProgress) return;
        handledProgress = latest.Progress.UpdatedAt;
        if (latest.Progress.Finished || source is null) return;
        var page = Math.Clamp(latest.Progress.Page, 0, source.PageCount - 1);
        if (spreads.Count == 0 || SpreadLayout.SpreadIndex(page, spreads) == current) return;
        handOffPage = page;
        handOffText.Text = $"{DeviceIdentity.DisplayName(latest.Device)} is on page {page + 1}.";
        handOffGo.Content = $"Go to Page {page + 1}";
        handOffBar.Visibility = Visibility.Visible;
    }

    // MARK: End of book

    void ShowEnd()
    {
        SaveProgress();
        nextBook = library.NextBook(book);
        endText.Text = nextBook is null ? "This is the last book in its folder." : $"Next: {nextBook.Title}";
        endNext.Visibility = nextBook is null ? Visibility.Collapsed : Visibility.Visible;
        endPanel.Visibility = Visibility.Visible;
    }

    void HideEnd() => endPanel.Visibility = Visibility.Collapsed;

    // MARK: Page table

    void BuildPageTable()
    {
        pageTablePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pageTablePanel.RowDefinitions.Add(new RowDefinition());
        var header = new Grid { Padding = new Thickness(24, 16, 24, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Pages", Foreground = White, FontSize = 22 });
        titles.Children.Add(new TextBlock
        {
            Text = "Click a page to go to it. Right-click to hide it, join it with the next page, or make it stand alone in two-page view.",
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xB0, 0xB0, 0xB0)), TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(titles);
        shiftSwitch.Margin = new Thickness(16, 0, 16, 0);
        shiftSwitch.Toggled += (_, _) =>
        {
            if (updatingShift) return;
            EditTable(t => t.Shift = shiftSwitch.IsOn);
        };
        Grid.SetColumn(shiftSwitch, 1);
        header.Children.Add(shiftSwitch);
        var done = Plain("Done", (_, _) => ClosePanels());
        done.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(done, 2);
        header.Children.Add(done);
        pageTablePanel.Children.Add(header);

        pageGrid.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel Width="132" Margin="4">
                <Grid Height="180">
                  <Image Stretch="Uniform" />
                  <TextBlock HorizontalAlignment="Left" VerticalAlignment="Bottom" Margin="4" Foreground="White" FontSize="12" />
                  <FontIcon Glyph="&#xE8A3;" FontSize="16" Foreground="#FF9500" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="4" />
                </Grid>
                <TextBlock HorizontalAlignment="Center" Foreground="White" Margin="0,4,0,0" />
              </StackPanel>
            </DataTemplate>
            """);
        pageGrid.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not int page || args.ItemContainer.ContentTemplateRoot is not StackPanel cell) return;
            cell.DataContext = page;
            FillPageCell(cell, page);
            args.Handled = true;
        };
        pageGrid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not int page) return;
            ClosePanels();
            if (hidden.Contains(page)) return;
            GoTo(SpreadLayout.SpreadIndex(page, spreads));
        };
        pageGrid.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not int page) return;
            PageMenu(page).ShowAt(e.OriginalSource as FrameworkElement, e.GetPosition(e.OriginalSource as UIElement));
            e.Handled = true;
        };
        Grid.SetRow(pageGrid, 1);
        pageTablePanel.Children.Add(pageGrid);
        root.Children.Add(pageTablePanel);
    }

    void FillPageCell(StackPanel cell, int page)
    {
        var frame = (Grid)cell.Children[0];
        var image = (Image)frame.Children[0];
        var badge = (TextBlock)frame.Children[1];
        var mark = (FontIcon)frame.Children[2];
        var label = (TextBlock)cell.Children[1];
        label.Text = $"{page + 1}";
        var notes = new List<string>();
        if (hidden.Contains(page)) notes.Add("Hidden");
        if (book.Record?.PageTable?.Joined.Contains(page) == true) notes.Add("Joined");
        if (book.Record?.PageTable?.Alone.Contains(page) == true) notes.Add("Alone");
        badge.Text = string.Join(" · ", notes);
        badge.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        mark.Visibility = Bookmarks.Contains(page) ? Visibility.Visible : Visibility.Collapsed;
        frame.Opacity = hidden.Contains(page) ? 0.35 : 1;
        image.Source = thumbs.GetValueOrDefault(page);
        if (image.Source is null) _ = LoadThumbAsync(cell, image, page);
    }

    async Task LoadThumbAsync(StackPanel cell, Image image, int page)
    {
        var thumb = await ThumbAsync(page);
        if (cell.DataContext is int still && still == page) image.Source = thumb;
    }

    MenuFlyout PageMenu(int page)
    {
        var table = book.Record?.PageTable;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action<PageTable> edit)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => EditTable(edit);
            menu.Items.Add(item);
        }
        var isHidden = table?.Hidden.Contains(page) == true;
        Add(isHidden ? "Show Page" : "Hide Page", isHidden ? "\uE7B3" : "\uED1A", t => Toggle(t.Hidden, page));
        var isJoined = table?.Joined.Contains(page) == true;
        Add(isJoined ? "Don't Join with Next Page" : "Join with Next Page", "\uE71B", t => Toggle(t.Joined, page));
        var isAlone = table?.Alone.Contains(page) == true;
        Add(isAlone ? "Pair Normally" : "Stand Alone in Two-Page View", "\uE8A0", t => Toggle(t.Alone, page));
        var marked = Bookmarks.Contains(page);
        var bookmark = new MenuFlyoutItem { Text = marked ? "Remove Bookmark" : "Bookmark Page", Icon = new FontIcon { Glyph = "\uE8A4" } };
        bookmark.Click += (_, _) =>
        {
            var pages = Bookmarks.ToList();
            if (!pages.Remove(page)) pages.Add(page);
            Save(() => library.SetPageBookmarks(book, pages));
            RefreshPageTable();
            UpdateBar();
        };
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(bookmark);
        return menu;
    }

    static void Toggle(List<int> pages, int page)
    {
        if (!pages.Remove(page)) pages.Add(page);
    }

    void EditTable(Action<PageTable> edit)
    {
        var old = book.Record?.PageTable;
        var table = new PageTable
        {
            Hidden = old?.Hidden.ToList() ?? [], Joined = old?.Joined.ToList() ?? [], Alone = old?.Alone.ToList() ?? [],
            Shift = old?.Shift ?? false, Extra = old?.Extra,
        };
        edit(table);
        Save(() => library.SetPageTable(book, table));
        Relayout();
        RefreshPageTable();
    }

    void ShowPageTable()
    {
        if (source is null) return;
        HideEnd();
        updatingShift = true;
        shiftSwitch.IsOn = book.Record?.PageTable?.Shift == true;
        updatingShift = false;
        pageGrid.ItemsSource = Enumerable.Range(0, source.PageCount).ToList();
        pageTablePanel.Visibility = Visibility.Visible;
        pageBar.Visibility = Visibility.Collapsed;
        // Start near the page on screen.
        var page = CurrentPage;
        pageGrid.Loaded += Scroll;
        void Scroll(object sender, RoutedEventArgs e)
        {
            pageGrid.Loaded -= Scroll;
            pageGrid.ScrollIntoView(page, ScrollIntoViewAlignment.Leading);
        }
        if (pageGrid.IsLoaded) pageGrid.ScrollIntoView(page, ScrollIntoViewAlignment.Leading);
        pageGrid.Focus(FocusState.Programmatic);
    }

    void RefreshPageTable()
    {
        if (!PanelOpen) return;
        if (pageGrid.ItemsPanelRoot is not { } panel) return;
        foreach (var item in panel.Children)
            if (item is GridViewItem { ContentTemplateRoot: StackPanel cell } && cell.DataContext is int page) FillPageCell(cell, page);
    }

    void ClosePanels()
    {
        pageTablePanel.Visibility = Visibility.Collapsed;
        pageGrid.ItemsSource = null;
        pageBar.Visibility = Visibility.Visible;
        root.Focus(FocusState.Programmatic);
    }

    // MARK: Crop

    void BuildCropPanel()
    {
        var panel = new StackPanel { Spacing = 4, Width = 260 };
        panel.Children.Add(new TextBlock { Text = "Crop Margins", Foreground = White, FontSize = 18 });
        panel.Children.Add(new TextBlock
        {
            Text = "Trims every page, in percent. Outer and inner edges swap on left and right pages. Click the page to see others.",
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xB0, 0xB0, 0xB0)), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
        foreach (var slider in new[] { cropTop, cropBottom, cropOuter, cropInner })
        {
            slider.ValueChanged += (_, _) => { if (!updatingCrop) PreviewCrop(); };
            panel.Children.Add(slider);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Plain("Save", (_, _) => SaveCrop()));
        buttons.Children.Add(Plain("Cancel", (_, _) => CancelCrop()));
        buttons.Children.Add(Plain("No Crop", (_, _) =>
        {
            updatingCrop = true;
            foreach (var slider in new[] { cropTop, cropBottom, cropOuter, cropInner }) slider.Value = 0;
            updatingCrop = false;
            PreviewCrop();
        }));
        panel.Children.Add(buttons);
        cropPanel.Child = panel;
        root.Children.Add(cropPanel);
    }

    void ShowCrop()
    {
        // The left page's crop, read as margins; the right page mirrors it.
        var left = Own?.Crop is { } crop && !crop.IsNone ? crop.RectFor(PageSide.Left) : PageCrop.None;
        updatingCrop = true;
        cropOuter.Value = left[0] * 100;
        cropTop.Value = left[1] * 100;
        cropInner.Value = Math.Max(0, 1 - left[0] - left[2]) * 100;
        cropBottom.Value = Math.Max(0, 1 - left[1] - left[3]) * 100;
        updatingCrop = false;
        HideEnd();
        cropPanel.Visibility = Visibility.Visible;
        PreviewCrop();
    }

    PageCrop CropFromSliders()
    {
        var outer = cropOuter.Value / 100;
        var inner = cropInner.Value / 100;
        var top = cropTop.Value / 100;
        var bottom = cropBottom.Value / 100;
        double[] left = [outer, top, Math.Max(0.05, 1 - outer - inner), Math.Max(0.05, 1 - top - bottom)];
        return new PageCrop { Left = left, Right = PageCrop.Mirror(left), Link = "mirrored" };
    }

    void PreviewCrop()
    {
        editingCrop = CropFromSliders();
        _ = ShowAsync();
    }

    void SaveCrop()
    {
        var crop = CropFromSliders();
        editingCrop = null;
        cropPanel.Visibility = Visibility.Collapsed;
        SetOption(o => o.Crop = crop.IsNone ? null : crop);
        root.Focus(FocusState.Programmatic);
    }

    void CancelCrop()
    {
        editingCrop = null;
        cropPanel.Visibility = Visibility.Collapsed;
        _ = ShowAsync();
        root.Focus(FocusState.Programmatic);
    }
}
