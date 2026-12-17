using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace KomaReader.App;

/// <summary>
/// The app's look, after the iPad app: plain white or black pages, black-and-white controls in
/// rounded "pill" groups, and the iPad's colours for the heart, bookmark and tag marks. Follows
/// the Windows light or dark setting.
/// </summary>
public sealed class Palette
{
    public bool Dark { get; }
    public Color Background { get; }
    public Color Text { get; }
    public Color Secondary { get; }
    public Color PillFill { get; }
    public Color PillBorder { get; }
    public Color Hover { get; }
    public Color Selected { get; }
    public Color Divider { get; }
    public Color SidebarFill { get; }
    public Color ReadTabFill { get; }
    public Color ReadTabCheck { get; }
    public Color Placeholder { get; }

    public static readonly Color Heart = Color.FromArgb(255, 0xFF, 0x37, 0x5F);
    public static readonly Color Bookmark = Color.FromArgb(255, 0xFF, 0x95, 0x00);
    public static readonly Color Tag = Color.FromArgb(255, 0x30, 0xB0, 0xC7);

    public Palette(bool dark)
    {
        Dark = dark;
        Background = dark ? Colors.Black : Colors.White;
        Text = dark ? Colors.White : Colors.Black;
        Secondary = dark ? Color.FromArgb(255, 0x98, 0x98, 0x9F) : Color.FromArgb(255, 0x8A, 0x8A, 0x8E);
        PillFill = dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        PillBorder = dark ? Color.FromArgb(255, 0x38, 0x38, 0x3A) : Color.FromArgb(255, 0xE3, 0xE3, 0xE8);
        Hover = dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0);
        Selected = dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x2E) : Color.FromArgb(255, 0xE9, 0xE9, 0xEE);
        Divider = dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x2E) : Color.FromArgb(255, 0xE0, 0xE0, 0xE5);
        SidebarFill = dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Color.FromArgb(255, 0xF7, 0xF7, 0xF9);
        // The iPad's Read tab: black with a white check in light mode, soft greys in dark mode.
        ReadTabFill = dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3C) : Colors.Black;
        ReadTabCheck = dark ? Color.FromArgb(255, 0xA8, 0xA8, 0xA8) : Colors.White;
        Placeholder = dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Color.FromArgb(255, 0xEE, 0xEE, 0xF0);
    }

    public static Palette For(FrameworkElement element) => new(element.ActualTheme == ElementTheme.Dark);
}

public static class Look
{
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Yu Gothic UI, Segoe UI");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Yu Gothic UI, Segoe UI");

    public static SolidColorBrush Brush(Color color) => new(color);

    /// <summary>A rounded group of controls, like the iPad's toolbar capsules.</summary>
    public static Border Pill(UIElement child, Palette p, double height = 48, bool glass = false)
    {
        var border = new Border
        {
            Child = child,
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Padding = new Thickness(6, 0, 6, 0),
            BorderThickness = new Thickness(1),
        };
        Paint(border, p, glass);
        // A soft shadow under the pill.
        border.Shadow = new ThemeShadow();
        border.Translation = new System.Numerics.Vector3(0, 0, 16);
        return border;
    }

    public static void Paint(Border pill, Palette p, bool glass)
    {
        pill.BorderBrush = Brush(pill.Tag is "noborder" ? Colors.Transparent : p.PillBorder);
        pill.Background = glass
            ? new AcrylicBrush { TintColor = p.PillFill, TintOpacity = p.Dark ? 0.55 : 0.6, TintLuminosityOpacity = p.Dark ? 0.8 : 0.85, FallbackColor = p.PillFill }
            : Brush(p.PillFill);
    }

    /// <summary>A round, borderless button for a pill, showing <paramref name="icon"/>.</summary>
    public static Button IconButton(UIElement icon, string tip, Palette p, double size = 40)
    {
        var button = new Button
        {
            Content = icon,
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        StyleButton(button, p);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    public static void StyleButton(Button button, Palette p)
    {
        button.Background = Brush(Colors.Transparent);
        button.Foreground = Brush(p.Text);
        foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
            button.Resources[key] = Brush(p.Hover);
        foreach (var key in new[] { "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed" })
            button.Resources[key] = Brush(p.Text);
        button.Resources["ButtonBorderBrushPointerOver"] = Brush(Colors.Transparent);
        button.Resources["ButtonBorderBrushPressed"] = Brush(Colors.Transparent);
    }

    /// <summary>A Segoe Fluent icon.</summary>
    public static FontIcon Glyph(string glyph, double size = 18) => new() { Glyph = glyph, FontSize = size };

    /// <summary>A thin vertical line between groups in a pill.</summary>
    public static Rectangle Separator(Palette p) => new()
    {
        Width = 1, Height = 22, Margin = new Thickness(6, 0, 6, 0), Fill = Brush(p.Divider), VerticalAlignment = VerticalAlignment.Center,
    };

    // MARK: Icons drawn as shapes (the iPad's SF Symbols have no exact Fluent match)

    const string HeartData = "M12,21.35 L10.55,20.03 C5.4,15.36 2,12.27 2,8.5 C2,5.41 4.42,3 7.5,3 C9.24,3 10.91,3.81 12,5.08 C13.09,3.81 14.76,3 16.5,3 C19.58,3 22,5.41 22,8.5 C22,12.27 18.6,15.36 13.45,20.03 Z";
    const string BookmarkData = "M6,2 L18,2 C18.55,2 19,2.45 19,3 L19,22 L12,17.5 L5,22 L5,3 C5,2.45 5.45,2 6,2 Z";
    const string TagData = "M3,3 L11,3 L21,13 L13,21 L3,11 Z M7.5,6 A1.5,1.5 0 1 0 7.5,9 A1.5,1.5 0 1 0 7.5,6 Z";
    const string CheckData = "M4,12.5 L9.5,18 L20,6.5";
    const string SidebarData = "M4,4 L20,4 C21.1,4 22,4.9 22,6 L22,18 C22,19.1 21.1,20 20,20 L4,20 C2.9,20 2,19.1 2,18 L2,6 C2,4.9 2.9,4 4,4 Z M9,4 L9,20 M4.5,8 L6.5,8 M4.5,11 L6.5,11";
    const string TwoPageData = "M12,5 C10,4 6.5,3.5 3,4 L3,19 C6.5,18.5 10,19 12,20 C14,19 17.5,18.5 21,19 L21,4 C17.5,3.5 14,4 12,5 Z M12,5 L12,20";
    const string OnePageData = "M6,3 L18,3 C18.55,3 19,3.45 19,4 L19,20 C19,20.55 18.55,21 18,21 L6,21 C5.45,21 5,20.55 5,20 L5,4 C5,3.45 5.45,3 6,3 Z";

    static Path Shape(string data, Color stroke, Color? fill, double size, double thickness = 1.8)
    {
        var path = new Path
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data),
            Stroke = Brush(stroke),
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Fill = fill is { } f ? Brush(f) : null,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
        };
        return path;
    }

    public static Path Heart(double size, bool filled, Color outline) =>
        Shape(HeartData, filled ? Palette.Heart : outline, filled ? Palette.Heart : null, size);

    public static Path BookmarkIcon(double size, bool filled, Color outline) =>
        Shape(BookmarkData, filled ? Palette.Bookmark : outline, filled ? Palette.Bookmark : null, size);

    public static Path TagIcon(double size) => Shape(TagData, Palette.Tag, Palette.Tag, size, 0.5);

    public static Path Check(double size, Color color) => Shape(CheckData, color, null, size, 3);

    public static Path SidebarIcon(double size, Color color) => Shape(SidebarData, color, null, size);

    public static Path PagesIcon(double size, Color color, bool two) => Shape(two ? TwoPageData : OnePageData, color, null, size);

    // MARK: Title bar

    /// <summary>
    /// Draws the window's content under the title bar, with caption buttons coloured for the
    /// theme, and makes <paramref name="dragArea"/> the part that moves the window.
    /// </summary>
    public static void UseOwnTitleBar(Window window, UIElement dragArea)
    {
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(dragArea);
        if (window.AppWindow.TitleBar is { } bar) bar.PreferredHeightOption = TitleBarHeightOption.Tall;
    }

    public static void PaintCaptionButtons(Window window, Palette p)
    {
        if (window.AppWindow.TitleBar is not { } bar) return;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = p.Text;
        bar.ButtonInactiveForegroundColor = p.Secondary;
        bar.ButtonHoverBackgroundColor = p.Hover;
        bar.ButtonHoverForegroundColor = p.Text;
        bar.ButtonPressedBackgroundColor = p.Selected;
        bar.ButtonPressedForegroundColor = p.Text;
    }

    /// <summary>Lets clicks through the title bar area to these controls.</summary>
    public static void PassThrough(Window window, IEnumerable<FrameworkElement> controls)
    {
        if (window.Content is not FrameworkElement root || root.XamlRoot is null) return;
        var scale = root.XamlRoot.RasterizationScale;
        var rects = new List<Windows.Graphics.RectInt32>();
        foreach (var control in controls)
        {
            if (control.Visibility != Visibility.Visible || control.ActualWidth <= 0) continue;
            var box = control.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
            rects.Add(new Windows.Graphics.RectInt32(
                (int)Math.Round(box.X * scale), (int)Math.Round(box.Y * scale),
                (int)Math.Round(box.Width * scale), (int)Math.Round(box.Height * scale)));
        }
        try
        {
            InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch (Exception e)
        {
            Log.Error("Title bar pass-through", e);
        }
    }
}
