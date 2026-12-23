using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
    /// <summary>
    /// Runs from the first page turn not saved yet. The place is saved at most every half minute
    /// while reading, and at once when the last page is reached or the window is left or closed.
    /// </summary>
    readonly DispatcherTimer saveSoon = new();
    static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SaveEnd = TimeSpan.FromSeconds(1);
    /// <summary>When the page on screen was turned to: what its progress is dated, however much later it is saved.</summary>
    DateTimeOffset turnedAt;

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

    /// <summary>The library the book was opened from: All Libraries, or the same as <see cref="library"/>.</summary>
    Library shelf;
    /// <summary>The grid or reading list it was opened from, for the next book; null to follow its series.</summary>
    ReadingContext? context;

    /// <summary>
    /// Opens the book, or brings its window forward if it is already open. <paramref name="shelf"/>
    /// is the library on screen; the reader works in the book's own library.
    /// </summary>
    public static void Show(Library shelf, LibraryBook book, ReadingContext? context = null)
    {
        if (Open.TryGetValue(book.BookId, out var existing))
        {
            existing.shelf = shelf;
            existing.context = context;
            existing.Activate();
            existing.AppWindow.MoveInZOrderAtTop();
            return;
        }
        var window = new ReaderWindow(shelf, book, context);
        Open[book.BookId] = window;
        window.Activate();
        window.AppWindow.MoveInZOrderAtTop();
    }

    ReaderWindow(Library shelf, LibraryBook book, ReadingContext? context)
    {
        library = shelf.Own(book);
        this.shelf = shelf;
        this.context = context;
        this.book = book;
        Title = book.Title;
        AppWindow.Resize(new SizeInt32(1440, 980));
        root.RequestedTheme = Themes.Requested(library.Settings);

        canvas.Children.Add(stage);
        root.Children.Add(canvas);
        BuildChrome();
        BuildOverlays();
        BuildLoupe();
        PaintChrome();
        Content = root;

        root.KeyDown += OnKey;
        root.KeyUp += (_, e) => { if (e.Key == VirtualKey.Z) HideLoupe(); };
        previewRender.Tick += (_, _) => { previewRender.Stop(); _ = ShowAsync(); };
        root.PointerWheelChanged += (_, e) =>
        {
            if (OverlayOpen) return;
            var delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
            if (IsDown(VirtualKey.Control)) ZoomBy(delta > 0 ? ZoomStep : 1 / ZoomStep, e.GetCurrentPoint(root).Position);
            else Scroll(delta < 0 ? 1 : -1, wheel: true);
            e.Handled = true;
        };
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            clickActivated = !isActive || DateTime.UtcNow - activatedAt < TimeSpan.FromMilliseconds(300);
            dragged = false;
            dragFrom = !OverlayOpen && CanPan && e.GetCurrentPoint(root).Properties.IsLeftButtonPressed ? e.GetCurrentPoint(root).Position : null;
        }), handledEventsToo: true);
        root.PointerMoved += (_, e) =>
        {
            pointer = e.GetCurrentPoint(root).Position;
            if (loupe.Visibility == Visibility.Visible) MoveLoupe();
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
            if (OverlayOpen || e.OriginalSource is DependencyObject d && IsInChrome(d)) return;
            var x = e.GetPosition(root).X;
            var leftHalf = x < root.ActualWidth / 2;
            Step(leftHalf == rightToLeft ? 1 : -1);
            root.Focus(FocusState.Programmatic);
        };
        root.RightTapped += (_, e) =>
        {
            if (OverlayOpen) return;
            ToggleChrome();
            e.Handled = true;
        };
        root.SizeChanged += (_, _) => Relayout();
        saveSoon.Tick += (_, _) => SaveProgress();
        library.Changed += OnLibraryChanged;
        Look.ThemeChanged += OnThemePreferenceChanged;
        Closed += (_, _) =>
        {
            Look.ThemeChanged -= OnThemePreferenceChanged;
            library.Changed -= OnLibraryChanged;
            SaveProgress();
            library.FlushSaves(book);
            checkpoint.Stop();
            EndReading();
            Open.Remove(book.BookId);
            source?.Dispose();
            // Decoded pages are big, and Windows can be slow to let go of a closed window.
            closed = true;
            cache.Clear();
            thumbs.Clear();
            thumbOrder.Clear();
        };
        Activated += (_, e) =>
        {
            isActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!isActive)
            {
                HideLoupe();
                EndReading();
                // Going to another window, or another device: this one's place should be there.
                if (saveSoon.IsEnabled) SaveProgress();
                library.FlushSaves(book);
                return;
            }
            activatedAt = DateTime.UtcNow;
            NoteReading(resumed: true);
            // Windows may have turned dark or light meanwhile ("Only in Dark Mode").
            if (source is not null && laidOutWith != LayoutKey) Relayout();
            if (!OverlayOpen) root.Focus(FocusState.Programmatic);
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

    void OnThemePreferenceChanged()
    {
        root.RequestedTheme = Themes.Requested(library.Settings);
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
        AutoTrim, PageEdges, Own?.UpdatedAt, book.Record?.PageTable?.UpdatedAt);

    bool IsWide(int page) => sizes.TryGetValue(page, out var s) && s.Width > s.Height * 1.1;

    void Step(int by)
    {
        if (spreads.Count == 0) return;
        if (chromeShown) SetChrome(false);
        if (by > 0 && current == spreads.Count - 1) { ShowEnd(); return; }
        // A click, a key or the wheel turns the page in the book's Page Turn style.
        if (current + by >= 0 && current + by < spreads.Count) turnBy = by;
        GoTo(current + by, fromEnd: by < 0, dismissChrome: true);
    }

    void GoTo(int index, bool fromEnd = false, bool dismissChrome = true)
    {
        if (spreads.Count == 0) return;
        if (dismissChrome && chromeShown) SetChrome(false);
        index = Math.Clamp(index, 0, spreads.Count - 1);
        HideEnd();
        if (index == current) { turnBy = 0; return; }
        current = index;
        // Each page opens at its fitted size, as on the iPad.
        zoom = 1;
        zoomAnchor = null;
        startAtEnd = fromEnd;
        _ = ShowAsync();
        turnedAt = DateTimeOffset.UtcNow;
        var atEnd = current == spreads.Count - 1;
        if (atEnd) saveSoon.Stop();
        if (saveSoon.IsEnabled) return;
        saveSoon.Interval = atEnd ? SaveEnd : SaveEvery;
        saveSoon.Start();
    }

    readonly record struct Piece(int Page, Rect Source, double? Fold);

    /// <summary>Auto Trim's measured crop for each page (null: nothing to trim), from the page as decoded.</summary>
    readonly Dictionary<int, double[]?> trims = [];

    /// <summary>Whether a piece is trimmed automatically: Auto Trim is on, the book has no crop of its own, and the piece is a whole page (not half of a double page, nor a double page shown whole, whose fold would move).</summary>
    bool TrimsPiece(DisplayPage p, PageSide side) =>
        AutoTrim && (Crop is null || Crop.IsNone) && p.Half == DisplayPage.Part.Whole && side != PageSide.Both;

    List<Piece> Pieces(List<DisplayPage> spread)
    {
        var pages = spread;
        if (pages.Count == 2 && pages[0].Page == pages[1].Page && pages[0].IsHalf && pages[1].IsHalf)
            pages = [new DisplayPage(pages[0].Page)];
        var crop = Crop;
        var result = new List<Piece>();
        var trimmed = new List<(int Index, double[]? Trim)>();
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
            if (TrimsPiece(p, side))
            {
                var trim = trims.GetValueOrDefault(p.Page);
                trimmed.Add((result.Count, trim));
                if (trim is not null) c = trim;
            }
            var shownRect = new Rect(
                region.X + c[0] * region.Width,
                region.Y + c[1] * region.Height,
                Math.Max(0.01, c[2] * region.Width),
                Math.Max(0.01, c[3] * region.Height));
            double? fold = p.Half == DisplayPage.Part.Whole && side == PageSide.Both ? (0.5 - shownRect.X) / shownRect.Width : null;
            result.Add(new Piece(p.Page, shownRect, fold));
        }
        // Two pages side by side keep the same top and bottom, so they still line up: both
        // trimmed share the smaller trim; beside an untrimmed page only the sides are trimmed.
        if (result.Count == 2 && trimmed.Count > 0)
        {
            if (trimmed.Count == 2)
            {
                var top = Math.Min(result[0].Source.Y, result[1].Source.Y);
                var bottom = Math.Max(result[0].Source.Y + result[0].Source.Height, result[1].Source.Y + result[1].Source.Height);
                for (var i = 0; i < 2; i++) result[i] = result[i] with { Source = new Rect(result[i].Source.X, top, result[i].Source.Width, bottom - top) };
            }
            else if (trimmed[0].Trim is not null)
            {
                var i = trimmed[0].Index;
                result[i] = result[i] with { Source = new Rect(result[i].Source.X, 0, result[i].Source.Width, 1) };
            }
        }
        if (rightToLeft) result.Reverse();
        return result;
    }

    int renderGeneration;

    /// <summary>Any panel over the pages that takes clicks and keys: Page Overview, Book Info, Crop Pages or Compare.</summary>
    bool OverlayOpen => PanelOpen || Fade.IsShown(infoOverlay)
        || cropEditor.Visibility == Visibility.Visible || compareOverlay.Visibility == Visibility.Visible;

    /// <summary>The direction of the page turn to animate (a click, key or the wheel), or 0.</summary>
    int turnBy;
    Grid? outgoing;
    Storyboard? turnAnimation;

    /// <summary>Per piece on screen: its image and the size it is drawn at, for Sharper Scaling.</summary>
    readonly List<(int Page, Image Image, double Width, double Height)> shownImages = [];

    /// <summary>The widest the page edges get, as on the iPad.</summary>
    const double EdgeMax = 12;

    async Task ShowAsync()
    {
        if (source is null || spreads.Count == 0) return;
        var shownIndex = current;
        var generation = ++renderGeneration;
        var spread = spreads[shownIndex];
        var images = new Dictionary<int, ImageSource?>();
        foreach (var p in spread) images[p.Page] = await ImageAsync(p.Page);
        // A newer drawing (the next page, a slider moved again) has started meanwhile.
        if (shownIndex != current || generation != renderGeneration) return;
        if (spread.Any(p => !p.IsHalf && IsWide(p.Page)) && Describe(BuildSpreads()) != Describe(spreads))
        {
            Relayout(spread[0].Page);
            return;
        }

        var pieces = Pieces(spread);
        // Room for the page edges on both sides.
        var edgeRoom = PageEdges ? EdgeMax + 2 : 0;
        var vw = Math.Max(1, root.ActualWidth - 2 * edgeRoom);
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
        height *= zoom;

        var turn = turnBy;
        turnBy = 0;
        var oldLeft = Canvas.GetLeft(stage);
        var oldTop = Canvas.GetTop(stage);
        FinishTurnAnimation();
        if (turn != 0 && PageTurn != "instant" && stage.Children.Count > 0)
        {
            // The old page, as it was, to slide or fade out while the new one comes in.
            outgoing = new Grid { IsHitTestVisible = false };
            var old = stage.Children.ToList();
            stage.Children.Clear();
            foreach (var child in old) outgoing.Children.Add(child);
            Canvas.SetLeft(outgoing, oldLeft);
            Canvas.SetTop(outgoing, oldTop);
            canvas.Children.Insert(0, outgoing);
        }

        stage.Children.Clear();
        shownImages.Clear();
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        double Snap(double v) => Math.Round(v * scale) / scale;
        height = Snap(height);
        var x = edgeRoom;
        var frames = new List<(double X, double Width)>();
        for (var i = 0; i < pieces.Count; i++)
        {
            var width = Snap(height * aspects[i]);
            var overlap = i < pieces.Count - 1 ? 1 / scale : 0;
            var (view, image) = PieceView(pieces[i], images.GetValueOrDefault(pieces[i].Page), width, height, overlap);
            view.Margin = new Thickness(x, 0, 0, 0);
            stage.Children.Add(view);
            shownImages.Add((pieces[i].Page, image, image.Width, image.Height));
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
            else if (frames.Count == 1 && pieces[0].Fold is { } fold && fold > 0.1 && fold < 0.9)
            {
                seam = frames[0].X + frames[0].Width * fold;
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

        if (PageEdges && frames.Count > 0)
        {
            // The edges of the pages read (on the side the book opens from) and still to read.
            var progress = spreads.Count > 1 ? (double)shownIndex / (spreads.Count - 1) : 1;
            var read = Math.Max(1.5, Math.Round(progress * EdgeMax));
            var unread = Math.Max(1.5, Math.Round((1 - progress) * EdgeMax));
            var leftWidth = rightToLeft ? unread : read;
            var rightWidth = rightToLeft ? read : unread;
            stage.Children.Add(PageEdgesView(leftWidth, height, right: false, edgeRoom - leftWidth));
            stage.Children.Add(PageEdgesView(rightWidth, height, right: true, x));
        }

        stageWidth = x + edgeRoom;
        stageHeight = height;
        shownLayout = pieces.Select((piece, i) => (piece, images.GetValueOrDefault(piece.Page), frames[i].X, frames[i].Width)).ToList();
        shownLayoutHeight = height;
        layoutVersion++;
        if (zoomAnchor is { } anchor)
        {
            // Zoomed: the point that was under the pointer stays under it.
            offsetX = anchor.Fx * stageWidth - anchor.At.X;
            offsetY = anchor.Fy * stageHeight - anchor.At.Y;
            zoomAnchor = null;
        }
        else if (zoom > 1 && shownIndex == lastShown) { /* Redrawn while zoomed (a setting changed): stay where the reader was. */ }
        else if (startAtEnd) { offsetX = rightToLeft ? 0 : double.MaxValue; offsetY = double.MaxValue; }
        else { offsetX = rightToLeft ? double.MaxValue : 0; offsetY = 0; }
        startAtEnd = false;
        lastShown = shownIndex;
        PlaceStage();
        if (outgoing is not null) StartTurnAnimation(turn);
        ApplyPageBackground(spread[0].Page);
        UpdateBar();
        NoteReading();
        Prefetch();
        if (CurrentLook.SharperScaling) _ = SharpenShownAsync(shownIndex);
    }

    /// <summary>Slides (or fades) the old page out and the new one in, in a fifth of a second (#125, #171).</summary>
    void StartTurnAnimation(int turn)
    {
        if (outgoing is not { } old) return;
        var storyboard = new Storyboard();
        var duration = new Duration(TimeSpan.FromMilliseconds(200));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (PageTurn == "fade")
        {
            stage.Opacity = 0;
            var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = duration };
            Storyboard.SetTarget(fadeIn, stage);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");
            var fadeOut = new DoubleAnimation { From = 1, To = 0, Duration = duration };
            Storyboard.SetTarget(fadeOut, old);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");
            storyboard.Children.Add(fadeIn);
            storyboard.Children.Add(fadeOut);
        }
        else
        {
            // The new page comes in from the right going forward (from the left in manga).
            var distance = root.ActualWidth + 12;
            var sign = (turn > 0) != rightToLeft ? 1 : -1;
            var newShift = new TranslateTransform { X = sign * distance };
            var oldShift = new TranslateTransform();
            stage.RenderTransform = newShift;
            old.RenderTransform = oldShift;
            var slideIn = new DoubleAnimation { From = sign * distance, To = 0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(slideIn, newShift);
            Storyboard.SetTargetProperty(slideIn, "X");
            var slideOut = new DoubleAnimation { From = 0, To = -sign * distance, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(slideOut, oldShift);
            Storyboard.SetTargetProperty(slideOut, "X");
            storyboard.Children.Add(slideIn);
            storyboard.Children.Add(slideOut);
        }
        storyboard.Completed += (_, _) => { if (turnAnimation == storyboard) FinishTurnAnimation(); };
        turnAnimation = storyboard;
        storyboard.Begin();
    }

    /// <summary>Ends a page turn at once (a new turn starts at once, as on the iPad).</summary>
    void FinishTurnAnimation()
    {
        turnAnimation?.Stop();
        turnAnimation = null;
        if (outgoing is not null)
        {
            canvas.Children.Remove(outgoing);
            outgoing.Children.Clear();
            outgoing = null;
        }
        stage.RenderTransform = null;
        stage.Opacity = 1;
    }

    static (Grid View, Image Image) PieceView(Piece piece, ImageSource? image, double width, double height, double extra)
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
        var shown = new Image
        {
            Source = image,
            Stretch = Stretch.Fill,
            Width = fullWidth,
            Height = fullHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-piece.Source.X * fullWidth, -piece.Source.Y * fullHeight, 0, 0),
        };
        view.Children.Add(shown);
        return (view, shown);
    }

    /// <summary>
    /// The stack of page edges beside the page (#126): thin sheets, lighter near the page and
    /// greyer further out, each a little shorter, with a faint gap between them.
    /// </summary>
    static Canvas PageEdgesView(double width, double height, bool right, double x)
    {
        var view = new Canvas
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(x, 0, 0, 0),
        };
        const double pitch = 1.5;
        var count = Math.Max(1, (int)(width / pitch));
        var gap = Look.Brush(Color.FromArgb(0x2E, 0, 0, 0));
        for (var index = 0; index < count; index++)
        {
            // Counted outwards from the page.
            var fraction = (double)index / Math.Max(count, 1);
            var sheetX = right ? index * pitch : width - (index + 1) * pitch;
            var inset = index * 0.35;
            var grey = (byte)Math.Round(255 * (0.92 - 0.22 * fraction));
            var sheet = new Rectangle { Width = pitch, Height = Math.Max(1, height - 2 * inset), Fill = Look.Brush(Color.FromArgb(255, grey, grey, grey)) };
            Canvas.SetLeft(sheet, sheetX);
            Canvas.SetTop(sheet, inset);
            view.Children.Add(sheet);
            var line = new Rectangle { Width = 0.5, Height = Math.Max(1, height - 2 * inset), Fill = gap };
            Canvas.SetLeft(line, right ? sheetX + pitch - 0.5 : sheetX);
            Canvas.SetTop(line, inset);
            view.Children.Add(line);
        }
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

    Color BackgroundColor(int page) => BackgroundColorFor(Background, page);

    Color BackgroundColorFor(string background, int page) => background switch
    {
        "white" => Colors.White,
        "gray" => Color.FromArgb(255, 0x80, 0x80, 0x80),
        "dynamic" => edgeColors.TryGetValue(page, out var color) ? color : Colors.Black,
        _ when ParseHex(background) is { } custom => custom,
        _ => Colors.Black,
    };

    /// <summary>A custom background, <c>#RRGGBB</c>.</summary>
    static Color? ParseHex(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb)
            ? Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : null;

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

    // MARK: Page Decoding & Image Adjustments

    /// <summary>What pages are decoded with; a change (here or synced) clears the page cache.</summary>
    string PageLookKey => CurrentLook.Adjustments.Key + "|" + AutoTrim;
    string? cachedLook;

    /// <summary>
    /// Pages being decoded now, and what for. Turning to a page that is still being decoded ahead
    /// waits for that, instead of decoding it a second time.
    /// </summary>
    readonly Dictionary<int, (string Look, Task<ImageSource?> Image)> decoding = [];
    bool closed;

    /// <summary>The longest a page is decoded at when its pixels are worked on (adjustments, Auto Trim), as the iPad decodes at screen size.</summary>
    int WorkingSize => (int)Math.Clamp(Math.Max(root.ActualWidth, root.ActualHeight) * (root.XamlRoot?.RasterizationScale ?? 1) * 1.25, 2400, 4096);

    /// <summary>
    /// One page's pixels are worked on at a time: each takes a few hundred MB while it runs, and
    /// flipping switches quickly used to start many at once.
    /// </summary>
    readonly SemaphoreSlim pixelGate = new(1, 1);

    Task<ImageSource?> ImageAsync(int page)
    {
        var look = PageLookKey;
        if (cachedLook != look) { cache.Clear(); cachedLook = look; }
        var needsEdge = Background == "dynamic" && !edgeColors.ContainsKey(page);
        if (!needsEdge && cache.TryGetValue(page, out var cached)) return Task.FromResult<ImageSource?>(cached);
        // The page's edge colour is worked out as it is decoded, so a decode without it won't do.
        var wanted = needsEdge ? look + "|edge" : look;
        if (decoding.TryGetValue(page, out var running) && (running.Look == wanted || running.Look == look + "|edge")) return running.Image;
        var image = DecodeOnceAsync(page, look, wanted);
        if (!image.IsCompleted) decoding[page] = (wanted, image);
        return image;
    }

    async Task<ImageSource?> DecodeOnceAsync(int page, string look, string wanted)
    {
        try { return await DecodeAsync(page, look); }
        finally
        {
            if (decoding.TryGetValue(page, out var running) && running.Look == wanted) decoding.Remove(page);
        }
    }

    async Task<ImageSource?> DecodeAsync(int page, string look)
    {
        var bytes = source is null ? null : await source.PageAsync(page);
        if (bytes is null) return null;

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);

        ImageSource? result;
        int w, h;
        var lookNow = CurrentLook;
        var adjustments = lookNow.Adjustments;
        var trim = AutoTrim && (Crop is null || Crop.IsNone) && !trims.ContainsKey(page);
        try
        {
            if (Background == "dynamic" && !edgeColors.ContainsKey(page))
            {
                edgeColors[page] = await EdgeColorAsync(stream);
                stream.Seek(0);
            }

            if (!adjustments.IsNone || trim || lookNow.SharperScaling)
            {
                await pixelGate.WaitAsync();
                try
                {
                    // The look changed while this page waited: a newer drawing wants it another way.
                    if (cachedLook != look || closed) return null;
                    (result, w, h) = await PixelImageAsync(page, stream, adjustments, trim);
                }
                finally { pixelGate.Release(); }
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
        catch (Exception e)
        {
            Log.Error($"Decoding page {page + 1}", e);
            return null;
        }
        if (result is null || closed) return null;

        sizes[page] = (w, h);
        if (cachedLook != look) return result;
        cache[page] = result;
        LimitCache();
        return result;
    }

    /// <summary>The spreads decoded ahead of a turn, by distance from the one on screen: the next two, then the one before.</summary>
    static readonly int[] Ahead = [1, 2, -1];

    void LimitCache()
    {
        var needed = new HashSet<int>();
        foreach (var index in Ahead.Prepend(0).Select(step => current + step))
            if (index >= 0 && index < spreads.Count) needed.UnionWith(spreads[index].Select(p => p.Page));
        var bytes = cache.ToDictionary(c => c.Key, c => c.Value is BitmapSource b ? (long)b.PixelWidth * b.PixelHeight * 4 : 0);
        foreach (var page in PageMemory.ToDrop(bytes, CurrentPage, needed)) cache.Remove(page);
    }

    async Task<(ImageSource? Image, int Width, int Height)> PixelImageAsync(int page, IRandomAccessStream stream, PageAdjustments adjustments, bool trim)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var w = (int)decoder.OrientedPixelWidth;
        var h = (int)decoder.OrientedPixelHeight;
        // Big scans are worked on at about screen size, which is all that shows.
        var limit = WorkingSize;
        var shrink = Math.Min(1, (double)limit / Math.Max(1, Math.Max(w, h)));
        var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
        if (shrink < 1)
        {
            var exifSwapped = decoder.OrientedPixelWidth != decoder.PixelWidth;
            var sw = (uint)Math.Max(1, Math.Round((exifSwapped ? h : w) * shrink));
            var sh = (uint)Math.Max(1, Math.Round((exifSwapped ? w : h) * shrink));
            transform.ScaledWidth = sw;
            transform.ScaledHeight = sh;
        }
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();
        var pw = shrink < 1 ? (int)Math.Max(1, Math.Round(w * shrink)) : w;
        var ph = shrink < 1 ? (int)Math.Max(1, Math.Round(h * shrink)) : h;
        if (pixels.Length < pw * ph * 4) return (null, w, h);
        if (trim) trims[page] = await Task.Run(() => PageFilter.AutoTrim(pixels, pw, ph));
        // Upscale Small Scans: twice the pixels first, so every later step works at the new size.
        if (adjustments.Upscale && await Task.Run(() => PageFilter.Upscale(pixels, pw, ph)) is { } larger)
            (pixels, pw, ph) = larger;
        if (!adjustments.IsNone) await Task.Run(() => PageFilter.Apply(pixels, pw, ph, adjustments, seed: page));
        return (await BitmapFrom(pixels, pw, ph), w, h);
    }

    static async Task<WriteableBitmap> BitmapFrom(byte[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(Math.Max(1, width), Math.Max(1, height));
        using (var pxStream = bitmap.PixelBuffer.AsStream())
            await pxStream.WriteAsync(pixels, 0, Math.Min(pixels.Length, width * height * 4));
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>
    /// Sharper Scaling (#120): resizes each page on screen to exactly its size in pixels with
    /// Lanczos resampling, so Windows doesn't scale it again. Done once per size.
    /// </summary>
    async Task SharpenShownAsync(int shownIndex)
    {
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        foreach (var (page, image, width, height) in shownImages.ToList())
        {
            // The decoded page holds its own pixels, so no second copy is kept for this.
            if (shownIndex != current || !cache.TryGetValue(page, out var decoded) || decoded is not WriteableBitmap px) continue;
            var tw = (int)Math.Round(width * scale);
            var th = (int)Math.Round(height * scale);
            if (tw < 8 || th < 8 || tw > 8192 || th > 8192) continue;
            // Close enough already: nothing to gain.
            if (Math.Abs(px.PixelHeight - th) / (double)th < 0.03) continue;
            var (pixels, pw, ph) = (px.PixelBuffer.ToArray(), px.PixelWidth, px.PixelHeight);
            var scaled = await Task.Run(() => PageFilter.Lanczos(pixels, pw, ph, tw, th));
            if (shownIndex != current || !CurrentLook.SharperScaling) return;
            image.Source = await BitmapFrom(scaled, tw, th);
        }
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
            foreach (var index in Ahead.Select(step => shownIndex + step))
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
            // The same press may already be closing the popover; it must not hide the controls too.
            if (openPopover is not null) Fade.Close(openPopover);
            else if (compareOverlay.Visibility == Visibility.Visible) EndCompare();
            else if (cropEditor.Visibility == Visibility.Visible) CloseCropEditor();
            else if (PanelOpen) ClosePanels();
            else if (Fade.IsShown(infoOverlay)) CloseInfoModal();
            else if (Fade.IsShown(endPanel)) HideEnd();
            else if (chromeShown) SetChrome(false);
            else if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
            else Close();
            e.Handled = true;
            return;
        }
        if (OverlayOpen) return;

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
        else if (IsDown(VirtualKey.Control) && e.Key is VirtualKey.Add or (VirtualKey)187) ZoomBy(ZoomStep, null);
        else if (IsDown(VirtualKey.Control) && e.Key is VirtualKey.Subtract or (VirtualKey)189) ZoomBy(1 / ZoomStep, null);
        else if (IsDown(VirtualKey.Control) && e.Key is VirtualKey.Number0 or VirtualKey.NumberPad0) ZoomBy(1 / zoom, null);
        else if (e.Key == VirtualKey.Z && !IsDown(VirtualKey.Control)) ShowLoupe();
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
        // Book Defaults can change too (settings.json from another device), with no record changed.
        if (laidOutWith != LayoutKey) Relayout();
        if (!changed.Contains(book)) return;
        UpdateBar();
        OfferHandOff();
    }

    void SaveProgress()
    {
        var turned = saveSoon.IsEnabled;
        saveSoon.Stop();
        if (source is null || spreads.Count == 0 || current == savedSpread) return;
        savedSpread = current;
        var page = spreads[current][0].Page;
        var finished = current == spreads.Count - 1;
        try
        {
            library.SaveProgress(book, page, source.PageCount, finished, turned ? turnedAt : null);
            if (book.Latest is { } latest) handledProgress = latest.Progress.UpdatedAt;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            savedSpread = -1;
        }
    }
}
