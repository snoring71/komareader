using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// A comic book reader window matching the iPadOS reader in Light and Dark mode:
/// full-bleed page stage with single/two-page spreads, fit modes, panning, binding shadow,
/// margin crops, Night Mode (Off/Sepia/Dim/Invert), floating glass chrome, 12-item toolbar
/// with progress ring, custom PillScrubber with bookmark ticks and cover thumbnail, and
/// themed popover panels.
/// </summary>
public sealed partial class ReaderWindow : Window
{
    static readonly Dictionary<string, ReaderWindow> Open = [];

    /// <summary>Whether the book is open in a reader window.</summary>
    public static bool IsOpen(string bookId) => Open.ContainsKey(bookId);

    readonly Library library;
    readonly LibraryBook book;
    BookSource? source;
    readonly Grid root = new() { Background = Look.Brush(Colors.Black), IsTabStop = true };
    readonly Canvas canvas = new();
    readonly Grid stage = new();
    readonly DispatcherTimer saveSoon = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly Dictionary<int, (int Width, int Height)> sizes = [];
    readonly Dictionary<int, ImageSource> cache = [];
    readonly Dictionary<int, Color> edgeColors = [];
    List<List<DisplayPage>> spreads = [];
    HashSet<int> hidden = [], joined = [], alone = [];
    PageSide[] sides = [];
    int current;
    bool rightToLeft;

    // Panning when the spread is larger than the window.
    double offsetX, offsetY, stageWidth, stageHeight;
    bool startAtEnd;
    bool isActive, clickActivated, dragged;
    Point? dragFrom;
    DateTime activatedAt;
    int savedSpread = -1;
    DateTimeOffset handledProgress;
    string? laidOutWith;

    /// <summary>Closes every open book (before another library opens).</summary>
    public static void CloseAll()
    {
        foreach (var window in Open.Values.ToList()) window.Close();
    }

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

    ReaderWindow(Library library, LibraryBook book)
    {
        this.library = library;
        this.book = book;
        Title = book.Title;
        AppWindow.Resize(new SizeInt32(1440, 980));
        root.RequestedTheme = Look.ParseTheme(library.Settings.Theme);

        canvas.Children.Add(stage);
        root.Children.Add(canvas);
        BuildChrome();
        BuildOverlays();
        PaintChrome();
        Content = root;

        root.KeyDown += OnKey;
        root.PointerWheelChanged += (_, e) =>
        {
            if (PanelOpen) return;
            var delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
            Scroll(delta < 0 ? 1 : -1, wheel: true);
            e.Handled = true;
        };
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            clickActivated = !isActive || DateTime.UtcNow - activatedAt < TimeSpan.FromMilliseconds(300);
            dragged = false;
            dragFrom = CanPan && e.GetCurrentPoint(root).Properties.IsLeftButtonPressed ? e.GetCurrentPoint(root).Position : null;
        }), handledEventsToo: true);
        root.PointerMoved += (_, e) =>
        {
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
            if (PanelOpen || infoOverlay.Visibility == Visibility.Visible || e.OriginalSource is DependencyObject d && IsInChrome(d)) return;
            var x = e.GetPosition(root).X;
            var leftHalf = x < root.ActualWidth / 2;
            Step(leftHalf == rightToLeft ? 1 : -1);
            root.Focus(FocusState.Programmatic);
        };
        root.RightTapped += (_, e) =>
        {
            if (PanelOpen || infoOverlay.Visibility == Visibility.Visible) return;
            ToggleChrome();
            e.Handled = true;
        };
        root.SizeChanged += (_, _) => Relayout();
        saveSoon.Tick += (_, _) => { saveSoon.Stop(); SaveProgress(); };
        library.Changed += OnLibraryChanged;
        Look.ThemeChanged += OnThemePreferenceChanged;
        Closed += (_, _) =>
        {
            Look.ThemeChanged -= OnThemePreferenceChanged;
            library.Changed -= OnLibraryChanged;
            SaveProgress();
            checkpoint.Stop();
            EndReading();
            Open.Remove(book.BookId);
            source?.Dispose();
        };
        Activated += (_, e) =>
        {
            isActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!isActive) { EndReading(); return; }
            activatedAt = DateTime.UtcNow;
            NoteReading(resumed: true);
            // Windows may have turned dark or light meanwhile ("Only in Dark Mode").
            if (source is not null && laidOutWith != LayoutKey) Relayout();
            if (!PanelOpen) root.Focus(FocusState.Programmatic);
        };
        _ = LoadAsync();
    }

    /// <summary>A network library's book is downloaded first, with its progress in the middle of the window.</summary>
    async Task DownloadIfNeededAsync()
    {
        if (library.Remote is null || library.IsDownloaded(book)) return;
        var status = new TextBlock
        {
            Text = "Downloading…",
            FontSize = 15,
            FontFamily = Look.Font,
            Foreground = Look.Brush(Colors.White),
            Opacity = 0.8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        root.Children.Add(status);
        void Progress(LibraryBook b, double? fraction)
        {
            if (b.BookId == book.BookId && fraction is { } f) status.Text = $"Downloading… {f:P0}";
        }
        library.DownloadProgress += Progress;
        try
        {
            await library.EnsureDownloadedAsync(book);
        }
        finally
        {
            library.DownloadProgress -= Progress;
            root.Children.Remove(status);
        }
    }

    void OnThemePreferenceChanged(string themeSetting)
    {
        library.Settings.Theme = themeSetting;
        root.RequestedTheme = Look.ParseTheme(themeSetting);
        PaintChrome();
    }

    async Task LoadAsync()
    {
        try
        {
            await DownloadIfNeededAsync();
            source = await Task.Run(() => BookSource.Open(book.File));
        }
        catch (Exception e)
        {
            Content = new TextBlock
            {
                Text = $"This book could not be opened.\n{e.Message}",
                Foreground = Look.Brush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            return;
        }

        var start = 0;
        if (book.Latest is { } latest)
        {
            start = latest.Progress.Finished ? source.PageCount - 1 : Math.Clamp(latest.Progress.Page, 0, source.PageCount - 1);
            handledProgress = latest.Progress.UpdatedAt;
        }
        StartTracking();
        Relayout(start);
        _ = LoadCoverThumbnailAsync();
        // Start with controls hidden unless the CI smoke test requests them on screen.
        if (Environment.GetEnvironmentVariable("KOMAREADER_SHOW_CONTROLS") == "1")
            SetChrome(true);
    }

    // MARK: Settings (book's own, else shared Book Defaults, else iPadOS built-in defaults)

    ReaderOptions? Own => book.Record?.ReaderOptions;

    string Direction => Own?.Direction
        ?? (book.Record?.Online?.Values?.RightToLeft == true ? "rtl" : null)
        ?? library.Default("direction") ?? book.Record?.ReaderSettings?.Direction ?? "ltr";

    string Fit => Own?.Fit ?? library.Default("fit") ?? "screen";

    string Background => Own?.Background ?? library.Default("background") ?? "black";

    double BindingShadow => Own?.BindingShadow ?? library.DefaultNumber("bindingShadow") ?? 0;

    bool SplitDoublePages => Own?.SplitDoublePages ?? library.DefaultFlag("splitDoublePages") ?? false;

    string NightMode => Own?.NightMode ?? library.Default("nightMode") ?? "off";

    bool NightOnlyInDark => Own?.NightOnlyInDark ?? library.DefaultFlag("nightOnlyInDark") ?? false;

    bool KeepColorPages => Own?.KeepColorPages ?? library.DefaultFlag("keepColorPages") ?? true;

    /// <summary>The Night Mode in effect now: "Only in Dark Mode" turns it off while Windows is light.</summary>
    string ActiveNightMode => NightOnlyInDark && !SystemDark ? "off" : NightMode;

    static readonly Windows.UI.ViewManagement.UISettings uiSettings = new();
    static bool SystemDark => uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background).R < 128;

    PageCrop? Crop => editingCrop ?? Own?.Crop;

    bool Landscape => root.ActualWidth >= root.ActualHeight;

    string LayoutNow => Landscape
        ? Own?.LandscapeLayout ?? library.Default("landscapeLayout") ?? "double"
        : Own?.PortraitLayout ?? library.Default("portraitLayout") ?? "single";

    bool TwoPage => LayoutNow == "double";

    int CurrentPage => spreads.Count > 0 && current < spreads.Count && spreads[current].Count > 0 ? spreads[current][0].Page : 0;

    // MARK: Layout & Rendering

    void Relayout(int? keepPage = null)
    {
        if (source is null) return;
        var page = keepPage ?? CurrentPage;
        rightToLeft = Direction == "rtl";
        (hidden, joined, alone) = SpreadLayout.Table(book.Record?.PageTable, source.PageCount);
        spreads = BuildSpreads();
        sides = SpreadLayout.PageSides(source.PageCount, rightToLeft, IsWide, hidden, joined, alone);
        current = SpreadLayout.SpreadIndex(page, spreads);
        laidOutWith = LayoutKey;
        ApplyPageBackground(CurrentPage);
        _ = ShowAsync();
    }

    List<List<DisplayPage>> BuildSpreads()
    {
        if (source is null) return [];
        var split = SplitDoublePages;
        var pages = SpreadLayout.DisplayPages(source.PageCount, rightToLeft, p => split && p > 0 && IsWide(p))
            .Where(p => !hidden.Contains(p.Page)).ToList();
        return SpreadLayout.Spreads(pages, TwoPage, IsWide, joined, alone);
    }

    static string Describe(List<List<DisplayPage>> list) => string.Join(" ", list.Select(s => string.Join("+", s)));

    string LayoutKey => string.Join("|", Direction, Fit, Background, BindingShadow, SplitDoublePages, PageLookKey, LayoutNow,
        Own?.UpdatedAt, book.Record?.PageTable?.UpdatedAt);

    bool IsWide(int page) => sizes.TryGetValue(page, out var s) && s.Width > s.Height * 1.1;

    void Step(int by)
    {
        if (spreads.Count == 0) return;
        if (chromeShown) SetChrome(false);
        if (by > 0 && current == spreads.Count - 1) { ShowEnd(); return; }
        GoTo(current + by, fromEnd: by < 0, dismissChrome: true);
    }

    void GoTo(int index, bool fromEnd = false, bool dismissChrome = true)
    {
        if (spreads.Count == 0) return;
        if (dismissChrome && chromeShown) SetChrome(false);
        index = Math.Clamp(index, 0, spreads.Count - 1);
        HideEnd();
        if (index == current) return;
        current = index;
        startAtEnd = fromEnd;
        _ = ShowAsync();
        saveSoon.Stop();
        saveSoon.Start();
    }

    readonly record struct Piece(int Page, Rect Source, double? Fold);

    List<Piece> Pieces(List<DisplayPage> spread)
    {
        var pages = spread;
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
            var shownRect = new Rect(
                region.X + c[0] * region.Width,
                region.Y + c[1] * region.Height,
                Math.Max(0.01, c[2] * region.Width),
                Math.Max(0.01, c[3] * region.Height));
            double? fold = p.Half == DisplayPage.Part.Whole && side == PageSide.Both ? (0.5 - shownRect.X) / shownRect.Width : null;
            result.Add(new Piece(p.Page, shownRect, fold));
        }
        if (rightToLeft) result.Reverse();
        return result;
    }

    async Task ShowAsync()
    {
        if (source is null || spreads.Count == 0) return;
        var shownIndex = current;
        var spread = spreads[shownIndex];
        var images = new Dictionary<int, ImageSource?>();
        foreach (var p in spread) images[p.Page] = await ImageAsync(p.Page);
        if (shownIndex != current) return;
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

        stageWidth = x;
        stageHeight = height;
        if (startAtEnd) { offsetX = rightToLeft ? 0 : double.MaxValue; offsetY = double.MaxValue; }
        else { offsetX = rightToLeft ? double.MaxValue : 0; offsetY = 0; }
        startAtEnd = false;
        PlaceStage();
        ApplyPageBackground(spread[0].Page);
        UpdateBar();
        NoteReading();
        Prefetch();
    }

    static Grid PieceView(Piece piece, ImageSource? image, double width, double height, double extra)
    {
        var shownWidth = width + extra;
        var view = new Grid
        {
            Width = shownWidth,
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, shownWidth, height) },
        };
        var fullWidth = width / piece.Source.Width;
        var fullHeight = height / piece.Source.Height;
        view.Children.Add(new Image
        {
            Source = image,
            Stretch = Stretch.Fill,
            Width = fullWidth,
            Height = fullHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-piece.Source.X * fullWidth, -piece.Source.Y * fullHeight, 0, 0),
        });
        return view;
    }

    static Rectangle BindingShade(double strength)
    {
        var peak = Math.Min(1, strength) * 0.14;
        double[] alphas = [0, 0.04, 0.14, 0.4, 0.75, 1, 0.75, 0.4, 0.14, 0.04, 0];
        double[] stops = [0, 0.2, 0.33, 0.42, 0.47, 0.5, 0.53, 0.58, 0.67, 0.8, 1];
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var i = 0; i < alphas.Length; i++)
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)Math.Round(255 * alphas[i] * peak), 0, 0, 0), Offset = stops[i] });
        return new Rectangle
        {
            Fill = brush,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    void ApplyPageBackground(int page)
    {
        var bg = BackgroundColor(page);
        root.Background = Look.Brush(bg);
    }

    Color BackgroundColor(int page) => Background switch
    {
        "white" => ActiveNightMode == "invert" ? Colors.Black : Colors.White,
        var hex when hex.Length == 7 && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb) =>
            Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb),
        "gray" => Color.FromArgb(255, 0x6E, 0x6E, 0x73),
        "dynamic" => edgeColors.TryGetValue(page, out var color) ? color : Colors.Black,
        _ => Colors.Black,
    };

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

    void Scroll(int by, bool wheel)
    {
        var vw = root.ActualWidth;
        var vh = root.ActualHeight;
        var step = wheel ? 0.25 : 0.85;
        if (stageHeight > vh + 1)
        {
            var max = stageHeight - vh;
            if (by > 0 ? offsetY < max - 0.5 : offsetY > 0.5) { PanBy(0, by * vh * step); return; }
        }
        else if (stageWidth > vw + 1)
        {
            var max = stageWidth - vw;
            var dx = (rightToLeft ? -by : by) * vw * step;
            if (dx > 0 ? offsetX < max - 0.5 : offsetX > 0.5) { PanBy(dx, 0); return; }
        }
        Step(by);
    }

    // MARK: Page Decoding & Invert Filter

    /// <summary>The Night Mode pages are decoded with; a change (here or synced) clears the page cache.</summary>
    string PageLookKey => $"{ActiveNightMode}|{KeepColorPages}";
    string? cachedLook;

    async Task<ImageSource?> ImageAsync(int page)
    {
        var look = PageLookKey;
        if (cachedLook != look) { cache.Clear(); cachedLook = look; }
        if (cache.TryGetValue(page, out var cached)) return cached;
        var bytes = source is null ? null : await source.PageAsync(page);
        if (bytes is null) return null;

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);

        ImageSource result;
        int w, h;
        try
        {
            if (Background == "dynamic" && !edgeColors.ContainsKey(page))
            {
                edgeColors[page] = await EdgeColorAsync(stream);
                stream.Seek(0);
            }

            var night = ActiveNightMode;
            if (PageFilter.Changes(night))
            {
                var decoder = await BitmapDecoder.CreateAsync(stream);
                w = (int)decoder.OrientedPixelWidth;
                h = (int)decoder.OrientedPixelHeight;
                var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                var pixels = data.DetachPixelData();
                var keepColor = KeepColorPages;
                await Task.Run(() => PageFilter.Apply(pixels, night, keepColor));
                var wb = new WriteableBitmap(Math.Max(1, w), Math.Max(1, h));
                using (var pxStream = wb.PixelBuffer.AsStream())
                    await pxStream.WriteAsync(pixels, 0, pixels.Length);
                result = wb;
            }
            else
            {
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                w = bitmap.PixelWidth;
                h = bitmap.PixelHeight;
                result = bitmap;
            }
        }
        catch (Exception)
        {
            return null;
        }

        sizes[page] = (w, h);
        if (cachedLook != look) return result;
        cache[page] = result;
        if (cache.Count > 12)
        {
            var near = CurrentPage;
            foreach (var far in cache.Keys.OrderByDescending(k => Math.Abs(k - near)).Take(cache.Count - 12).ToList())
                cache.Remove(far);
        }
        return result;
    }

    static async Task<Color> EdgeColorAsync(IRandomAccessStream stream)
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
        return n == 0 ? Colors.Black : Color.FromArgb(255, (byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    void Prefetch()
    {
        var shownIndex = current;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            foreach (var index in new[] { shownIndex + 1, shownIndex + 2, shownIndex - 1 })
            {
                if (index < 0 || index >= spreads.Count || shownIndex != current) continue;
                foreach (var p in spreads[index]) await ImageAsync(p.Page);
            }
        });
    }

    // MARK: Keyboard & Sync

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            if (PanelOpen) ClosePanels();
            else if (infoOverlay.Visibility == Visibility.Visible) CloseInfoModal();
            else if (cropPanel.Visibility == Visibility.Visible) CancelCrop();
            else if (endPanel.Visibility == Visibility.Visible) HideEnd();
            else if (chromeShown) SetChrome(false);
            else if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
            else Close();
            e.Handled = true;
            return;
        }
        if (PanelOpen || infoOverlay.Visibility == Visibility.Visible) return;

        var forward = rightToLeft ? VirtualKey.Left : VirtualKey.Right;
        var back = rightToLeft ? VirtualKey.Right : VirtualKey.Left;
        if (e.Key == forward || e.Key is VirtualKey.PageDown) Step(1);
        else if (e.Key == back || e.Key is VirtualKey.PageUp or VirtualKey.Back) Step(-1);
        else if (e.Key == VirtualKey.Space) Scroll(IsDown(VirtualKey.Shift) ? -1 : 1, wheel: false);
        else if (e.Key == VirtualKey.Down) Scroll(1, wheel: false);
        else if (e.Key == VirtualKey.Up) Scroll(-1, wheel: false);
        else if (e.Key == VirtualKey.Home) GoTo(0);
        else if (e.Key == VirtualKey.End) GoTo(spreads.Count - 1);
        else if (e.Key == VirtualKey.B) ToggleBookmark();
        else if (e.Key == VirtualKey.T) ShowPageTable();
        else if (e.Key == VirtualKey.I) ShowInfoModal();
        else if (e.Key == VirtualKey.F11 || (e.Key == VirtualKey.Enter && IsDown(VirtualKey.Menu))) ToggleFullScreen();
        else if (e.Key == VirtualKey.W && IsDown(VirtualKey.Control)) Close();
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
        UpdateBar();
    }

    void OnLibraryChanged(bool structural, IReadOnlyCollection<LibraryBook> changed)
    {
        if (!changed.Contains(book)) return;
        if (laidOutWith != LayoutKey) Relayout();
        else UpdateBar();
        OfferHandOff();
    }

    void SaveProgress()
    {
        if (source is null || spreads.Count == 0 || current == savedSpread) return;
        savedSpread = current;
        var page = spreads[current][0].Page;
        var finished = current == spreads.Count - 1;
        try
        {
            library.SaveProgress(book, page, source.PageCount, finished);
            if (book.Latest is { } latest) handledProgress = latest.Progress.UpdatedAt;
        }
        catch (IOException)
        {
            savedSpread = -1;
        }
    }
}
