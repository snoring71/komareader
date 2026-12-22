using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Floating translucent glass reader chrome (Light, Charcoal, and Black Dark modes):
/// - Summoned and dismissed by right-clicking; also dismissed whenever a page is turned.
/// - More translucent frosted glass pills with rounded drop shadows so controls stand out clearly
///   over black-and-white comic pages as well as dark spreads.
/// - Top row: circular Close (left), Title capsule (center), Copy Page / Full Screen / Book Info (right).
/// - Second row: 12-item glass toolbar with Progress Ring and custom vector icons.
/// - Bottom row: monospaced page counter, custom PillScrubber with bookmark ticks, and cover thumbnail.
/// </summary>
public sealed partial class ReaderWindow
{
    readonly Grid chrome = new() { Opacity = 0, IsHitTestVisible = false };
    readonly DispatcherTimer hideAnnouncement = new() { Interval = TimeSpan.FromMilliseconds(1400) };

    readonly List<(Border Pill, Border ShadowHost, Rectangle Mask, double Radius)> readerPills = [];
    readonly List<Rectangle> toolbarDividers = [];

    Grid closePill = null!, titlePill = null!, toolbarPill = null!, bottomPill = null!;
    Grid sharePill = null!, fullScreenPill = null!, infoPill = null!;
    StackPanel rightButtonsHost = null!;
    readonly TextBlock titleText = new()
    {
        FontSize = 14.5,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.Font,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(14, 0, 14, 0),
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 500,
    };

    PillButton closeBtn = null!, shareBtn = null!, fullScreenBtn = null!, infoBtn = null!;

    readonly ContentControl progressRingSlot = new()
    {
        IsTabStop = false,
        Width = 38,
        Height = 38,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    PillButton heartBtn = null!, bookmarkBtn = null!, bookmarksListBtn = null!, overviewBtn = null!;
    PillButton layoutBtn = null!, fitBtn = null!, cropBtn = null!;
    PillButton directionBtn = null!;
    PillButton backgroundBtn = null!, adjustBtn = null!;
    PillButton moreBtn = null!;

    readonly Border announcementPill = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 124, 0, 0),
        Height = 34,
        CornerRadius = new CornerRadius(17),
        Padding = new Thickness(14, 0, 14, 0),
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    readonly TextBlock announcementText = new()
    {
        FontSize = 13.5,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.Font,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly Grid bottomBarGrid = new() { VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 14 };
    readonly TextBlock pageLabel = new()
    {
        FontSize = 14,
        FontFamily = Look.Font,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 104,
        TextAlignment = TextAlignment.Center,
    };
    PillScrubber scrubber = null!;
    readonly Border coverButtonBorder = new()
    {
        Width = 24,
        Height = 34,
        CornerRadius = new CornerRadius(3.5),
        BorderThickness = new Thickness(0.75),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    readonly Image coverThumbImage = new() { Stretch = Stretch.UniformToFill };

    readonly Canvas previewLayer = new() { IsHitTestVisible = false };
    readonly Border previewCard = new()
    {
        Padding = new Thickness(8),
        CornerRadius = new CornerRadius(14),
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed,
    };
    readonly Image previewImage = new() { Height = 176, Stretch = Stretch.Uniform };
    readonly TextBlock previewLabel = new()
    {
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        FontFamily = Look.Font,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 5, 0, 0),
    };

    Palette chromePalette = Palette.LightPalette;
    bool chromeShown;
    int lastPreviewPage = -1;

    readonly Dictionary<int, BitmapImage> thumbs = [];
    readonly LinkedList<int> thumbOrder = [];

    void BuildChrome()
    {
        var p = chromePalette = Palette.For(root, library.Settings);
        chrome.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };

        // Top-left: circular Close (x) pill.
        closeBtn = new PillButton(Look.CloseIcon(15, p.Text), "Close (Esc)", p, 40);
        closeBtn.Button.Click += (_, _) => Close();
        closePill = MakeGlassPill(closeBtn.Button, 44, horizontalPadding: 2);
        closePill.HorizontalAlignment = HorizontalAlignment.Left;
        closePill.VerticalAlignment = VerticalAlignment.Top;
        closePill.Margin = new Thickness(16, 12, 0, 0);
        chrome.Children.Add(closePill);

        // Top-center: book title pill.
        titleText.Text = book.Title;
        titlePill = MakeGlassPill(titleText, 40, horizontalPadding: 4);
        titlePill.HorizontalAlignment = HorizontalAlignment.Center;
        titlePill.VerticalAlignment = VerticalAlignment.Top;
        titlePill.Margin = new Thickness(0, 14, 0, 0);
        titlePill.IsHitTestVisible = false;
        chrome.Children.Add(titlePill);

        // Top-right: 3 circular pills — Copy Page, Full Screen, Book Info (i).
        rightButtonsHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 16, 0),
        };
        shareBtn = new PillButton(Look.ShareIcon(18, p.Text), "Copy Current Page", p, 40);
        shareBtn.Button.Click += (_, _) => CopyPage();
        sharePill = MakeGlassPill(shareBtn.Button, 44, horizontalPadding: 2);

        fullScreenBtn = new PillButton(Look.FullScreenIcon(18, p.Text, exit: false), "Full Screen (F11)", p, 40);
        fullScreenBtn.Button.Click += (_, _) => ToggleFullScreen();
        fullScreenPill = MakeGlassPill(fullScreenBtn.Button, 44, horizontalPadding: 2);

        infoBtn = new PillButton(Look.InfoIIcon(18, p.Text), "Book Info (I)", p, 40);
        infoBtn.Button.Click += (_, _) => ShowInfoModal();
        infoPill = MakeGlassPill(infoBtn.Button, 44, horizontalPadding: 2);

        rightButtonsHost.Children.Add(sharePill);
        rightButtonsHost.Children.Add(fullScreenPill);
        rightButtonsHost.Children.Add(infoPill);
        chrome.Children.Add(rightButtonsHost);

        // Second row: 12-item centered translucent glass toolbar pill.
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

        heartBtn = new PillButton(null, "Favorite", p, 38);
        heartBtn.Button.Click += (_, _) =>
        {
            var next = !book.IsFavorite;
            Save(() => library.SetFavorite(book, next));
            UpdateBar();
            Announce(next ? "Added to Favorites" : "Removed from Favorites");
        };

        bookmarkBtn = new PillButton(null, "Bookmark Page (B)", p, 38);
        bookmarkBtn.Button.Click += (_, _) => ToggleBookmark();

        bookmarksListBtn = new PillButton(Look.ListBulletIcon(19, p.Text), "Bookmarks", p, 38);
        bookmarksListBtn.Button.Click += (_, _) => ShowPopover(BuildBookmarksPopover, bookmarksListBtn);

        overviewBtn = new PillButton(Look.GridOverviewIcon(18, p.Text), "Page Overview (T)", p, 38);
        overviewBtn.Button.Click += (_, _) => ShowPageTable();

        layoutBtn = new PillButton(null, "Page Layout", p, 38);
        layoutBtn.Button.Click += (_, _) => ShowPopover(BuildLayoutPopover, layoutBtn);

        fitBtn = new PillButton(null, "Fit Mode", p, 38);
        fitBtn.Button.Click += (_, _) => CycleFit();

        cropBtn = new PillButton(Look.CropIcon(18, p.Text), "Crop Pages", p, 38);
        cropBtn.Button.Click += (_, _) => ShowCropEditor();

        directionBtn = new PillButton(null, "Reading Direction", p, 38);
        directionBtn.Button.Click += (_, _) =>
        {
            var next = rightToLeft ? "ltr" : "rtl";
            SetOption(o => o.Direction = next);
            Announce(DirectionTitle(next));
        };

        backgroundBtn = new PillButton(null, "Background", p, 38);
        backgroundBtn.Button.Click += (_, _) => ShowPopover(BuildBackgroundPopover, backgroundBtn);

        adjustBtn = new PillButton(Look.AdjustmentsIcon(p.Text), "Image Adjustments", p, 38);
        adjustBtn.Button.Click += (_, _) => ShowPopover(BuildAdjustmentsPopover, adjustBtn, FlushSliders);

        moreBtn = new PillButton(Look.EllipsisIcon(19, p.Text), "Book Settings", p, 38);
        moreBtn.Button.Click += (_, _) => ShowPopover(BuildBookSettingsPopover, moreBtn);

        Rectangle Div()
        {
            var d = Look.PillDivider(p);
            toolbarDividers.Add(d);
            return d;
        }

        foreach (var item in new UIElement[]
                 {
                     progressRingSlot, heartBtn.Button, bookmarkBtn.Button, bookmarksListBtn.Button, overviewBtn.Button,
                     Div(),
                     layoutBtn.Button, fitBtn.Button, cropBtn.Button,
                     Div(),
                     directionBtn.Button,
                     Div(),
                     backgroundBtn.Button, adjustBtn.Button,
                     Div(),
                     moreBtn.Button,
                 })
        {
            tools.Children.Add(item);
        }

        toolbarPill = MakeGlassPill(tools, 48, horizontalPadding: 8);
        toolbarPill.HorizontalAlignment = HorizontalAlignment.Center;
        toolbarPill.VerticalAlignment = VerticalAlignment.Top;
        toolbarPill.Margin = new Thickness(0, 66, 0, 0);
        chrome.Children.Add(toolbarPill);

        // Announcement pill under toolbar.
        announcementPill.Child = announcementText;
        chrome.Children.Add(announcementPill);
        hideAnnouncement.Tick += (_, _) =>
        {
            hideAnnouncement.Stop();
            announcementPill.Visibility = Visibility.Collapsed;
        };

        // Bottom floating scrubber pill.
        scrubber = new PillScrubber(p);
        // Scrubbing inside the bar keeps the controls open while dragging/seeking.
        scrubber.PageSelected += page => GoTo(SpreadLayout.SpreadIndex(page, spreads), dismissChrome: false);
        scrubber.HoverChanged += (page, x) => _ = PreviewPageAsync(page, x);
        scrubber.HoverEnded += () => { previewCard.Visibility = Visibility.Collapsed; lastPreviewPage = -1; };

        coverButtonBorder.Child = coverThumbImage;
        coverButtonBorder.Tapped += (_, e) => { GoTo(0, dismissChrome: false); e.Handled = true; };
        ToolTipService.SetToolTip(coverButtonBorder, "Go to Cover (Home)");

        bottomBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomBarGrid.Children.Add(coverButtonBorder);
        bottomBarGrid.Children.Add(pageLabel);
        bottomBarGrid.Children.Add(scrubber.Root);

        bottomPill = MakeGlassPill(bottomBarGrid, 54, horizontalPadding: 18);
        bottomPill.VerticalAlignment = VerticalAlignment.Bottom;
        bottomPill.HorizontalAlignment = HorizontalAlignment.Stretch;
        bottomPill.MaxWidth = 740;
        bottomPill.Margin = new Thickness(40, 0, 40, 22);
        chrome.Children.Add(bottomPill);

        root.Children.Add(chrome);

        // Scrubber thumbnail preview card.
        var previewStack = new StackPanel();
        var thumbFrame = new Border { CornerRadius = new CornerRadius(6), Child = previewImage };
        previewStack.Children.Add(thumbFrame);
        previewStack.Children.Add(previewLabel);
        previewCard.Child = previewStack;
        previewLayer.Children.Add(previewCard);
        root.Children.Add(previewLayer);

        root.ActualThemeChanged += (_, _) => PaintChrome();
        root.Loaded += (_, _) => PaintChrome();
    }

    /// <summary>
    /// Wraps a translucent reader pill with a compositor rounded drop shadow behind it so
    /// controls lift cleanly off both white B&amp;W manga pages and dark spreads.
    /// </summary>
    Grid MakeGlassPill(UIElement child, double height, double horizontalPadding)
    {
        var radius = height / 2;
        var pill = Look.Pill(child, chromePalette, height, horizontalPadding);
        Look.PaintReaderPill(pill, chromePalette);
        var shadowHost = new Border { IsHitTestVisible = false };
        var mask = new Rectangle { IsHitTestVisible = false, Opacity = 0.01 };

        var host = new Grid();
        host.Children.Add(shadowHost);
        host.Children.Add(mask);
        host.Children.Add(pill);

        readerPills.Add((pill, shadowHost, mask, radius));
        pill.SizeChanged += (_, _) => Look.ApplyPillShadow(shadowHost, mask, pill.ActualWidth, pill.ActualHeight, radius, chromePalette);
        return host;
    }

    void PaintChrome()
    {
        var p = chromePalette = Palette.For(root, library.Settings);
        Look.PaintTitleBar(this, p);
        foreach (var (pill, shadowHost, mask, radius) in readerPills)
        {
            Look.PaintReaderPill(pill, p);
            Look.ApplyPillShadow(shadowHost, mask, pill.ActualWidth, pill.ActualHeight, radius, p);
        }
        foreach (var div in toolbarDividers) div.Fill = Look.Brush(p.Divider);

        titleText.Foreground = Look.Brush(p.Text);
        pageLabel.Foreground = Look.Brush(p.Text);
        scrubber.ApplyTheme(p);

        coverButtonBorder.BorderBrush = Look.Brush(p.ReaderPillBorder);

        Look.PaintReaderPill(announcementPill, p);
        announcementText.Foreground = Look.Brush(p.Text);

        previewCard.Background = Look.Brush(p.PanelFill);
        previewCard.BorderBrush = Look.Brush(p.PanelBorder);
        previewLabel.Foreground = Look.Brush(p.Text);

        closeBtn.ApplyTheme(p);
        closeBtn.SetIcon(Look.CloseIcon(15, p.Text));
        shareBtn.ApplyTheme(p);
        shareBtn.SetIcon(Look.ShareIcon(18, p.Text));
        fullScreenBtn.ApplyTheme(p);
        infoBtn.ApplyTheme(p);
        infoBtn.SetIcon(Look.InfoIIcon(18, p.Text));

        heartBtn.ApplyTheme(p);
        bookmarkBtn.ApplyTheme(p);
        bookmarksListBtn.ApplyTheme(p);
        bookmarksListBtn.SetIcon(Look.ListBulletIcon(19, p.Text));
        overviewBtn.ApplyTheme(p);
        layoutBtn.ApplyTheme(p);
        fitBtn.ApplyTheme(p);
        cropBtn.ApplyTheme(p);
        directionBtn.ApplyTheme(p);
        backgroundBtn.ApplyTheme(p);
        adjustBtn.ApplyTheme(p);
        moreBtn.ApplyTheme(p);
        moreBtn.SetIcon(Look.EllipsisIcon(19, p.Text));

        PaintOverlays();
        UpdateBar();
    }

    void UpdateBar()
    {
        var p = chromePalette;
        var full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        fullScreenBtn.SetIcon(Look.FullScreenIcon(18, p.Text, exit: full));
        fullScreenBtn.SetTooltip(full ? "Exit Full Screen (F11)" : "Full Screen (F11)");

        var lastVisible = spreads.Count > 0 && current < spreads.Count ? spreads[current].Max(x => x.Page) : 0;
        var fraction = source is { PageCount: > 1 } ? (double)lastVisible / (source.PageCount - 1) : 1;
        progressRingSlot.Content = Look.ProgressRingIcon(fraction, p);

        heartBtn.SetState(book.IsFavorite, Palette.Heart);
        heartBtn.SetIcon(Look.Heart(19, book.IsFavorite, p.Text));

        var marked = Bookmarks.Contains(CurrentPage);
        bookmarkBtn.SetState(marked, Palette.Bookmark);
        bookmarkBtn.SetIcon(Look.BookmarkIcon(18, marked, p.Text));
        bookmarkBtn.SetTooltip(marked ? "Remove bookmark (B)" : "Bookmark this page (B)");

        var pt = book.Record?.PageTable;
        var hasTableEdits = pt is not null && (pt.Shift || pt.Hidden.Count > 0 || pt.Joined.Count > 0 || pt.Alone.Count > 0);
        overviewBtn.SetState(hasTableEdits);
        overviewBtn.SetIcon(Look.GridOverviewIcon(18, hasTableEdits ? p.OnAccent : p.Text));

        layoutBtn.SetIcon(Look.PageLayoutIcon(TwoPage, SplitDoublePages, p.Text));
        layoutBtn.SetTooltip($"Page Layout, {LayoutTitle(LayoutNow)}");
        layoutBtn.SetState(false, open: openPanelButton == layoutBtn);
        fitBtn.SetIcon(Look.FitIcon(Fit, p.Text));
        fitBtn.SetTooltip(FitTitle(Fit));

        var cropped = Crop is { IsNone: false };
        cropBtn.SetState(cropped);
        cropBtn.SetIcon(Look.CropIcon(18, cropped ? p.OnAccent : p.Text));
        cropBtn.SetTooltip(cropped ? "Edit Page Crop" : "Crop Pages");

        directionBtn.SetIcon(Look.DirectionIcon(rightToLeft, p.Text));
        directionBtn.SetTooltip($"Reading Direction, {DirectionTitle(rightToLeft ? "rtl" : "ltr")}");
        backgroundBtn.SetIcon(Look.BackgroundSwatchIcon(Background, BackgroundColor(CurrentPage), p.Text, size: 20));
        backgroundBtn.SetTooltip($"Background, {BackgroundTitle(Background)}");
        backgroundBtn.SetState(false, open: openPanelButton == backgroundBtn);

        var lookActive = !CurrentLook.IsNone;
        adjustBtn.SetState(lookActive, open: openPanelButton == adjustBtn);
        adjustBtn.SetIcon(Look.AdjustmentsIcon(lookActive ? p.OnAccent : p.Text));
        adjustBtn.SetTooltip(lookActive ? "Image Adjustments, on" : "Image Adjustments");
        bookmarksListBtn.SetState(false, open: openPanelButton == bookmarksListBtn);
        bookmarksListBtn.SetTooltip(Bookmarks.Count == 0 ? "Bookmarks, none" : $"Bookmarks, {Bookmarks.Count}");
        moreBtn.SetState(false, open: openPanelButton == moreBtn);

        if (source is null || spreads.Count == 0) return;
        var first = spreads[current].Min(x => x.Page);
        var last = spreads[current].Max(x => x.Page);
        pageLabel.Text = first == last ? $"{first + 1} of {source.PageCount}" : $"{first + 1}–{last + 1} of {source.PageCount}";
        scrubber.Configure(source.PageCount, first, rightToLeft, Bookmarks);

        if (rightToLeft)
        {
            bottomBarGrid.ColumnDefinitions[0].Width = GridLength.Auto;
            bottomBarGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            bottomBarGrid.ColumnDefinitions[2].Width = GridLength.Auto;
            Grid.SetColumn(pageLabel, 0);
            Grid.SetColumn(scrubber.Root, 1);
            Grid.SetColumn(coverButtonBorder, 2);
        }
        else
        {
            bottomBarGrid.ColumnDefinitions[0].Width = GridLength.Auto;
            bottomBarGrid.ColumnDefinitions[1].Width = GridLength.Auto;
            bottomBarGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(coverButtonBorder, 0);
            Grid.SetColumn(pageLabel, 1);
            Grid.SetColumn(scrubber.Root, 2);
        }
    }

    /// <summary>The cover as the library shows it (a custom or edited cover too), else the first page.</summary>
    async Task LoadCoverThumbnailAsync()
    {
        if (await LibraryCoverAsync() is { } cover)
        {
            coverThumbImage.Source = cover;
            coverButtonBorder.Visibility = Visibility.Visible;
            return;
        }
        if (await ThumbAsync(0) is { } thumb)
        {
            coverThumbImage.Source = thumb;
            coverButtonBorder.Visibility = Visibility.Visible;
        }
    }

    void Announce(string message)
    {
        announcementText.Text = message;
        announcementPill.Visibility = Visibility.Visible;
        hideAnnouncement.Stop();
        hideAnnouncement.Start();
    }

    void CycleFit()
    {
        var next = Fit switch { "screen" => "width", "width" => "height", _ => "screen" };
        SetOption(o => o.Fit = next);
        Announce(FitTitle(next));
    }

    /// <summary>
    /// The top bar's share button: copies the page on screen as it is in the book (no crop,
    /// split or adjustments). With two pages showing, it asks which one, as the iPad does.
    /// </summary>
    void CopyPage()
    {
        if (spreads.Count == 0 || current >= spreads.Count) return;
        var pages = spreads[current].Select(d => d.Page).Distinct().ToList();
        if (rightToLeft) pages.Reverse();
        if (pages.Count < 2)
        {
            _ = CopyPageAsync(CurrentPage);
            return;
        }
        var menu = new MenuFlyout();
        foreach (var (title, page) in new[] { ("Copy Left Page", pages[0]), ("Copy Right Page", pages[^1]) })
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) => _ = CopyPageAsync(page);
            menu.Items.Add(item);
        }
        menu.ShowAt(shareBtn.Button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    }

    async Task CopyPageAsync(int page)
    {
        if (source is null) return;
        var bytes = await source.PageAsync(page);
        if (bytes is null) return;
        try
        {
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var pkg = new DataPackage();
            pkg.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(pkg);
            Announce($"Page {page + 1} Copied");
        }
        catch (Exception e)
        {
            Log.Error("Copy page to clipboard", e);
        }
    }

    void SetChrome(bool shown)
    {
        chromeShown = shown;
        chrome.Opacity = shown ? 1 : 0;
        chrome.IsHitTestVisible = shown;
        if (!shown) previewCard.Visibility = Visibility.Collapsed;
    }

    void ToggleChrome() => SetChrome(!chromeShown);

    bool IsInChrome(DependencyObject d)
    {
        for (var node = d; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node == chrome || node == handOffBar || node == endPanel || node == pageTablePanel || node == cropEditor || node == compareOverlay || node == infoOverlay)
                return true;
        }
        return false;
    }

    // MARK: Popover & Menu Helpers

    /// <summary>The menu bar button whose panel is open, drawn highlighted while it is.</summary>
    PillButton? openPanelButton;
    Flyout? openPopover;

    void ShowPopover(Func<Action, FrameworkElement> buildContent, PillButton anchor, Action? closed = null)
    {
        var flyout = Fade.Fading(new Flyout
        {
            FlyoutPresenterStyle = Look.PopoverPresenterStyle(chromePalette),
            Placement = FlyoutPlacementMode.Bottom,
        });
        flyout.Content = buildContent(() => flyout.Hide());
        flyout.Closed += (_, _) =>
        {
            if (openPopover == flyout) (openPopover, openPanelButton) = (null, null);
            closed?.Invoke();
            UpdateBar();
            if (!OverlayOpen) root.Focus(FocusState.Programmatic);
        };
        openPopover = flyout;
        openPanelButton = anchor;
        UpdateBar();
        flyout.ShowAt(anchor.Button);
    }

    // MARK: Scrubber Preview & Thumbnails

    async Task PreviewPageAsync(int page, double x)
    {
        if (source is null || !chromeShown) return;
        previewLabel.Text = $"Page {page + 1}";
        previewCard.Visibility = Visibility.Visible;
        var origin = scrubber.Root.TransformToVisual(root).TransformPoint(new Point(x, 0));
        previewCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Max(previewCard.DesiredSize.Width, 120);
        Canvas.SetLeft(previewCard, Math.Clamp(origin.X - width / 2, 12, Math.Max(12, root.ActualWidth - width - 12)));
        Canvas.SetTop(previewCard, Math.Max(12, origin.Y - 232));

        if (page == lastPreviewPage) return;
        lastPreviewPage = page;
        var thumb = await ThumbAsync(page);
        if (lastPreviewPage == page) previewImage.Source = thumb;
    }

    async Task<BitmapImage?> LibraryCoverAsync()
    {
        try
        {
            var path = CoverCache.ThumbnailPath(book.BookId);
            if (!File.Exists(path)) return null;
            var bytes = await File.ReadAllBytesAsync(path);
            var image = new BitmapImage { DecodePixelHeight = 240, DecodePixelType = DecodePixelType.Logical };
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception e)
        {
            Log.Error("Reading the library cover", e);
            return null;
        }
    }

    async Task<BitmapImage?> ThumbAsync(int page)
    {
        if (thumbs.TryGetValue(page, out var cached)) return cached;
        var bytes = source is null ? null : await source.PageAsync(page);
        if (bytes is null || thumbs.ContainsKey(page)) return thumbs.GetValueOrDefault(page);
        var image = new BitmapImage { DecodePixelHeight = 240, DecodePixelType = DecodePixelType.Logical };
        using var stream = new InMemoryRandomAccessStream();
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

    // MARK: Bookmarks & Persistence

    List<int> Bookmarks => book.Record?.PageBookmarks?.Pages ?? [];

    void ToggleBookmark()
    {
        if (source is null || spreads.Count == 0) return;
        var pages = Bookmarks.ToList();
        var page = CurrentPage;
        var added = !pages.Remove(page);
        if (added) pages.Add(page);
        Save(() => library.SetPageBookmarks(book, pages));
        UpdateBar();
        Announce(added ? $"Page {page + 1} Bookmarked" : "Bookmark Removed");
    }

    void Save(Action change)
    {
        try { change(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Saving the book's record", e); }
    }

    void SetOption(Action<ReaderOptions> change)
    {
        Save(() => library.SetReaderOptions(book, change));
        Relayout();
    }
}
