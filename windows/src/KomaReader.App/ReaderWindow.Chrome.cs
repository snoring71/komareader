using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.InteropServices.WindowsRuntime;

namespace KomaReader.App;

/// <summary>The reader's page bar, scrubber preview, menu and bookmarks.</summary>
public sealed partial class ReaderWindow
{
    static readonly SolidColorBrush White = new(Colors.White);
    static readonly SolidColorBrush Dim = new(Windows.UI.Color.FromArgb(0xC0, 0x10, 0x10, 0x10));
    // The iPad's bookmark orange.
    static readonly SolidColorBrush Orange = new(Windows.UI.Color.FromArgb(255, 0xFF, 0x95, 0x00));

    // The controls over the page, like the iPad's: a close button, the title, a toolbar of
    // rounded buttons and a page bar at the bottom. They show while the mouse moves and fade
    // after a moment; right-click keeps them up (or hides them).
    readonly Grid chrome = new() { Opacity = 0, IsHitTestVisible = false };
    readonly Grid pageBar = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Slider slider = new() { Minimum = 1, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) };
    readonly TextBlock pageLabel = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 15, Margin = new Thickness(14, 0, 0, 0), MinWidth = 120 };
    readonly TextBlock titleText = new() { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 };
    readonly ContentControl heartSlot = new() { IsTabStop = false }, bookmarkSlot = new() { IsTabStop = false }, layoutSlot = new() { IsTabStop = false };
    readonly Ellipse backgroundDot = new() { Width = 20, Height = 20, StrokeThickness = 1 };
    readonly Border dragArea = new() { Background = new SolidColorBrush(Colors.Transparent), Height = 48, VerticalAlignment = VerticalAlignment.Top };
    readonly DispatcherTimer hideBar = new() { Interval = TimeSpan.FromSeconds(2.5) };
    readonly List<Border> pills = [];
    Border closePill = null!;
    Button bookmarkButton = null!, heartButton = null!, layoutButton = null!;
    Palette chromePalette = new(false);
    bool updatingSlider, overChrome, chromePinned;
    int openFlyouts;

    // The page under the pointer while it is over the slider.
    readonly Canvas previewLayer = new() { IsHitTestVisible = false };
    readonly Border preview = new()
    {
        Background = Dim, Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed,
    };
    readonly Image previewImage = new() { Height = 180, Stretch = Stretch.Uniform };
    readonly TextBlock previewLabel = new() { Foreground = White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

    void BuildPageBar()
    {
        var p = chromePalette = Palette.For(root);

        // Close, top left.
        var close = Look.IconButton(Look.Glyph("\uE711", 16), "Close (Esc)", p, 44);
        close.Click += (_, _) => Close();
        closePill = Pill(close, 48);
        closePill.HorizontalAlignment = HorizontalAlignment.Left;
        closePill.VerticalAlignment = VerticalAlignment.Top;
        closePill.Margin = new Thickness(16, 10, 0, 0);
        closePill.Padding = new Thickness(1);
        chrome.Children.Add(closePill);

        // The title, top centre.
        titleText.Text = book.Title;
        var title = Pill(titleText, 44);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Top;
        title.Margin = new Thickness(0, 12, 0, 0);
        title.IsHitTestVisible = false;
        chrome.Children.Add(title);

        // The toolbar under it.
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heartButton = Tool(heartSlot, "Favorite", () =>
        {
            Save(() => library.SetFavorite(book, !book.IsFavorite));
            UpdateBar();
        });
        bookmarkButton = Tool(bookmarkSlot, "Bookmark this page (B)", ToggleBookmark);
        var list = Tool(Look.Glyph("\uE8FD"), "Bookmarks", () => { });
        list.Click += (_, _) => FlyoutAt(BookmarksMenu(), list);
        var table = Tool(Look.Glyph("\uF0E2"), "Page table (T)", ShowPageTable);
        layoutButton = Tool(layoutSlot, "Single or two pages", () =>
            SetOption(o => { var next = TwoPage ? "single" : "double"; o.PortraitLayout = next; o.LandscapeLayout = next; }));
        var fit = Tool(Look.Glyph("\uE9A6"), "Fit", () => { });
        fit.Click += (_, _) => FlyoutAt(ChoiceMenu([("Fit to Screen", "screen"), ("Fit Width", "width"), ("Fit Height", "height")], Fit, v => SetOption(o => o.Fit = v)), fit);
        var crop = Tool(Look.Glyph("\uE7A8"), "Crop margins", ShowCrop);
        var direction = Tool(Look.Glyph("\uE8AB"), "Reading direction", () => { });
        direction.Click += (_, _) => FlyoutAt(ChoiceMenu([("Left to Right", "ltr"), ("Right to Left", "rtl")], Direction, v => SetOption(o => o.Direction = v)), direction);
        var background = Tool(backgroundDot, "Background", () => { });
        background.Click += (_, _) => FlyoutAt(ChoiceMenu([("Black", "black"), ("Gray", "gray"), ("White", "white"), ("Page Edge Colour", "dynamic")], Background, v =>
        {
            if (v == "dynamic") cache.Clear();
            SetOption(o => o.Background = v);
        }), background);
        var more = Tool(Look.Glyph("\uE712"), "More", () => { });
        more.Click += (_, _) => FlyoutAt(Menu(), more);
        foreach (var item in new UIElement[]
                 {
                     heartButton, bookmarkButton, list, table, Look.Separator(p), layoutButton, fit, crop, Look.Separator(p),
                     direction, Look.Separator(p), background, Look.Separator(p), more,
                 })
            tools.Children.Add(item);
        var toolbar = Pill(tools, 52);
        toolbar.HorizontalAlignment = HorizontalAlignment.Center;
        toolbar.VerticalAlignment = VerticalAlignment.Top;
        toolbar.Margin = new Thickness(0, 68, 0, 0);
        toolbar.Padding = new Thickness(8, 0, 8, 0);
        chrome.Children.Add(toolbar);

        // The page bar, bottom centre.
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageBar.ColumnDefinitions.Add(new ColumnDefinition());
        pageBar.Children.Add(pageLabel);
        Grid.SetColumn(slider, 1);
        pageBar.Children.Add(slider);
        var bottom = Pill(pageBar, 56);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;
        bottom.HorizontalAlignment = HorizontalAlignment.Stretch;
        bottom.MaxWidth = 900;
        bottom.Margin = new Thickness(80, 0, 80, 24);
        bottom.Padding = new Thickness(12, 0, 16, 0);
        chrome.Children.Add(bottom);

        chrome.Children.Add(dragArea);
        root.Children.Add(chrome);
        Look.UseOwnTitleBar(this, dragArea);
        closePill.SizeChanged += (_, _) => Look.PassThrough(this, new[] { closePill });
        root.SizeChanged += (_, _) => Look.PassThrough(this, new[] { closePill });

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
            if (overChrome || chromePinned || openFlyouts > 0) return;
            SetChrome(false);
        };
        root.ActualThemeChanged += (_, _) => PaintChrome();
        root.Loaded += (_, _) => PaintChrome();
        // Before the slider's template is applied, so its colours take.
        PaintChrome();
    }

    Border Pill(UIElement child, double height)
    {
        var pill = Look.Pill(child, chromePalette, height, glass: true);
        pill.PointerEntered += (_, _) => overChrome = true;
        pill.PointerExited += (_, _) => overChrome = false;
        pills.Add(pill);
        return pill;
    }

    Button Tool(UIElement icon, string tip, Action action)
    {
        var button = Look.IconButton(icon, tip, chromePalette, 42);
        button.Margin = new Thickness(1, 0, 1, 0);
        button.Click += (_, _) => action();
        return button;
    }

    void FlyoutAt(MenuFlyout menu, FrameworkElement anchor)
    {
        openFlyouts++;
        menu.Closed += (_, _) => { openFlyouts--; ShowBar(); };
        menu.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Bottom });
    }

    MenuFlyout ChoiceMenu((string Label, string Value)[] choices, string now, Action<string> pick)
    {
        var menu = new MenuFlyout();
        foreach (var (label, value) in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "choice", IsChecked = value == now };
            item.Click += (_, _) => pick(value);
            menu.Items.Add(item);
        }
        return menu;
    }

    MenuFlyout BookmarksMenu()
    {
        var menu = new MenuFlyout();
        if (Bookmarks.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No bookmarks yet. Press B to add one.", IsEnabled = false });
        foreach (var page in Bookmarks)
        {
            var item = new MenuFlyoutItem { Text = $"Page {page + 1}" };
            item.Click += (_, _) => GoTo(SpreadLayout.SpreadIndex(page, spreads));
            menu.Items.Add(item);
        }
        var bookmarked = book.Record?.Flags?.Bookmarked == true;
        menu.Items.Add(new MenuFlyoutSeparator());
        var whole = new MenuFlyoutItem { Text = bookmarked ? "Remove Book Bookmark" : "Bookmark Book" };
        whole.Click += (_, _) => Save(() => library.SetBookmarked(book, !bookmarked));
        menu.Items.Add(whole);
        return menu;
    }

    void PaintChrome()
    {
        var p = chromePalette = Palette.For(root);
        foreach (var pill in pills)
        {
            Look.Paint(pill, p, glass: true);
            foreach (var button in Descendants<Button>(pill)) Look.StyleButton(button, p);
            foreach (var icon in Descendants<FontIcon>(pill)) icon.Foreground = Look.Brush(p.Text);
            foreach (var line in Descendants<Rectangle>(pill)) line.Fill = Look.Brush(p.Divider);
        }
        titleText.Foreground = Look.Brush(p.Text);
        pageLabel.Foreground = Look.Brush(p.Text);
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed" })
            slider.Resources[key] = Look.Brush(p.Text);
        foreach (var key in new[] { "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            slider.Resources[key] = Look.Brush(p.Dark ? Windows.UI.Color.FromArgb(255, 0xE5, 0xE5, 0xEA) : Colors.White);
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed" })
            slider.Resources[key] = Look.Brush(p.Divider);
        if (AppWindow.TitleBar is { } bar)
        {
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = Windows.UI.Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF);
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
            bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);
            bar.ButtonHoverForegroundColor = Colors.White;
        }
        UpdateBar();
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

    void SetChrome(bool shown)
    {
        chrome.Opacity = shown ? 1 : 0;
        chrome.IsHitTestVisible = shown;
        if (!shown) preview.Visibility = Visibility.Collapsed;
    }

    /// <summary>Right-click: keep the controls up, or put them away.</summary>
    void ToggleChrome()
    {
        chromePinned = !(chromePinned || chrome.Opacity > 0 && !hideBar.IsEnabled);
        if (chromePinned) { SetChrome(true); hideBar.Stop(); }
        else SetChrome(chrome.Opacity == 0);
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
        var p = chromePalette;
        heartSlot.Content = Look.Heart(20, book.IsFavorite, p.Text);
        layoutSlot.Content = Look.PagesIcon(22, p.Text, two: !TwoPage);
        backgroundDot.Fill = Look.Brush(BackgroundColor(CurrentPage));
        backgroundDot.Stroke = Look.Brush(p.Divider);
        if (source is null || spreads.Count == 0) return;
        var first = spreads[current].Min(p => p.Page);
        var last = spreads[current].Max(p => p.Page);
        updatingSlider = true;
        slider.Value = rightToLeft ? source.PageCount - first : first + 1;
        updatingSlider = false;
        pageLabel.Text = first == last ? $"{first + 1} of {source.PageCount}" : $"{first + 1}–{last + 1} of {source.PageCount}";
        var marked = Bookmarks.Contains(CurrentPage);
        bookmarkSlot.Content = Look.BookmarkIcon(19, marked, chromePalette.Text);
        ToolTipService.SetToolTip(bookmarkButton, marked ? "Remove bookmark (B)" : "Bookmark this page (B)");
    }

    void ShowBar()
    {
        SetChrome(true);
        hideBar.Stop();
        if (!chromePinned) hideBar.Start();
    }

    /// <summary>True for the page bar, panels and other controls, where a click is not a page turn.</summary>
    bool IsInChrome(DependencyObject d)
    {
        for (var node = d; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node == chrome || node == handOffBar || node == endPanel || node == pageTablePanel || node == cropPanel) return true;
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
