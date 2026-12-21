using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace KomaReader.App;

/// <summary>
/// Compare (from Image Adjustments), as the iPad's CompareView: the pages on screen with their
/// adjustments, and the original while you press and hold, so you can see what the adjustments
/// do. Ctrl+wheel zooms; Done (or Esc) goes back.
/// </summary>
public sealed partial class ReaderWindow
{
    readonly Grid compareOverlay = new() { Visibility = Visibility.Collapsed };
    readonly ScrollViewer compareScroller = new()
    {
        ZoomMode = ZoomMode.Enabled,
        MinZoomFactor = 1,
        MaxZoomFactor = 5,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Auto,
        VerticalScrollMode = ScrollMode.Auto,
    };
    readonly Grid comparePages = new();
    Grid? compareAdjusted, compareOriginal;
    readonly TextBlock compareLabel = new() { Text = "Adjusted", FontSize = 13.5, FontWeight = FontWeights.SemiBold, FontFamily = Look.Font, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock compareHint = new() { Text = "Press and hold to see the original. Ctrl+wheel to zoom.", FontSize = 12.5, FontWeight = FontWeights.Medium, FontFamily = Look.Font, VerticalAlignment = VerticalAlignment.Center };
    Border compareLabelPill = null!, compareHintPill = null!, compareDonePill = null!;
    Button compareDone = null!;
    bool showingOriginal;

    void BuildCompare()
    {
        var p = chromePalette;
        compareScroller.Content = comparePages;
        compareOverlay.Children.Add(compareScroller);

        compareLabelPill = Look.Pill(compareLabel, p, 36, 14);
        compareLabelPill.HorizontalAlignment = HorizontalAlignment.Left;
        compareLabelPill.VerticalAlignment = VerticalAlignment.Top;
        compareLabelPill.Margin = new Thickness(20, 14, 0, 0);
        compareLabelPill.IsHitTestVisible = false;
        compareOverlay.Children.Add(compareLabelPill);

        compareDone = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = new TextBlock { Text = "Done", FontSize = 13.5, FontWeight = FontWeights.SemiBold, FontFamily = Look.Font },
            Padding = new Thickness(16, 0, 16, 0),
            Height = 36,
            Background = Look.Brush(Colors.Transparent),
        };
        compareDone.Click += (_, _) => EndCompare();
        compareDonePill = Look.Pill(compareDone, p, 36, 2);
        compareDonePill.HorizontalAlignment = HorizontalAlignment.Right;
        compareDonePill.VerticalAlignment = VerticalAlignment.Top;
        compareDonePill.Margin = new Thickness(0, 14, 20, 0);
        compareOverlay.Children.Add(compareDonePill);

        compareHintPill = Look.Pill(compareHint, p, 34, 14);
        compareHintPill.HorizontalAlignment = HorizontalAlignment.Center;
        compareHintPill.VerticalAlignment = VerticalAlignment.Bottom;
        compareHintPill.Margin = new Thickness(0, 0, 0, 20);
        compareHintPill.IsHitTestVisible = false;
        compareOverlay.Children.Add(compareHintPill);

        // Hold for the original, let go for the adjusted page again. Zoom stays put between the two.
        compareScroller.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(compareScroller).Properties.IsLeftButtonPressed) return;
            ShowOriginal(true);
        }), handledEventsToo: true);
        compareScroller.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => ShowOriginal(false)), handledEventsToo: true);
        compareScroller.PointerCaptureLost += (_, _) => ShowOriginal(false);
        compareScroller.PointerExited += (_, _) => ShowOriginal(false);
        root.Children.Add(compareOverlay);
    }

    void PaintCompare()
    {
        var p = chromePalette;
        foreach (var pill in new[] { compareLabelPill, compareHintPill, compareDonePill }) Look.PaintReaderPill(pill, p);
        compareLabel.Foreground = Look.Brush(p.Text);
        compareHint.Foreground = Look.Brush(p.Text);
        if (compareDone.Content is TextBlock done) done.Foreground = Look.Brush(p.Text);
    }

    void ShowOriginal(bool original)
    {
        if (showingOriginal == original || compareOriginal is null || compareAdjusted is null) return;
        showingOriginal = original;
        compareOriginal.Visibility = original ? Visibility.Visible : Visibility.Collapsed;
        compareAdjusted.Visibility = original ? Visibility.Collapsed : Visibility.Visible;
        compareLabel.Text = original ? "Original" : "Adjusted";
        compareHintPill.Opacity = original ? 0 : 1;
    }

    async void ShowCompare()
    {
        if (source is null || spreads.Count == 0) return;
        SetChrome(false);
        HideEnd();
        PaintCompare();
        showingOriginal = false;
        compareLabel.Text = "Adjusted";
        compareHintPill.Opacity = 1;
        compareOverlay.Background = Look.Brush(BackgroundColor(CurrentPage));
        comparePages.Children.Clear();
        compareOverlay.Visibility = Visibility.Visible;
        root.Focus(FocusState.Programmatic);

        var spread = spreads[current];
        var pieces = Pieces(spread);
        var adjusted = new Dictionary<int, ImageSource?>();
        var original = new Dictionary<int, ImageSource?>();
        foreach (var page in spread.Select(d => d.Page).Distinct())
        {
            adjusted[page] = await ImageAsync(page);
            original[page] = await OriginalImageAsync(page);
        }
        if (compareOverlay.Visibility != Visibility.Visible) return;
        compareAdjusted = SpreadView(pieces, adjusted);
        compareOriginal = SpreadView(pieces, original);
        compareOriginal.Visibility = Visibility.Collapsed;
        comparePages.Children.Clear();
        comparePages.Children.Add(compareAdjusted);
        comparePages.Children.Add(compareOriginal);
        compareScroller.ChangeView(0, 0, 1, disableAnimation: true);
    }

    /// <summary>The spread fitted to the window, side by side (as on screen at Fit Screen).</summary>
    Grid SpreadView(List<Piece> pieces, Dictionary<int, ImageSource?> images)
    {
        var vw = Math.Max(1, root.ActualWidth);
        var vh = Math.Max(1, root.ActualHeight);
        var aspects = pieces.Select(p => sizes.TryGetValue(p.Page, out var s) && s.Height > 0
            ? s.Width * p.Source.Width / (s.Height * p.Source.Height) : 0.7).ToList();
        var total = Math.Max(0.01, aspects.Sum());
        var height = Math.Min(vh, vw / total);
        var grid = new Grid { Width = vw, Height = vh };
        var x = (vw - height * total) / 2;
        for (var i = 0; i < pieces.Count; i++)
        {
            var width = height * aspects[i];
            var (view, _) = PieceView(pieces[i], images.GetValueOrDefault(pieces[i].Page), width, height, i < pieces.Count - 1 ? 1 : 0);
            view.Margin = new Thickness(x, (vh - height) / 2, 0, 0);
            grid.Children.Add(view);
            x += width;
        }
        return grid;
    }

    /// <summary>A page as it is in the book, without the adjustments.</summary>
    async Task<ImageSource?> OriginalImageAsync(int page)
    {
        if (source is null || await source.PageAsync(page) is not { } bytes) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    void EndCompare()
    {
        compareOverlay.Visibility = Visibility.Collapsed;
        comparePages.Children.Clear();
        compareAdjusted = compareOriginal = null;
        root.Focus(FocusState.Programmatic);
    }
}
