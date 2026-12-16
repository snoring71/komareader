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
using Windows.System;

namespace KomaReader.App;

/// <summary>
/// A book in its own window. Arrow keys, Page Up/Down, Space, the mouse wheel and clicks on the
/// left or right half turn pages (following the book's reading direction); Home and End go to
/// the first and last page; F11 or double-click toggles full screen; Esc leaves full screen,
/// then closes. Moving the mouse shows the page bar.
/// </summary>
public sealed class ReaderWindow : Window
{
    static readonly Dictionary<string, ReaderWindow> Open = [];

    readonly Library library;
    readonly LibraryBook book;
    BookSource? source;
    readonly Grid root = new() { Background = new SolidColorBrush(Colors.Black), IsTabStop = true };
    readonly Image leftImage = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Right };
    readonly Image rightImage = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Image singleImage = new() { Stretch = Stretch.Uniform };
    readonly Grid pageBar = new() { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(24, 12, 24, 16), Opacity = 0 };
    readonly Slider slider = new() { Minimum = 1, StepFrequency = 1 };
    readonly TextBlock pageLabel = new() { Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    readonly DispatcherTimer hideBar = new() { Interval = TimeSpan.FromSeconds(2.5) };
    readonly DispatcherTimer saveSoon = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly Dictionary<int, (int Width, int Height)> sizes = [];
    readonly Dictionary<int, BitmapImage> cache = [];
    List<List<DisplayPage>> spreads = [];
    HashSet<int> hidden = [], joined = [], alone = [];
    int current;
    bool rightToLeft, updatingSlider;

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

    bool isActive, clickActivated;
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

        var spread = new Grid();
        spread.ColumnDefinitions.Add(new ColumnDefinition());
        spread.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(rightImage, 1);
        spread.Children.Add(leftImage);
        spread.Children.Add(rightImage);
        root.Children.Add(spread);
        root.Children.Add(singleImage);

        pageBar.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xC0, 0x10, 0x10, 0x10));
        pageBar.ColumnDefinitions.Add(new ColumnDefinition());
        pageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pageLabel, 1);
        pageBar.Children.Add(slider);
        pageBar.Children.Add(pageLabel);
        root.Children.Add(pageBar);
        Content = root;

        slider.ValueChanged += (_, e) =>
        {
            if (updatingSlider) return;
            var page = (int)e.NewValue - 1;
            if (rightToLeft) page = (source?.PageCount ?? 1) - 1 - page;
            GoTo(SpreadLayout.SpreadIndex(page, spreads));
        };
        root.KeyDown += OnKey;
        root.PointerWheelChanged += (_, e) =>
        {
            var delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
            Step(delta < 0 ? 1 : -1);
            e.Handled = true;
        };
        // A click that brings the window to the front only activates it; it doesn't turn the page.
        // Windows activates the window just before the press arrives.
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
            clickActivated = !isActive || DateTime.UtcNow - activatedAt < TimeSpan.FromMilliseconds(300)), handledEventsToo: true);
        root.Tapped += (_, e) =>
        {
            if (clickActivated) { clickActivated = false; return; }
            if (e.OriginalSource is DependencyObject d && IsInPageBar(d)) return;
            var x = e.GetPosition(root).X;
            var leftHalf = x < root.ActualWidth / 2;
            Step(leftHalf == rightToLeft ? 1 : -1);
            root.Focus(FocusState.Programmatic);
        };
        root.PointerMoved += (_, _) => ShowBar();
        root.SizeChanged += (_, _) => Relayout();
        hideBar.Tick += (_, _) => { hideBar.Stop(); pageBar.Opacity = 0; };
        saveSoon.Tick += (_, _) => { saveSoon.Stop(); SaveProgress(); };
        Closed += (_, _) =>
        {
            SaveProgress();
            Open.Remove(book.BookId);
            source?.Dispose();
        };
        Activated += (_, e) =>
        {
            isActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!isActive) return;
            activatedAt = DateTime.UtcNow;
            root.Focus(FocusState.Programmatic);
        };
        _ = LoadAsync();
    }

    bool IsInPageBar(DependencyObject d)
    {
        for (var node = d; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node == pageBar) return true;
        return false;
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
        var options = book.Record?.ReaderOptions;
        var direction = options?.Direction ?? book.Record?.Online?.Values?.RightToLeft switch { true => "rtl", _ => null }
            ?? library.Default("direction") ?? book.Record?.ReaderSettings?.Direction ?? "ltr";
        rightToLeft = direction == "rtl";
        (hidden, joined, alone) = SpreadLayout.Table(book.Record?.PageTable, source.PageCount);
        slider.Maximum = Math.Max(1, source.PageCount);
        slider.FlowDirection = FlowDirection.LeftToRight;

        // Open where any device left off: the newest position; a finished book opens on its last page.
        var start = 0;
        if (book.Latest is { } latest)
            start = latest.Progress.Finished ? source.PageCount - 1 : Math.Clamp(latest.Progress.Page, 0, source.PageCount - 1);
        Relayout(start);
    }

    bool TwoPage
    {
        get
        {
            var options = book.Record?.ReaderOptions;
            var landscape = root.ActualWidth >= root.ActualHeight;
            var layout = landscape
                ? options?.LandscapeLayout ?? library.Default("landscapeLayout") ?? "double"
                : options?.PortraitLayout ?? library.Default("portraitLayout") ?? "single";
            return layout == "double";
        }
    }

    void Relayout(int? keepPage = null)
    {
        if (source is null) return;
        var page = keepPage ?? (current < spreads.Count ? spreads[current][0].Page : 0);
        var pages = Enumerable.Range(0, source.PageCount).Where(p => !hidden.Contains(p)).Select(p => new DisplayPage(p)).ToList();
        spreads = SpreadLayout.Spreads(pages, TwoPage, IsWide, joined, alone);
        current = SpreadLayout.SpreadIndex(page, spreads);
        _ = ShowAsync();
    }

    /// <summary>Wider than 1.1 times its height: a page that already holds a whole spread.</summary>
    bool IsWide(int page) => sizes.TryGetValue(page, out var s) && s.Width > s.Height * 1.1;

    void Step(int by) => GoTo(current + by);

    void GoTo(int index)
    {
        if (spreads.Count == 0) return;
        index = Math.Clamp(index, 0, spreads.Count - 1);
        if (index == current) return;
        current = index;
        _ = ShowAsync();
        saveSoon.Stop();
        saveSoon.Start();
    }

    async Task ShowAsync()
    {
        if (source is null || spreads.Count == 0) return;
        var shown = current;
        var spread = spreads[shown];
        var images = new List<BitmapImage?>();
        foreach (var p in spread) images.Add(await ImageAsync(p.Page));
        if (shown != current) return;
        // A page measured for the first time may turn out to be a spread: lay out again.
        var wideNow = spread.Count == 2 && spread.Any(p => IsWide(p.Page));
        if (wideNow) { Relayout(spread[0].Page); return; }

        if (spread.Count == 1)
        {
            singleImage.Source = images[0];
            leftImage.Source = rightImage.Source = null;
        }
        else
        {
            singleImage.Source = null;
            // The first page in reading order goes on the right in right-to-left books.
            leftImage.Source = rightToLeft ? images[1] : images[0];
            rightImage.Source = rightToLeft ? images[0] : images[1];
        }
        UpdateBar();
        Prefetch();
    }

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

    void UpdateBar()
    {
        if (source is null) return;
        var first = spreads[current].Min(p => p.Page);
        var last = spreads[current].Max(p => p.Page);
        updatingSlider = true;
        slider.Value = rightToLeft ? source.PageCount - first : first + 1;
        updatingSlider = false;
        pageLabel.Text = first == last ? $"{first + 1} of {source.PageCount}" : $"{first + 1}–{last + 1} of {source.PageCount}";
    }

    void ShowBar()
    {
        pageBar.Opacity = 1;
        hideBar.Stop();
        hideBar.Start();
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var forward = rightToLeft ? VirtualKey.Left : VirtualKey.Right;
        var back = rightToLeft ? VirtualKey.Right : VirtualKey.Left;
        if (e.Key == forward || e.Key is VirtualKey.PageDown or VirtualKey.Space or VirtualKey.Down) Step(1);
        else if (e.Key == back || e.Key is VirtualKey.PageUp or VirtualKey.Back or VirtualKey.Up) Step(-1);
        else if (e.Key == VirtualKey.Home) GoTo(0);
        else if (e.Key == VirtualKey.End) GoTo(spreads.Count - 1);
        else if (e.Key == VirtualKey.F11 || (e.Key == VirtualKey.Enter && IsDown(VirtualKey.Menu))) ToggleFullScreen();
        else if (e.Key == VirtualKey.Escape)
        {
            if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
            else Close();
        }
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
    }

    int savedSpread = -1;

    void SaveProgress()
    {
        if (source is null || spreads.Count == 0 || current == savedSpread) return;
        savedSpread = current;
        var page = spreads[current][0].Page;
        var finished = current == spreads.Count - 1;
        try
        {
            library.SaveProgress(book, page, source.PageCount, finished);
        }
        catch (IOException)
        {
            // iCloud may be holding the file; the next page turn tries again.
            savedSpread = -1;
        }
    }
}
