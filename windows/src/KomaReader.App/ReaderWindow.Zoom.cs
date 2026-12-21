using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Zoom (Ctrl+wheel, Ctrl+plus/minus, Ctrl+0) and the magnifier (hold Z): the PC's stand-ins
/// for the iPad's pinch and touch-and-hold loupe (#166).
/// </summary>
public sealed partial class ReaderWindow
{
    const double ZoomStep = 1.25;
    const double MaxZoom = 6;

    /// <summary>How much larger than its fitted size the page is drawn (1 = fitted).</summary>
    double zoom = 1;

    /// <summary>Where the page under the pointer was before a zoom (fractions of the stage) and the pointer then.</summary>
    (double Fx, double Fy, Point At)? zoomAnchor;

    int lastShown = -1;

    /// <summary>Counts layouts, so the magnifier knows when to copy the pieces again.</summary>
    int layoutVersion;
    Point pointer;

    /// <summary>The pieces as last laid out, so the magnifier can draw them again larger.</summary>
    List<(Piece Piece, Microsoft.UI.Xaml.Media.ImageSource? Image, double X, double Width)> shownLayout = [];
    double shownLayoutHeight;

    void ZoomBy(double factor, Point? at)
    {
        if (spreads.Count == 0 || stageWidth <= 0 || stageHeight <= 0) return;
        var next = Math.Clamp(zoom * factor, 1, MaxZoom);
        if (Math.Abs(next - 1) < 0.02) next = 1;
        if (Math.Abs(next - zoom) < 0.001) return;
        var point = at ?? new Point(root.ActualWidth / 2, root.ActualHeight / 2);
        var left = Canvas.GetLeft(stage);
        var top = Canvas.GetTop(stage);
        zoomAnchor = (Math.Clamp((point.X - left) / stageWidth, 0, 1), Math.Clamp((point.Y - top) / stageHeight, 0, 1), point);
        zoom = next;
        turnBy = 0;
        Announce($"{Math.Round(zoom * 100)}%");
        _ = ShowAsync();
    }

    // MARK: Magnifier

    const double LoupeDiameter = 260;
    const double LoupeZoom = 2.5;

    readonly Border loupe = new()
    {
        Width = LoupeDiameter,
        Height = LoupeDiameter,
        CornerRadius = new CornerRadius(LoupeDiameter / 2),
        BorderThickness = new Thickness(2),
        BorderBrush = Look.Brush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
        Translation = new System.Numerics.Vector3(0, 0, 32),
    };
    readonly Canvas loupeMirror = new();
    int loupeBuiltFor = -1;

    void BuildLoupe()
    {
        loupe.Shadow = new ThemeShadow();
        // A round lens: the Border's rounded corners alone may not clip the pages inside.
        var inner = LoupeDiameter - 4;
        var lens = new Canvas { Width = inner, Height = inner };
        lens.Children.Add(loupeMirror);
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(lens);
        var circle = visual.Compositor.CreateEllipseGeometry();
        circle.Center = new System.Numerics.Vector2((float)inner / 2);
        circle.Radius = new System.Numerics.Vector2((float)inner / 2);
        visual.Clip = visual.Compositor.CreateGeometricClip(circle);
        loupe.Child = lens;
        root.Children.Insert(root.Children.IndexOf(canvas) + 1, loupe);
    }

    void ShowLoupe()
    {
        if (OverlayOpen || shownLayout.Count == 0) return;
        if (loupe.Visibility != Visibility.Visible || loupeBuiltFor != layoutVersion) FillLoupe();
        loupe.Visibility = Visibility.Visible;
        MoveLoupe();
    }

    /// <summary>The pieces on screen, drawn again at the magnifier's size with the same images.</summary>
    void FillLoupe()
    {
        loupeMirror.Children.Clear();
        var scale = LoupeZoom;
        var height = shownLayoutHeight * scale;
        foreach (var (piece, image, x, width) in shownLayout)
        {
            var (view, _) = PieceView(piece, image, width * scale, height, 0);
            Canvas.SetLeft(view, x * scale);
            loupeMirror.Children.Add(view);
        }
        loupe.Background = root.Background;
        loupeBuiltFor = layoutVersion;
    }

    void MoveLoupe()
    {
        if (loupeBuiltFor != layoutVersion) FillLoupe();
        // Centred on the pointer (a mouse hides nothing, unlike a finger).
        var half = LoupeDiameter / 2;
        loupe.Margin = new Thickness(pointer.X - half, pointer.Y - half, 0, 0);
        var left = Canvas.GetLeft(stage);
        var top = Canvas.GetTop(stage);
        var centre = half - 2;
        Canvas.SetLeft(loupeMirror, centre - (pointer.X - left) * LoupeZoom);
        Canvas.SetTop(loupeMirror, centre - (pointer.Y - top) * LoupeZoom);
    }

    void HideLoupe()
    {
        if (loupe.Visibility != Visibility.Visible) return;
        loupe.Visibility = Visibility.Collapsed;
        loupeMirror.Children.Clear();
        loupeBuiltFor = -1;
    }
}
