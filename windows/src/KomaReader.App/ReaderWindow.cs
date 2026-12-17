using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.System;

namespace KomaReader.App;

/// <summary>
/// A book in its own window. Arrow keys, Page Up/Down, Space, the mouse wheel and clicks on the
/// left or right half turn pages (following the book's reading direction); when a page is
/// larger than the window the wheel, Up/Down and Space scroll first, and dragging pans. Home and
/// End go to the first and last page; F11 toggles full screen; Esc leaves full screen, then
/// closes. Right-click (or the … button on the page bar) opens the reader menu. The book's own
/// settings are saved in its record (<c>readerOptions</c>) and sync to the iPad; anything not
/// set for the book follows Book Defaults from settings.json.
/// </summary>
public sealed partial class ReaderWindow : Window
{
    static readonly Dictionary<string, ReaderWindow> Open = [];

    readonly Library library;
    readonly LibraryBook book;
    BookSource? source;
    readonly Grid root = new() { Background = new SolidColorBrush(Colors.Black), IsTabStop = true };
    // Pages sit on a canvas, so a spread larger than the window isn't clipped by layout and can be panned.
    readonly Canvas canvas = new();
    readonly Grid stage = new();
    readonly DispatcherTimer saveSoon = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly Dictionary<int, (int Width, int Height)> sizes = [];
    readonly Dictionary<int, BitmapImage> cache = [];
    readonly Dictionary<int, Windows.UI.Color> edgeColors = [];
    List<List<DisplayPage>> spreads = [];
    HashSet<int> hidden = [], joined = [], alone = [];
    PageSide[] sides = [];
    int current;
    bool rightToLeft;

    // Panning when the spread is larger than the window.
    double offsetX, offsetY, stageWidth, stageHeight;

    /// <summary>Opens the book, or brings its window forward if it is already open.</summary>
    public static void Show(Library library, LibraryBook book)
    {
        if (Open.TryGetValue(book.BookId, out var existing))
        {
            existing.Activate();
            existing.AppWindow.MoveInZOrderAtTop();
            return;
        }
        var window = new ReaderWindow(library, book);
        Open[book.BookId] = window;
        window.Activate();
        window.AppWindow.MoveInZOrderAtTop();
    }

    bool isActive, clickActivated, dragged;
    Point? dragFrom;
    DateTime activatedAt;

    ReaderWindow(Library library, LibraryBook book)
    {
        this.library = library;
        this.book = book;
        Title = book.Title;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 1000));
        if (AppWindow.TitleBar is { } bar)
        {
            bar.BackgroundColor = Colors.Black;
            bar.ButtonBackgroundColor = Colors.Black;
            bar.ForegroundColor = Colors.White;
            bar.ButtonForegroundColor = Colors.White;
        }

        canvas.Children.Add(stage);
        root.Children.Add(canvas);
        BuildPageBar();
        BuildOverlays();
        Content = root;

        root.KeyDown += OnKey;
        root.PointerWheelChanged += (_, e) =>
        {
            if (PanelOpen) return;
            var delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
            Scroll(delta < 0 ? 1 : -1, wheel: true);
            e.Handled = true;
        };
        // A click that brings the window to the front only activates it; it doesn't turn the page.
        // Windows activates the window just before the press arrives.
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            clickActivated = !isActive || DateTime.UtcNow - activatedAt < TimeSpan.FromMilliseconds(300);
            dragged = false;
            dragFrom = CanPan && e.GetCurrentPoint(root).Properties.IsLeftButtonPressed ? e.GetCurrentPoint(root).Position : null;
        }), handledEventsToo: true);
        root.PointerMoved += (_, e) =>
        {
            ShowBar();
            if (dragFrom is not { } from || !e.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            var at = e.GetCurrentPoint(root).Position;
            if (!dragged && Math.Abs(at.X - from.X) + Math.Abs(at.Y - from.Y) < 6) return;
            dragged = true;
            PanBy(from.X - at.X, from.Y - at.Y);
            dragFrom = at;
        };
        root.PointerReleased += (_, _) => dragFrom = null;
        root.Tapped += (_, e) =>
        {
            if (clickActivated) { clickActivated = false; return; }
            if (dragged) { dragged = false; return; }
            if (PanelOpen || e.OriginalSource is DependencyObject d && IsInChrome(d)) return;
            var x = e.GetPosition(root).X;
            var leftHalf = x < root.ActualWidth / 2;
            Step(leftHalf == rightToLeft ? 1 : -1);
            root.Focus(FocusState.Programmatic);
        };
        root.RightTapped += (_, e) =>
        {
            if (PanelOpen || e.OriginalSource is DependencyObject d && IsInChrome(d)) return;
            Menu().ShowAt(root, e.GetPosition(root));
            e.Handled = true;
        };
        root.SizeChanged += (_, _) => Relayout();
        saveSoon.Tick += (_, _) => { saveSoon.Stop(); SaveProgress(); };
        library.Changed += OnLibraryChanged;
        Closed += (_, _) =>
        {
            library.Changed -= OnLibraryChanged;
            SaveProgress();
            Open.Remove(book.BookId);
            source?.Dispose();
        };
        Activated += (_, e) =>
        {
            isActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!isActive) return;
            activatedAt = DateTime.UtcNow;
            if (!PanelOpen) root.Focus(FocusState.Programmatic);
        };
        _ = LoadAsync();
    }

    async Task LoadAsync()
    {
        try
        {
            source = await Task.Run(() => BookSource.Open(book.File));
        }
        catch (Exception e)
        {
            Content = new TextBlock
            {
                Text = $"This book could not be opened.\n{e.Message}", Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            return;
        }
        slider.Maximum = Math.Max(1, source.PageCount);

        // Open where any device left off: the newest position; a finished book opens on its last page.
        var start = 0;
        if (book.Latest is { } latest)
        {
            start = latest.Progress.Finished ? source.PageCount - 1 : Math.Clamp(latest.Progress.Page, 0, source.PageCount - 1);
            handledProgress = latest.Progress.UpdatedAt;
        }
        Relayout(start);
    }

    // MARK: Settings (the book's own, else Book Defaults, else the iPad's built-in defaults)

    ReaderOptions? Own => book.Record?.ReaderOptions;

    string Direction => Own?.Direction
        ?? (book.Record?.Online?.Values?.RightToLeft == true ? "rtl" : null)
        ?? library.Default("direction") ?? book.Record?.ReaderSettings?.Direction ?? "ltr";

    string Fit => Own?.Fit ?? library.Default("fit") ?? "screen";

    string Background => Own?.Background ?? library.Default("background") ?? "black";

    double BindingShadow => Own?.BindingShadow ?? library.DefaultNumber("bindingShadow") ?? 0;

    bool SplitDoublePages => Own?.SplitDoublePages ?? library.DefaultFlag("splitDoublePages") ?? false;

    /// <summary>The crop being edited, shown live before it is saved; otherwise the book's.</summary>
    PageCrop? Crop => editingCrop ?? Own?.Crop;

    bool Landscape => root.ActualWidth >= root.ActualHeight;

    string LayoutNow => Landscape
        ? Own?.LandscapeLayout ?? library.Default("landscapeLayout") ?? "double"
        : Own?.PortraitLayout ?? library.Default("portraitLayout") ?? "single";

    bool TwoPage => LayoutNow == "double";

    // MARK: Layout

    void Relayout(int? keepPage = null)
    {
        if (source is null) return;
        var page = keepPage ?? (current < spreads.Count && spreads[current].Count > 0 ? spreads[current][0].Page : 0);
        rightToLeft = Direction == "rtl";
        (hidden, joined, alone) = SpreadLayout.Table(book.Record?.PageTable, source.PageCount);
        spreads = BuildSpreads();
        sides = SpreadLayout.PageSides(source.PageCount, rightToLeft, IsWide, hidden, joined, alone);
        current = SpreadLayout.SpreadIndex(page, spreads);
        laidOutWith = LayoutKey;
        root.Background = new SolidColorBrush(BackgroundColor(spreads.Count > 0 ? spreads[current][0].Page : 0));
        _ = ShowAsync();
    }

    List<List<DisplayPage>> BuildSpreads()
    {
        if (source is null) return [];
        var split = SplitDoublePages;
        // The first image is left whole: when it is wide it is usually a wraparound cover.
        var pages = SpreadLayout.DisplayPages(source.PageCount, rightToLeft, p => split && p > 0 && IsWide(p))
            .Where(p => !hidden.Contains(p.Page)).ToList();
        return SpreadLayout.Spreads(pages, TwoPage, IsWide, joined, alone);
    }

    static string Describe(List<List<DisplayPage>> spreads) => string.Join(" ", spreads.Select(s => string.Join("+", s)));

    /// <summary>What the layout depends on, to tell whether a changed record needs a new layout.</summary>
    string LayoutKey => string.Join("|", Direction, Fit, Background, BindingShadow, SplitDoublePages, LayoutNow,
        Own?.UpdatedAt, book.Record?.PageTable?.UpdatedAt);

    string? laidOutWith;

    /// <summary>Wider than 1.1 times its height: a page that already holds a whole spread.</summary>
    bool IsWide(int page) => sizes.TryGetValue(page, out var s) && s.Width > s.Height * 1.1;

    void Step(int by)
    {
        if (spreads.Count == 0) return;
        if (by > 0 && current == spreads.Count - 1) { ShowEnd(); return; }
        GoTo(current + by, fromEnd: by < 0);
    }

    void GoTo(int index, bool fromEnd = false)
    {
        if (spreads.Count == 0) return;
        index = Math.Clamp(index, 0, spreads.Count - 1);
        HideEnd();
        if (index == current) return;
        current = index;
        startAtEnd = fromEnd;
        _ = ShowAsync();
        saveSoon.Stop();
        saveSoon.Start();
    }

    bool startAtEnd;

    /// <summary>A piece of an image on screen: the part of the image it shows (fractions), and where two pages meet in it.</summary>
    readonly record struct Piece(int Page, Rect Source, double? Fold);

    List<Piece> Pieces(List<DisplayPage> spread)
    {
        var pages = spread;
        // Both halves of one image on the same screen: show the image itself, with no seam.
        if (pages.Count == 2 && pages[0].Page == pages[1].Page && pages[0].IsHalf && pages[1].IsHalf)
            pages = [new DisplayPage(pages[0].Page)];
        var crop = Crop;
        var result = new List<Piece>();
        foreach (var p in pages)
        {
            var region = p.Half switch
            {
                DisplayPage.Part.Left => new Rect(0, 0, 0.5, 1),
                DisplayPage.Part.Right => new Rect(0.5, 0, 0.5, 1),
                _ => new Rect(0, 0, 1, 1),
            };
            var side = p.Half switch
            {
                DisplayPage.Part.Left => PageSide.Left,
                DisplayPage.Part.Right => PageSide.Right,
                _ => p.Page < sides.Length ? sides[p.Page] : PageSide.Right,
            };
            var c = crop is null || crop.IsNone ? PageCrop.None : crop.RectFor(side);
            var shown = new Rect(region.X + c[0] * region.Width, region.Y + c[1] * region.Height,
                Math.Max(0.01, c[2] * region.Width), Math.Max(0.01, c[3] * region.Height));
            double? fold = p.Half == DisplayPage.Part.Whole && side == PageSide.Both ? (0.5 - shown.X) / shown.Width : null;
            result.Add(new Piece(p.Page, shown, fold));
        }
        // Left to right on screen: the first page in reading order goes on the right in right-to-left books.
        if (rightToLeft) result.Reverse();
        return result;
    }

    async Task ShowAsync()
    {
        if (source is null || spreads.Count == 0) return;
        var shown = current;
        var spread = spreads[shown];
        var images = new Dictionary<int, BitmapImage?>();
        foreach (var p in spread) images[p.Page] = await ImageAsync(p.Page);
        if (shown != current) return;
        // A page measured for the first time may turn out to be a spread (or one to split): lay out again.
        if (spread.Any(p => !p.IsHalf && IsWide(p.Page)) && Describe(BuildSpreads()) != Describe(spreads))
        {
            Relayout(spread[0].Page);
            return;
        }

        var pieces = Pieces(spread);
        var vw = Math.Max(1, root.ActualWidth);
        var vh = Math.Max(1, root.ActualHeight);
        var aspects = pieces.Select(p => sizes.TryGetValue(p.Page, out var s) && s.Height > 0
            ? s.Width * p.Source.Width / (s.Height * p.Source.Height) : 0.7).ToList();
        var total = Math.Max(0.01, aspects.Sum());
        var height = Fit switch
        {
            "width" => vw / total,
            "height" => vh,
            _ => Math.Min(vh, vw / total),
        };
        stage.Children.Clear();
        // Whole device pixels, so the pages meet exactly; the left page also reaches one pixel
        // under the right one, so no background shows through the seam.
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        double Snap(double v) => Math.Round(v * scale) / scale;
        height = Snap(height);
        var x = 0.0;
        var frames = new List<(double X, double Width)>();
        for (var i = 0; i < pieces.Count; i++)
        {
            var width = Snap(height * aspects[i]);
            var overlap = i < pieces.Count - 1 ? 1 / scale : 0;
            var view = PieceView(pieces[i], images.GetValueOrDefault(pieces[i].Page), width, height, overlap);
            view.Margin = new Thickness(x, 0, 0, 0);
            stage.Children.Add(view);
            frames.Add((x, width));
            x += width;
        }
        // Where the two pages meet, darkened a little like the fold of a printed book (as on the iPad).
        if (BindingShadow > 0)
        {
            double? seam = null, band = null;
            if (frames.Count == 2)
            {
                seam = frames[1].X;
                band = Math.Round(Math.Min(frames[0].Width, frames[1].Width) * 0.12);
            }
            else if (frames.Count == 1 && pieces[0].Fold is { } fold && fold > 0 && fold < 1)
            {
                seam = frames[0].Width * fold;
                band = Math.Round(Math.Min(fold, 1 - fold) * frames[0].Width * 0.12);
            }
            if (seam is { } at && band is { } w && w >= 2)
            {
                var shade = BindingShade(BindingShadow);
                shade.Width = w;
                shade.Height = height;
                shade.Margin = new Thickness(at - w / 2, 0, 0, 0);
                stage.Children.Add(shade);
            }
        }
        total = x / Math.Max(1, height);
        stageWidth = height * total;
        stageHeight = height;
        if (startAtEnd) { offsetX = rightToLeft ? 0 : double.MaxValue; offsetY = double.MaxValue; }
        else { offsetX = rightToLeft ? double.MaxValue : 0; offsetY = 0; }
        startAtEnd = false;
        PlaceStage();
        root.Background = new SolidColorBrush(BackgroundColor(spread[0].Page));
        UpdateBar();
        Prefetch();
    }

    /// <summary>Shows <paramref name="piece"/> of the image at the given size (plus <paramref name="extra"/> to the right), clipped to it.</summary>
    static Grid PieceView(Piece piece, BitmapImage? image, double width, double height, double extra)
    {
        var shown = width + extra;
        var view = new Grid
        {
            Width = shown, Height = height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, shown, height) },
        };
        var fullWidth = width / piece.Source.Width;
        var fullHeight = height / piece.Source.Height;
        view.Children.Add(new Image
        {
            Source = image, Stretch = Stretch.Fill, Width = fullWidth, Height = fullHeight,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-piece.Source.X * fullWidth, -piece.Source.Y * fullHeight, 0, 0),
        });
        return view;
    }

    /// <summary>
    /// The iPad's binding shadow: faint over most of its width and darkening only close to the
    /// fold (even Strong is only about an eighth black right at the fold).
    /// </summary>
    static Microsoft.UI.Xaml.Shapes.Rectangle BindingShade(double strength)
    {
        var peak = Math.Min(1, strength) * 0.14;
        double[] alphas = [0, 0.04, 0.14, 0.4, 0.75, 1, 0.75, 0.4, 0.14, 0.04, 0];
        double[] stops = [0, 0.2, 0.33, 0.42, 0.47, 0.5, 0.53, 0.58, 0.67, 0.8, 1];
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var i = 0; i < alphas.Length; i++)
            brush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb((byte)Math.Round(255 * alphas[i] * peak), 0, 0, 0), Offset = stops[i] });
        return new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Fill = brush, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
    }

    bool CanPan => stageWidth > root.ActualWidth + 1 || stageHeight > root.ActualHeight + 1;

    void PlaceStage()
    {
        var vw = root.ActualWidth;
        var vh = root.ActualHeight;
        offsetX = Math.Clamp(offsetX, 0, Math.Max(0, stageWidth - vw));
        offsetY = Math.Clamp(offsetY, 0, Math.Max(0, stageHeight - vh));
        Canvas.SetLeft(stage, stageWidth <= vw ? (vw - stageWidth) / 2 : -offsetX);
        Canvas.SetTop(stage, stageHeight <= vh ? (vh - stageHeight) / 2 : -offsetY);
    }

    void PanBy(double dx, double dy)
    {
        offsetX += dx;
        offsetY += dy;
        PlaceStage();
    }

    /// <summary>
    /// Scrolls a page larger than the window by most of a screen; at its end, turns the page.
    /// <paramref name="by"/> is 1 for on (down, or along the reading direction), -1 for back.
    /// </summary>
    void Scroll(int by, bool wheel)
    {
        var vw = root.ActualWidth;
        var vh = root.ActualHeight;
        var step = wheel ? 0.25 : 0.85;
        if (stageHeight > vh + 1)
        {
            var max = stageHeight - vh;
            if (by > 0 ? offsetY < max - 0.5 : offsetY > 0.5)
            {
                PanBy(0, by * vh * step);
                return;
            }
        }
        else if (stageWidth > vw + 1)
        {
            var max = stageWidth - vw;
            // Along the reading direction: right to left books scroll toward the left.
            var dx = (rightToLeft ? -by : by) * vw * step;
            if (dx > 0 ? offsetX < max - 0.5 : offsetX > 0.5)
            {
                PanBy(dx, 0);
                return;
            }
        }
        Step(by);
    }

    // MARK: Pages

    async Task<BitmapImage?> ImageAsync(int page)
    {
        if (cache.TryGetValue(page, out var cached)) return cached;
        var bytes = source is null ? null : await source.PageAsync(page);
        if (bytes is null) return null;
        var image = new BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        try
        {
            await image.SetSourceAsync(stream);
            if (Background == "dynamic" && !edgeColors.ContainsKey(page))
            {
                stream.Seek(0);
                edgeColors[page] = await EdgeColorAsync(stream);
            }
        }
        catch (Exception)
        {
            return null;
        }
        sizes[page] = (image.PixelWidth, image.PixelHeight);
        cache[page] = image;
        // Keep memory in check: only pages near the current one stay decoded.
        if (cache.Count > 12)
        {
            var near = spreads.Count == 0 ? page : spreads[current][0].Page;
            foreach (var far in cache.Keys.OrderByDescending(k => Math.Abs(k - near)).Take(cache.Count - 12).ToList())
                cache.Remove(far);
        }
        return image;
    }

    /// <summary>The average colour around the page's edges, for the Page Edge Colour background.</summary>
    static async Task<Windows.UI.Color> EdgeColorAsync(Windows.Storage.Streams.IRandomAccessStream stream)
    {
        const int size = 24;
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform { ScaledWidth = size, ScaledHeight = size, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();
        long r = 0, g = 0, b = 0, n = 0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (x > 1 && x < size - 2 && y > 1 && y < size - 2) continue;
                var i = (y * size + x) * 4;
                b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; n++;
            }
        }
        return Windows.UI.Color.FromArgb(255, (byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    Windows.UI.Color BackgroundColor(int page)
    {
        var value = Background;
        switch (value)
        {
            case "gray": return Windows.UI.Color.FromArgb(255, 128, 128, 128);
            case "white": return Colors.White;
            case "dynamic": return edgeColors.TryGetValue(page, out var edge) ? edge : Colors.Black;
        }
        if (value.Length == 7 && value[0] == '#' && uint.TryParse(value[1..], System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            return Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return Colors.Black;
    }

    void Prefetch()
    {
        var shown = current;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            foreach (var index in new[] { shown + 1, shown + 2, shown - 1 })
            {
                if (index < 0 || index >= spreads.Count || shown != current) continue;
                foreach (var p in spreads[index]) await ImageAsync(p.Page);
            }
        });
    }

    // MARK: Keys

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (PanelOpen)
        {
            if (e.Key == VirtualKey.Escape) { ClosePanels(); e.Handled = true; }
            return;
        }
        var forward = rightToLeft ? VirtualKey.Left : VirtualKey.Right;
        var back = rightToLeft ? VirtualKey.Right : VirtualKey.Left;
        var ctrl = IsDown(VirtualKey.Control);
        if (e.Key == forward || e.Key is VirtualKey.PageDown) Step(1);
        else if (e.Key == back || e.Key is VirtualKey.PageUp or VirtualKey.Back) Step(-1);
        else if (e.Key is VirtualKey.Down || e.Key == VirtualKey.Space && !IsDown(VirtualKey.Shift)) Scroll(1, wheel: false);
        else if (e.Key is VirtualKey.Up || e.Key == VirtualKey.Space) Scroll(-1, wheel: false);
        else if (e.Key == VirtualKey.Home) GoTo(0);
        else if (e.Key == VirtualKey.End) GoTo(spreads.Count - 1);
        else if (e.Key == VirtualKey.B && !ctrl) ToggleBookmark();
        else if (e.Key == VirtualKey.T && !ctrl) ShowPageTable();
        else if (e.Key == VirtualKey.F11 || (e.Key == VirtualKey.Enter && IsDown(VirtualKey.Menu))) ToggleFullScreen();
        else if (e.Key == VirtualKey.Escape)
        {
            if (cropPanel.Visibility == Visibility.Visible) CancelCrop();
            else if (handOffBar.Visibility == Visibility.Visible) handOffBar.Visibility = Visibility.Collapsed;
            else if (endPanel.Visibility == Visibility.Visible) HideEnd();
            else if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
            else Close();
        }
        else if (e.Key == VirtualKey.W && ctrl) Close();
        else return;
        e.Handled = true;
    }

    static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    void ToggleFullScreen()
    {
        AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default
            : AppWindowPresenterKind.FullScreen);
    }

    // MARK: Progress

    int savedSpread = -1;
    DateTimeOffset handledProgress;

    /// <summary>The image the reader is on: the first page of the screen in reading order.</summary>
    int CurrentPage => spreads.Count > 0 && current < spreads.Count && spreads[current].Count > 0 ? spreads[current][0].Page : 0;

    void SaveProgress()
    {
        if (source is null || spreads.Count == 0 || current == savedSpread) return;
        savedSpread = current;
        var finished = current == spreads.Count - 1;
        try
        {
            library.SaveProgress(book, CurrentPage, source.PageCount, finished);
            handledProgress = DateTimeOffset.UtcNow;
        }
        catch (IOException)
        {
            // iCloud may be holding the file; the next page turn tries again.
            savedSpread = -1;
        }
    }

    /// <summary>The book's record changed (here, or synced from another device): follow its settings, and offer another device's place.</summary>
    void OnLibraryChanged(bool structural, IReadOnlyCollection<LibraryBook> changed)
    {
        if (!structural && !changed.Contains(book)) return;
        if (editingCrop is null && LayoutKey != laidOutWith) Relayout();
        UpdateBar();
        OfferHandOff();
    }
}
