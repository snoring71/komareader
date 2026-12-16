using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace KomaReader.App;

/// <summary>The reader's page bar, scrubber preview, menu and bookmarks.</summary>
public sealed partial class ReaderWindow
{
    static readonly SolidColorBrush White = new(Colors.White);
    static readonly SolidColorBrush Dim = new(Windows.UI.Color.FromArgb(0xC0, 0x10, 0x10, 0x10));
    // The iPad's bookmark orange.
    static readonly SolidColorBrush Orange = new(Windows.UI.Color.FromArgb(255, 0xFF, 0x95, 0x00));

    readonly Grid pageBar = new() { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(16, 8, 16, 12), Opacity = 0 };
    readonly Slider slider = new() { Minimum = 1, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock pageLabel = new() { Foreground = White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) };
    readonly Button bookmarkButton = new();
    readonly FontIcon bookmarkIcon = new() { Glyph = "\uE8A4", FontSize = 16 };
    readonly DispatcherTimer hideBar = new() { Interval = TimeSpan.FromSeconds(2.5) };
    bool updatingSlider;

    // The page under the pointer while it is over the slider.
    readonly Canvas previewLayer = new() { IsHitTestVisible = false };
    readonly Border preview = new()
    {
        Background = Dim, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Visibility = Visibility.Collapsed,
    };
    readonly Image previewImage = new() { Height = 180, Stretch = Stretch.Uniform };
    readonly TextBlock previewLabel = new() { Foreground = White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

    void BuildPageBar()
    {
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            slider.Resources[key] = White;
        pageBar.Background = Dim;
        pageBar.ColumnDefinitions.Add(new ColumnDefinition());
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pageLabel, 1);
        pageBar.Children.Add(slider);
        pageBar.Children.Add(pageLabel);

        bookmarkButton.Content = bookmarkIcon;
        var table = BarButton("\uE8A9", "Page table (T)", (_, _) => ShowPageTable());
        var more = BarButton("\uE712", "Reader menu", (_, _) => { });
        more.Flyout = null;
        more.Click += (_, _) => Menu().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedRight });
        StyleBarButton(bookmarkButton, "Bookmark this page (B)");
        bookmarkButton.Click += (_, _) => ToggleBookmark();
        Grid.SetColumn(bookmarkButton, 2);
        Grid.SetColumn(table, 3);
        Grid.SetColumn(more, 4);
        pageBar.Children.Add(bookmarkButton);
        pageBar.Children.Add(table);
        pageBar.Children.Add(more);
        root.Children.Add(pageBar);

        var stack = new StackPanel();
        stack.Children.Add(previewImage);
        stack.Children.Add(previewLabel);
        preview.Child = stack;
        previewLayer.Children.Add(preview);
        root.Children.Add(previewLayer);

        slider.ValueChanged += (_, e) =>
        {
            if (updatingSlider || source is null) return;
            GoTo(SpreadLayout.SpreadIndex(SliderPage(e.NewValue), spreads));
        };
        slider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => _ = PreviewAsync(e.GetCurrentPoint(slider).Position.X)), true);
        slider.PointerExited += (_, _) => preview.Visibility = Visibility.Collapsed;
        hideBar.Tick += (_, _) =>
        {
            hideBar.Stop();
            if (pageBar.FocusState != FocusState.Unfocused) return;
            pageBar.Opacity = 0;
            preview.Visibility = Visibility.Collapsed;
        };
    }

    Button BarButton(string glyph, string tip, RoutedEventHandler click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 } };
        StyleBarButton(button, tip);
        button.Click += click;
        return button;
    }

    static void StyleBarButton(Button button, string tip)
    {
        button.Background = new SolidColorBrush(Colors.Transparent);
        button.BorderThickness = new Thickness(0);
        button.Foreground = White;
        button.Margin = new Thickness(4, 0, 0, 0);
        button.IsTabStop = false;
        ToolTipService.SetToolTip(button, tip);
    }

    /// <summary>The image a slider value stands for (the slider runs right to left in right-to-left books).</summary>
    int SliderPage(double value)
    {
        var count = source?.PageCount ?? 1;
        var page = (int)Math.Round(value) - 1;
        return Math.Clamp(rightToLeft ? count - 1 - page : page, 0, count - 1);
    }

    async Task PreviewAsync(double x)
    {
        if (source is null || slider.ActualWidth <= 0) return;
        ShowBar();
        // The thumb's travel is the slider's width less about one thumb.
        const double thumb = 20;
        var fraction = Math.Clamp((x - thumb / 2) / Math.Max(1, slider.ActualWidth - thumb), 0, 1);
        var value = slider.Minimum + fraction * (slider.Maximum - slider.Minimum);
        var page = SliderPage(value);
        previewLabel.Text = $"{page + 1}";
        preview.Visibility = Visibility.Visible;
        var origin = slider.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(x, 0));
        preview.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Max(preview.DesiredSize.Width, 80);
        Canvas.SetLeft(preview, Math.Clamp(origin.X - width / 2, 4, Math.Max(4, root.ActualWidth - width - 4)));
        Canvas.SetTop(preview, Math.Max(4, origin.Y - 240));
        var image = await ThumbAsync(page);
        if (previewLabel.Text == $"{page + 1}") previewImage.Source = image;
    }

    // Small page images for the scrubber and the page table, kept for the most recent pages.
    readonly Dictionary<int, BitmapImage> thumbs = [];
    readonly LinkedList<int> thumbOrder = [];

    async Task<BitmapImage?> ThumbAsync(int page)
    {
        if (thumbs.TryGetValue(page, out var cached)) return cached;
        var bytes = source is null ? null : await source.PageAsync(page);
        if (bytes is null || thumbs.ContainsKey(page)) return thumbs.GetValueOrDefault(page);
        var image = new BitmapImage { DecodePixelHeight = 240, DecodePixelType = DecodePixelType.Logical };
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        try { await image.SetSourceAsync(stream); }
        catch (Exception) { return null; }
        thumbs[page] = image;
        thumbOrder.AddLast(page);
        while (thumbOrder.Count > 400)
        {
            thumbs.Remove(thumbOrder.First!.Value);
            thumbOrder.RemoveFirst();
        }
        return image;
    }

    void UpdateBar()
    {
        if (source is null || spreads.Count == 0) return;
        var first = spreads[current].Min(p => p.Page);
        var last = spreads[current].Max(p => p.Page);
        updatingSlider = true;
        slider.Value = rightToLeft ? source.PageCount - first : first + 1;
        updatingSlider = false;
        pageLabel.Text = first == last ? $"{first + 1} of {source.PageCount}" : $"{first + 1}–{last + 1} of {source.PageCount}";
        var marked = Bookmarks.Contains(CurrentPage);
        bookmarkIcon.Glyph = marked ? "\uE8A3" : "\uE8A4";
        bookmarkIcon.Foreground = marked ? Orange : White;
        ToolTipService.SetToolTip(bookmarkButton, marked ? "Remove bookmark (B)" : "Bookmark this page (B)");
    }

    void ShowBar()
    {
        pageBar.Opacity = 1;
        hideBar.Stop();
        hideBar.Start();
    }

    /// <summary>True for the page bar, panels and other controls, where a click is not a page turn.</summary>
    bool IsInChrome(DependencyObject d)
    {
        for (var node = d; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node == pageBar || node == handOffBar || node == endPanel || node == pageTablePanel || node == cropPanel) return true;
        return false;
    }

    // MARK: Bookmarks

    List<int> Bookmarks => book.Record?.PageBookmarks?.Pages ?? [];

    void ToggleBookmark()
    {
        if (source is null || spreads.Count == 0) return;
        var pages = Bookmarks.ToList();
        var page = CurrentPage;
        if (!pages.Remove(page)) pages.Add(page);
        Save(() => library.SetPageBookmarks(book, pages));
        UpdateBar();
    }

    /// <summary>Saves a change to the record; iCloud may briefly hold the file.</summary>
    void Save(Action change)
    {
        try { change(); }
        catch (IOException e) { Log.Error("Saving the book's record", e); }
    }

    // MARK: Menu

    MenuFlyout Menu()
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, string? glyph, Action action, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            item.Click += (_, _) => action();
            return item;
        }
        MenuFlyoutSubItem Choices(string text, string glyph, string group, (string Label, string Value)[] choices, string now, Action<string> pick)
        {
            var sub = new MenuFlyoutSubItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            foreach (var (label, value) in choices)
            {
                var item = new RadioMenuFlyoutItem { Text = label, GroupName = group, IsChecked = value == now };
                item.Click += (_, _) => pick(value);
                sub.Items.Add(item);
            }
            return sub;
        }

        menu.Items.Add(Choices("Fit", "\uE9A6", "fit", [("Fit to Screen", "screen"), ("Fit Width", "width"), ("Fit Height", "height")],
            Fit, v => SetOption(o => o.Fit = v)));
        menu.Items.Add(Choices("Layout", "\uE8A1", "layout", [("Single Page", "single"), ("Two Pages", "double")],
            LayoutNow, v => SetOption(o => { o.PortraitLayout = v; o.LandscapeLayout = v; })));
        menu.Items.Add(Choices("Reading Direction", "\uE8AB", "direction", [("Left to Right", "ltr"), ("Right to Left", "rtl")],
            Direction, v => SetOption(o => o.Direction = v)));
        menu.Items.Add(Choices("Background", "\uE790", "background",
            [("Black", "black"), ("Gray", "gray"), ("White", "white"), ("Page Edge Colour", "dynamic")],
            Background, v =>
            {
                // The edge colours are measured as pages load.
                if (v == "dynamic") cache.Clear();
                SetOption(o => o.Background = v);
            }));
        var shadowNow = BindingShadow switch { <= 0 => "0", < 0.5 => "0.33", < 0.85 => "0.66", _ => "1" };
        menu.Items.Add(Choices("Binding Shadow", "\uE7B3", "shadow", [("Off", "0"), ("Light", "0.33"), ("Medium", "0.66"), ("Strong", "1")],
            shadowNow, v => SetOption(o => o.BindingShadow = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))));
        var split = new ToggleMenuFlyoutItem { Text = "Split Double Pages", IsChecked = SplitDoublePages };
        split.Click += (_, _) => SetOption(o => o.SplitDoublePages = split.IsChecked);
        menu.Items.Add(split);
        menu.Items.Add(Item("Crop Margins…", "\uE7A8", ShowCrop));
        menu.Items.Add(new MenuFlyoutSeparator());

        var marked = Bookmarks.Contains(CurrentPage);
        menu.Items.Add(Item(marked ? "Remove Page Bookmark" : "Bookmark This Page", marked ? "\uE8A3" : "\uE8A4", ToggleBookmark, "B"));
        if (Bookmarks.Count > 0)
        {
            var list = new MenuFlyoutSubItem { Text = "Bookmarks", Icon = new FontIcon { Glyph = "\uE8FD" } };
            foreach (var page in Bookmarks)
                list.Items.Add(Item($"Page {page + 1}", null, () => GoTo(SpreadLayout.SpreadIndex(page, spreads))));
            menu.Items.Add(list);
        }
        var bookmarked = book.Record?.Flags?.Bookmarked == true;
        menu.Items.Add(Item(bookmarked ? "Remove Book Bookmark" : "Bookmark Book", "\uE7C3",
            () => Save(() => library.SetBookmarked(book, !bookmarked))));
        menu.Items.Add(Item("Page Table…", "\uE8A9", ShowPageTable, "T"));
        menu.Items.Add(new MenuFlyoutSeparator());
        var full = AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
        menu.Items.Add(Item(full ? "Exit Full Screen" : "Full Screen", full ? "\uE73F" : "\uE740", ToggleFullScreen, "F11"));
        menu.Items.Add(Item("Close", "\uE711", Close, "Esc"));
        return menu;
    }

    void SetOption(Action<ReaderOptions> change)
    {
        Save(() => library.SetReaderOptions(book, change));
        Relayout();
    }
}
