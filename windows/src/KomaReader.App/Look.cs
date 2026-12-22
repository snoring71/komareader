using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace KomaReader.App;

/// <summary>
/// The app's palette for a theme (<see cref="Themes"/>): crisp ink, frosted glass pills, the
/// accent fill with its on-accent ink, and semantic mark colors. Light, Black and Charcoal are
/// tuned by hand; the other themes derive their tokens from the theme's few colors.
/// </summary>
public sealed class Palette
{
    public ThemeDef Theme { get; }
    public string ThemeId => Theme.Id;
    public bool Dark => Theme.Dark;
    /// <summary>The theme's accent: switches that are on, the selected choice, primary buttons, the Resume pill, charts. The text color in Light, Black and Charcoal.</summary>
    public Color Accent { get; }
    public Color Background { get; }
    public Color Text { get; }
    public Color OnAccent { get; }
    public Color Secondary { get; }
    public Color Tertiary { get; }
    public Color PillTint { get; }
    public Color PillFallback { get; }
    public Color PillBorder { get; }
    // Reader-specific more translucent glass tokens so controls stand out cleanly over B&W manga pages.
    public Color ReaderPillTint { get; }
    public Color ReaderPillFallback { get; }
    public Color ReaderPillBorder { get; }
    public double ReaderPillOpacity { get; }
    public double ReaderPillLuminosity { get; }
    public Color BarTint { get; }
    public Color Hover { get; }
    public Color Pressed { get; }
    public Color Selected { get; }
    public Color Divider { get; }
    public Color SidebarTint { get; }
    public Color SidebarFallback { get; }
    public Color CountPill { get; }
    public Color ReadTabFill { get; }
    public Color ReadTabCheck { get; }
    public Color Placeholder { get; }
    public Color PanelFill { get; }
    public Color PanelBorder { get; }
    public Color TrackFill { get; }
    public Color ThumbFill { get; }
    public Color ToggleOffFill { get; }

    public static readonly Color Heart = Color.FromArgb(255, 0xFF, 0x37, 0x5F);
    public static readonly Color HeartWash = Color.FromArgb(0x38, 0xFF, 0x37, 0x5F);
    public static readonly Color Bookmark = Color.FromArgb(255, 0xFF, 0x95, 0x00);
    public static readonly Color BookmarkWash = Color.FromArgb(0x38, 0xFF, 0x95, 0x00);
    public static readonly Color Tag = Color.FromArgb(255, 0x30, 0xB0, 0xC7);

    public Palette(ThemeDef theme)
    {
        Theme = theme;
        Accent = theme.Accent;
        switch (theme.Id)
        {
            case "charcoal":
                // Inspired by Notion's dark theme: warm charcoal canvas (#191919), elevated #202020 sidebar,
                // soft off-white ink (#E6E6E6), muted warm gray secondary (#9B9A97).
                Background = Color.FromArgb(255, 0x19, 0x19, 0x19);
                Text = Color.FromArgb(255, 0xE8, 0xE8, 0xE6);
                OnAccent = Color.FromArgb(255, 0x19, 0x19, 0x19);
                Secondary = Color.FromArgb(255, 0x9B, 0x9A, 0x97);
                Tertiary = Color.FromArgb(255, 0x6B, 0x6B, 0x68);

                PillTint = Color.FromArgb(255, 0x26, 0x26, 0x26);
                PillFallback = Color.FromArgb(0xE8, 0x25, 0x25, 0x25);
                PillBorder = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
                ReaderPillTint = Color.FromArgb(255, 0x22, 0x22, 0x24);
                ReaderPillFallback = Color.FromArgb(0xA6, 0x20, 0x20, 0x22);
                ReaderPillBorder = Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF);
                ReaderPillOpacity = 0.44;
                ReaderPillLuminosity = 0.54;

                BarTint = Color.FromArgb(255, 0x19, 0x19, 0x19);
                Hover = Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF);
                Pressed = Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF);
                Selected = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
                Divider = Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF);

                SidebarTint = Color.FromArgb(255, 0x20, 0x20, 0x20);
                SidebarFallback = Color.FromArgb(0xF6, 0x20, 0x20, 0x20);
                CountPill = Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);

                ReadTabFill = Color.FromArgb(255, 0x36, 0x36, 0x36);
                ReadTabCheck = Color.FromArgb(255, 0xB8, 0xB8, 0xB5);

                Placeholder = Color.FromArgb(255, 0x24, 0x24, 0x24);
                PanelFill = Color.FromArgb(0xEC, 0x23, 0x23, 0x24);
                PanelBorder = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF);

                TrackFill = Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF);
                ThumbFill = Color.FromArgb(255, 0xF2, 0xF2, 0xF0);
                ToggleOffFill = Color.FromArgb(0x46, 0x80, 0x80, 0x7D);
                break;

            case "dark":
                Background = Colors.Black;
                Text = Colors.White;
                OnAccent = Colors.Black;
                Secondary = Color.FromArgb(255, 0x98, 0x98, 0x9F);
                Tertiary = Color.FromArgb(255, 0x63, 0x63, 0x66);

                PillTint = Color.FromArgb(255, 0x2C, 0x2C, 0x2E);
                PillFallback = Color.FromArgb(0xE0, 0x28, 0x28, 0x2B);
                PillBorder = Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF);
                ReaderPillTint = Color.FromArgb(255, 0x1C, 0x1C, 0x20);
                ReaderPillFallback = Color.FromArgb(0xA0, 0x1A, 0x1A, 0x1E);
                ReaderPillBorder = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
                ReaderPillOpacity = 0.42;
                ReaderPillLuminosity = 0.50;

                BarTint = Color.FromArgb(255, 0x0A, 0x0A, 0x0C);
                Hover = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
                Pressed = Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF);
                Selected = Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF);
                Divider = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);

                SidebarTint = Color.FromArgb(255, 0x16, 0x16, 0x18);
                SidebarFallback = Color.FromArgb(0xF2, 0x16, 0x16, 0x18);
                CountPill = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);

                ReadTabFill = Color.FromArgb(255, 0x3A, 0x3A, 0x3C);
                ReadTabCheck = Color.FromArgb(255, 0xA8, 0xA8, 0xA8);

                Placeholder = Color.FromArgb(255, 0x1C, 0x1C, 0x1E);
                PanelFill = Color.FromArgb(0xE8, 0x1C, 0x1C, 0x1F);
                PanelBorder = Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF);

                TrackFill = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);
                ThumbFill = Colors.White;
                ToggleOffFill = Color.FromArgb(0x45, 0x78, 0x78, 0x80);
                break;

            case "light":
                Background = Colors.White;
                Text = Colors.Black;
                OnAccent = Colors.White;
                Secondary = Color.FromArgb(255, 0x86, 0x86, 0x8B);
                Tertiary = Color.FromArgb(255, 0xAE, 0xAE, 0xB2);

                PillTint = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
                PillFallback = Color.FromArgb(0xEC, 0xFA, 0xFA, 0xFC);
                PillBorder = Color.FromArgb(0x18, 0x00, 0x00, 0x00);
                // Frosted cool-pearl translucent glass so controls visibly separate from white B&W manga pages.
                ReaderPillTint = Color.FromArgb(255, 0xDC, 0xDC, 0xE2);
                ReaderPillFallback = Color.FromArgb(0xB4, 0xE2, 0xE2, 0xE8);
                ReaderPillBorder = Color.FromArgb(0x34, 0x00, 0x00, 0x00);
                ReaderPillOpacity = 0.52;
                ReaderPillLuminosity = 0.62;

                BarTint = Color.FromArgb(255, 0xFC, 0xFC, 0xFD);
                Hover = Color.FromArgb(0x12, 0x00, 0x00, 0x00);
                Pressed = Color.FromArgb(0x1E, 0x00, 0x00, 0x00);
                Selected = Color.FromArgb(0x16, 0x00, 0x00, 0x00);
                Divider = Color.FromArgb(0x28, 0x00, 0x00, 0x00);

                SidebarTint = Color.FromArgb(255, 0xF7, 0xF7, 0xF9);
                SidebarFallback = Color.FromArgb(0xF5, 0xF7, 0xF7, 0xF9);
                CountPill = Color.FromArgb(255, 0x8E, 0x8E, 0x93);

                ReadTabFill = Colors.Black;
                ReadTabCheck = Colors.White;

                Placeholder = Color.FromArgb(255, 0xEC, 0xEC, 0xF0);
                PanelFill = Color.FromArgb(0xEA, 0xF4, 0xF4, 0xF7);
                PanelBorder = Color.FromArgb(0x24, 0x00, 0x00, 0x00);

                TrackFill = Color.FromArgb(0x28, 0x00, 0x00, 0x00);
                ThumbFill = Colors.White;
                ToggleOffFill = Color.FromArgb(0x32, 0x78, 0x78, 0x80);
                break;

            default:
            {
                var bg = theme.Background;
                var text = theme.Text;
                var surface = theme.Surface;
                var dark = theme.Dark;
                Background = bg;
                Text = text;
                OnAccent = theme.OnAccent;
                Secondary = theme.Secondary;
                Tertiary = Mix(bg, text, 0.42);

                PillTint = dark ? Mix(bg, text, 0.07) : surface;
                PillFallback = Alpha(0xE8, PillTint);
                PillBorder = Alpha((byte)(dark ? 0x26 : 0x1C), text);
                ReaderPillTint = Mix(bg, text, dark ? 0.05 : 0.1);
                ReaderPillFallback = Alpha((byte)(dark ? 0xA6 : 0xB4), ReaderPillTint);
                ReaderPillBorder = Alpha(0x34, text);
                ReaderPillOpacity = dark ? 0.44 : 0.52;
                ReaderPillLuminosity = dark ? 0.54 : 0.62;

                BarTint = bg;
                Hover = Alpha((byte)(dark ? 0x1C : 0x12), text);
                Pressed = Alpha((byte)(dark ? 0x2C : 0x1E), text);
                // The selected sidebar row: a wash of the accent.
                Selected = Alpha((byte)(dark ? 0x34 : 0x26), theme.Accent);
                Divider = Alpha((byte)(dark ? 0x2A : 0x28), text);

                SidebarTint = surface;
                SidebarFallback = Alpha(0xF6, surface);
                CountPill = dark ? Alpha(0x30, text) : theme.Secondary;

                ReadTabFill = dark ? Mix(bg, text, 0.2) : text;
                ReadTabCheck = dark ? Mix(bg, text, 0.66) : bg;

                Placeholder = Mix(bg, text, dark ? 0.07 : 0.08);
                PanelFill = Alpha(0xEC, surface);
                PanelBorder = Alpha((byte)(dark ? 0x28 : 0x24), text);

                TrackFill = Alpha((byte)(dark ? 0x42 : 0x28), text);
                ThumbFill = dark ? text : Colors.White;
                ToggleOffFill = Alpha(0x46, theme.Secondary);
                break;
            }
        }
    }

    public Palette(bool dark) : this(dark ? Themes.Black : Themes.Light) { }

    public static readonly Palette LightPalette = new(Themes.Light);

    /// <summary>The palette for the theme setting, by the element's actual (light/dark) theme with Match System.</summary>
    public static Palette For(FrameworkElement element, AppSettings settings) => new(Themes.Current(settings, element));

    static Color Alpha(byte a, Color c) => Color.FromArgb(a, c.R, c.G, c.B);

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}

/// <summary>Shared visual tokens, theme management, vector icons, and window chrome helpers.</summary>
public static class Look
{
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Yu Gothic UI, Segoe UI");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Yu Gothic UI, Segoe UI");

    /// <summary>Raised whenever the theme setting changes (AppSettings.Theme, LightTheme, DarkTheme), so every window repaints.</summary>
    public static event Action? ThemeChanged;

    public static void NotifyThemeChanged() => ThemeChanged?.Invoke();

    public static SolidColorBrush Brush(Color color) => new(color);

    public static AcrylicBrush GlassBrush(Color tint, Color fallback, bool dark, double? opacity = null, double? luminosity = null) => new()
    {
        TintColor = tint,
        TintOpacity = opacity ?? (dark ? 0.72 : 0.78),
        TintLuminosityOpacity = luminosity ?? (dark ? 0.78 : 0.88),
        FallbackColor = fallback,
    };

    /// <summary>A frosted capsule pill matching the iPadOS toolbar capsules.</summary>
    public static Border Pill(UIElement child, Palette p, double height = 44, double horizontalPadding = 6)
    {
        var border = new Border
        {
            Child = child,
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Padding = new Thickness(horizontalPadding, 0, horizontalPadding, 0),
            BorderThickness = new Thickness(1),
        };
        PaintPill(border, p);
        return border;
    }

    public static void PaintPill(Border pill, Palette p, bool solid = false)
    {
        pill.BorderBrush = Brush(p.PillBorder);
        pill.Background = solid ? Brush(p.PillFallback) : GlassBrush(p.PillTint, p.PillFallback, p.Dark);
    }

    /// <summary>Paints a floating reader pill with heightened translucency so it separates cleanly from B&amp;W comic pages.</summary>
    public static void PaintReaderPill(Border pill, Palette p)
    {
        pill.BorderBrush = Brush(p.ReaderPillBorder);
        pill.Background = GlassBrush(p.ReaderPillTint, p.ReaderPillFallback, p.Dark, p.ReaderPillOpacity, p.ReaderPillLuminosity);
    }

    /// <summary>A thin vertical divider between button groups inside a pill.</summary>
    public static Rectangle PillDivider(Palette p) => new()
    {
        Width = 1,
        Height = 22,
        RadiusX = 0.5,
        RadiusY = 0.5,
        Margin = new Thickness(6, 0, 6, 0),
        Fill = Brush(p.Divider),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The iPad's soft horizontal divider fading out toward both ends.</summary>
    public static Rectangle SoftDivider(Palette p)
    {
        var edge = Color.FromArgb(0, p.Text.R, p.Text.G, p.Text.B);
        var mid = Color.FromArgb((byte)(p.Dark ? 0x36 : 0x26), p.Text.R, p.Text.G, p.Text.B);
        var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        grad.GradientStops.Add(new GradientStop { Color = edge, Offset = 0 });
        grad.GradientStops.Add(new GradientStop { Color = mid, Offset = 0.15 });
        grad.GradientStops.Add(new GradientStop { Color = mid, Offset = 0.85 });
        grad.GradientStops.Add(new GradientStop { Color = edge, Offset = 1 });
        return new Rectangle { Height = 1, Fill = grad, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    /// <summary>
    /// Updates a compositor rounded drop shadow using an inset alpha-mask Rectangle behind the content.
    /// Supports the four iPadOS shadow directions ("around", "below", "belowRight", "belowLeft")
    /// and disables cleanly when strength is 0.
    /// </summary>
    public static void ApplyRoundedShadow(Border host, Rectangle maskRect, double width, double height, double radius, double strength, string direction, Palette p, bool elevated = false)
    {
        var s = Math.Clamp(strength, 0, 1);
        // Covers get the same shadow every time they are reused while scrolling, and making its
        // mask is slow, so it is only made when something about it changed.
        var wanted = new ShadowLook(width, height, radius, s, direction, p.Dark, elevated);
        if (wanted.Equals(host.Tag)) return;
        host.Tag = null;
        if (s <= 0.001)
        {
            host.Width = 0;
            host.Height = 0;
            maskRect.Width = 0;
            maskRect.Height = 0;
            ElementCompositionPreview.SetElementChildVisual(host, null);
            host.Tag = wanted;
            return;
        }
        var activeStrength = s;

        var sideInset = direction == "below" ? 1 + 2 * activeStrength : 0;
        var mw = Math.Max(1, width - 2 - sideInset * 2);
        var mh = Math.Max(1, height - 2);
        var mr = Math.Max(0, radius - 0.5);
        host.Width = mw;
        host.Height = mh;
        maskRect.Width = mw;
        maskRect.Height = mh;
        maskRect.RadiusX = mr;
        maskRect.RadiusY = mr;
        maskRect.Fill = Brush(Color.FromArgb(255, 0x10, 0x10, 0x10));

        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        if (ElementCompositionPreview.GetElementChildVisual(host) is not SpriteVisual sprite)
        {
            sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = compositor.CreateDropShadow();
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
        }
        sprite.Size = new Vector2((float)mw, (float)mh);
        var shadow = (DropShadow)sprite.Shadow!;
        shadow.Mask = maskRect.GetAlphaMask();
        shadow.Color = Colors.Black;

        double blur, opacity, offsetX, offsetY;
        switch (direction)
        {
            case "below":
            case "belowRight":
            case "belowLeft":
                var side = direction == "belowRight" ? 1.0 : direction == "belowLeft" ? -1.0 : 0.0;
                blur = 4 + 10 * activeStrength;
                opacity = 0.24 + 0.52 * activeStrength;
                offsetX = side * (1.5 + 5 * activeStrength);
                offsetY = 2.5 + 7 * activeStrength;
                break;
            default: // "around"
                blur = 4 + 14 * activeStrength;
                opacity = 0.14 + 0.44 * activeStrength;
                offsetX = 0;
                offsetY = 1.5 + 5 * activeStrength;
                break;
        }

        if (elevated)
        {
            blur = blur * 1.35 + 6;
            opacity = Math.Min(0.85, opacity * 1.35);
            offsetY += 4.5;
        }

        shadow.BlurRadius = (float)blur;
        shadow.Opacity = (float)Math.Min(0.88, opacity * (p.Dark ? 1.25 : 1.0));
        shadow.Offset = new Vector3((float)offsetX, (float)offsetY, 0);
        // A mask taken before the rectangle has its size may not fit, so that one is made again next time.
        if (Math.Abs(maskRect.ActualWidth - mw) < 1 && Math.Abs(maskRect.ActualHeight - mh) < 1) host.Tag = wanted;
    }

    /// <summary>What a cover's shadow was last made for, kept on its host.</summary>
    sealed record ShadowLook(double Width, double Height, double Radius, double Strength, string Direction, bool Dark, bool Elevated);

    /// <summary>Whether <see cref="ApplyRoundedShadow"/> has finished with this host: nothing is left to redo once it is laid out.</summary>
    public static bool HasRoundedShadow(Border host) => host.Tag is ShadowLook;

    /// <summary>Applies a soft floating shadow behind a rounded reader pill using a hidden pill-shaped mask.</summary>
    public static void ApplyPillShadow(Border host, Rectangle maskRect, double width, double height, double radius, Palette p)
    {
        if (width <= 2 || height <= 2) return;
        host.Width = width;
        host.Height = height;
        maskRect.Width = width;
        maskRect.Height = height;
        maskRect.RadiusX = radius;
        maskRect.RadiusY = radius;
        maskRect.Fill = Brush(Color.FromArgb(255, 0x10, 0x10, 0x10));
        try
        {
            var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
            if (ElementCompositionPreview.GetElementChildVisual(host) is not SpriteVisual sprite)
            {
                sprite = compositor.CreateSpriteVisual();
                sprite.Shadow = compositor.CreateDropShadow();
                ElementCompositionPreview.SetElementChildVisual(host, sprite);
            }
            sprite.Size = new Vector2((float)width, (float)height);
            var shadow = (DropShadow)sprite.Shadow!;
            shadow.Mask = maskRect.GetAlphaMask();
            shadow.Color = Colors.Black;
            shadow.BlurRadius = p.Dark ? 22f : 18f;
            shadow.Opacity = p.Dark ? 0.45f : 0.24f;
            shadow.Offset = new Vector3(0, 4f, 0);
        }
        catch (Exception) { }
    }

    /// <summary>A minimal Button style with zero default WinUI chrome or accent border.</summary>
    static Style? plainButtonStyle;
    public static Style PlainButtonStyle => plainButtonStyle ??= (Style)XamlReader.Load("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Setter Property="Background" Value="Transparent"/>
          <Setter Property="BorderThickness" Value="0"/>
          <Setter Property="Padding" Value="0"/>
          <Setter Property="MinWidth" Value="0"/>
          <Setter Property="MinHeight" Value="0"/>
          <Setter Property="HorizontalContentAlignment" Value="Center"/>
          <Setter Property="VerticalContentAlignment" Value="Center"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="Button">
                <Border Background="{TemplateBinding Background}"
                        BorderBrush="{TemplateBinding BorderBrush}"
                        BorderThickness="{TemplateBinding BorderThickness}"
                        CornerRadius="{TemplateBinding CornerRadius}"
                        Padding="{TemplateBinding Padding}">
                  <ContentPresenter Content="{TemplateBinding Content}"
                                    ContentTemplate="{TemplateBinding ContentTemplate}"
                                    HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                    VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
                </Border>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    /// <summary>A clean borderless TextBox style with no WinUI blue focus underline.</summary>
    static Style? borderlessTextBoxStyle;
    public static Style BorderlessTextBoxStyle => borderlessTextBoxStyle ??= (Style)XamlReader.Load("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
               TargetType="TextBox">
          <Setter Property="Background" Value="Transparent"/>
          <Setter Property="BorderThickness" Value="0"/>
          <Setter Property="Padding" Value="0"/>
          <Setter Property="MinHeight" Value="0"/>
          <Setter Property="MinWidth" Value="0"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="TextBox">
                <ScrollViewer x:Name="ContentElement"
                              HorizontalScrollMode="Auto"
                              HorizontalScrollBarVisibility="Hidden"
                              VerticalScrollMode="Disabled"
                              VerticalScrollBarVisibility="Hidden"
                              IsHorizontalRailEnabled="False"
                              IsVerticalRailEnabled="False"
                              IsDeferredScrollingEnabled="False"
                              Margin="{TemplateBinding Padding}"
                              VerticalAlignment="Center"/>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    /// <summary>A chrome-free GridViewItem container style so covers have no WinUI Explorer selection boxes.</summary>
    static Style? cleanGridItemStyle;
    public static Style CleanGridItemStyle => cleanGridItemStyle ??= (Style)XamlReader.Load("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="GridViewItem">
          <Setter Property="Margin" Value="0"/>
          <Setter Property="Padding" Value="0"/>
          <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="VerticalContentAlignment" Value="Stretch"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="GridViewItem">
                <ContentPresenter Content="{TemplateBinding Content}"
                                  ContentTemplate="{TemplateBinding ContentTemplate}"
                                  ContentTransitions="{TemplateBinding ContentTransitions}"
                                  HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    /// <summary>The frosted glass of popovers and panels, the same as the sidebar's.</summary>
    public static AcrylicBrush PanelGlass(Palette p) => GlassBrush(p.SidebarTint, p.SidebarFallback, p.Dark, opacity: 0.88);

    /// <summary>A rounded, frosted FlyoutPresenter style matching iPadOS popovers.</summary>
    public static Style PopoverPresenterStyle(Palette p)
    {
        var style = new Style(typeof(FlyoutPresenter));
        // Frosted like the sidebar and the title bar: what is behind the popover is blurred.
        style.Setters.Add(new Setter(Control.BackgroundProperty, PanelGlass(p)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brush(p.PanelBorder)));
        // The panel scrolls itself; the default presenter height would cut off its end.
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 4000.0));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(16)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 420.0));
        style.Setters.Add(new Setter(Fade.IsOnProperty, true));
        return style;
    }

    // MARK: Crisp 24x24 Viewbox vector icons (no Stretch=Uniform stroke distortion at 4K/high-DPI)

    const string HeartData = "M12,21.05 L10.55,19.73 C5.4,15.06 2,11.97 2,8.2 C2,5.11 4.42,2.7 7.5,2.7 C9.24,2.7 10.91,3.51 12,4.78 C13.09,3.51 14.76,2.7 16.5,2.7 C19.58,2.7 22,5.11 22,8.2 C22,11.97 18.6,15.06 13.45,19.73 Z";
    const string BookmarkData = "M6.5,2.5 L17.5,2.5 C18.3,2.5 19,3.2 19,4 L19,21.5 L12,16.8 L5,21.5 L5,4 C5,3.2 5.7,2.5 6.5,2.5 Z";
    const string TagData = "M3,4.5 C3,3.67 3.67,3 4.5,3 L11.1,3 C11.5,3 11.88,3.16 12.16,3.44 L20.56,11.84 C21.15,12.43 21.15,13.38 20.56,13.96 L13.96,20.56 C13.38,21.15 12.43,21.15 11.84,20.56 L3.44,12.16 C3.16,11.88 3,11.5 3,11.1 Z M7.5,6.2 A1.3,1.3 0 1 0 7.5,8.8 A1.3,1.3 0 1 0 7.5,6.2 Z";
    const string CheckData = "M4.5,12.5 L9.5,17.5 L19.5,6.5";
    const string CloseData = "M6,6 L18,18 M18,6 L6,18";
    const string CloudData = "M7,17.5 L17.5,17.5 C19.7,17.5 21.5,15.8 21.5,13.6 C21.5,11.6 20,9.9 18,9.7 C17.4,6.7 14.8,4.5 11.7,4.5 C8.5,4.5 5.9,6.8 5.4,9.9 C3.7,10.3 2.5,11.9 2.5,13.7 C2.5,15.8 4.2,17.5 6.3,17.5 Z";
    const string BookFillData = "M2.5,5.5 C5,4.5 8.5,4.5 11.2,6 L11.2,19.5 C8.5,18 5,18 2.5,19 Z M21.5,5.5 C19,4.5 15.5,4.5 12.8,6 L12.8,19.5 C15.5,18 19,18 21.5,19 Z";
    const string ListBulletData = "M4.5,6.5 L5,6.5 M8.5,6.5 L19.5,6.5 M4.5,12 L5,12 M8.5,12 L19.5,12 M4.5,17.5 L5,17.5 M8.5,17.5 L19.5,17.5";
    const string GridOverviewData = "M4,4.5 L10,4.5 C10.3,4.5 10.5,4.7 10.5,5 L10.5,10 C10.5,10.3 10.3,10.5 10,10.5 L4,10.5 C3.7,10.5 3.5,10.3 3.5,10 L3.5,5 C3.5,4.7 3.7,4.5 4,4.5 Z M14,4.5 L20,4.5 C20.3,4.5 20.5,4.7 20.5,5 L20.5,10 C20.5,10.3 20.3,10.5 20,10.5 L14,10.5 C13.7,10.5 13.5,10.3 13.5,10 L13.5,5 C13.5,4.7 13.7,4.5 14,4.5 Z M4,13.5 L10,13.5 C10.3,13.5 10.5,13.7 10.5,14 L10.5,19 C10.5,19.3 10.3,19.5 10,19.5 L4,19.5 C3.7,19.5 3.5,19.3 3.5,19 L3.5,14 C3.5,13.7 3.7,13.5 4,13.5 Z M14,13.5 L20,13.5 C20.3,13.5 20.5,13.7 20.5,14 L20.5,19 C20.5,19.3 20.3,19.5 20,19.5 L14,19.5 C13.7,19.5 13.5,19.3 13.5,19 L13.5,14 C13.5,13.7 13.7,13.5 14,13.5 Z";
    const string CropData = "M7,3 L7,17 L21,17 M3,7 L17,7 L17,21";
    const string ShareData = "M12,3.5 L12,14.5 M8,7.5 L12,3.5 L16,7.5 M5.5,11.5 L4.5,11.5 C3.95,11.5 3.5,11.95 3.5,12.5 L3.5,19.5 C3.5,20.05 3.95,20.5 4.5,20.5 L19.5,20.5 C20.05,20.5 20.5,20.05 20.5,19.5 L20.5,12.5 C20.5,11.95 20.05,11.5 19.5,11.5 L18.5,11.5";
    const string FullScreenData = "M4,9 L4,4 L9,4 M15,4 L20,4 L20,9 M20,15 L20,20 L15,20 M9,20 L4,20 L4,15";
    const string ExitFullScreenData = "M9,4 L9,9 L4,9 M20,9 L15,9 L15,4 M15,20 L15,15 L20,15 M4,15 L9,15 L9,20";

    /// <summary>Wraps a fixed 24x24 Canvas in a Viewbox so stroke widths and coordinates scale crisply at every DPI.</summary>
    static Viewbox IconBox(double size, Action<Canvas> draw)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        draw(canvas);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas,
        };
    }

    static Path CanvasPath(string data, Color stroke, Color? fill, double thickness = 1.75) => new()
    {
        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
        Stroke = Brush(stroke),
        StrokeThickness = thickness,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Fill = fill is { } f ? Brush(f) : null,
        Stretch = Stretch.None,
    };

    static void AddRect(Canvas c, double x, double y, double w, double h, double r, Color fill)
    {
        var rect = new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Fill = Brush(fill) };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        c.Children.Add(rect);
    }

    static void AddEllipse(Canvas c, double x, double y, double w, double h, Color? fill, Color? stroke = null, double thickness = 0)
    {
        var el = new Ellipse
        {
            Width = w,
            Height = h,
            Fill = fill is { } f ? Brush(f) : null,
            Stroke = stroke is { } s ? Brush(s) : null,
            StrokeThickness = thickness,
        };
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        c.Children.Add(el);
    }

    static UIElement Vector(string data, Color stroke, Color? fill, double size, double thickness = 1.75) =>
        IconBox(size, c => c.Children.Add(CanvasPath(data, stroke, fill, thickness)));

    public static UIElement Heart(double size, bool filled, Color outline) =>
        Vector(HeartData, filled ? Palette.Heart : outline, filled ? Palette.Heart : null, size, filled ? 1.2 : 1.75);

    public static UIElement BookmarkIcon(double size, bool filled, Color outline) =>
        Vector(BookmarkData, filled ? Palette.Bookmark : outline, filled ? Palette.Bookmark : null, size, filled ? 1.2 : 1.75);

    public static UIElement TagIcon(double size, Color? color = null)
    {
        var c = color ?? Palette.Tag;
        return Vector(TagData, c, c, size, 0.6);
    }

    public static UIElement Check(double size, Color color, double thickness = 2.8) =>
        Vector(CheckData, color, null, size, thickness);

    public static UIElement CloseIcon(double size, Color color) => Vector(CloseData, color, null, size, 2.0);

    /// <summary>Crisp sidebar.left icon matching iPadOS: rounded frame, vertical divider, and two tidy shelf bars.</summary>
    public static UIElement SidebarIcon(double size, Color color) => IconBox(size, c =>
    {
        var frame = new Rectangle
        {
            Width = 20,
            Height = 16,
            RadiusX = 3,
            RadiusY = 3,
            Stroke = Brush(color),
            StrokeThickness = 1.65,
        };
        Canvas.SetLeft(frame, 2);
        Canvas.SetTop(frame, 4);
        c.Children.Add(frame);
        AddRect(c, 8.4, 4.5, 1.55, 15, 0, color);
        AddRect(c, 4.4, 7.6, 2.4, 1.45, 0.7, color);
        AddRect(c, 4.4, 10.9, 2.4, 1.45, 0.7, color);
        AddRect(c, 4.4, 14.2, 2.4, 1.45, 0.7, color);
    });

    /// <summary>Crisp filled bar-chart icon matching iPadOS chart.bar.fill (solid rounded bars on a clean baseline).</summary>
    public static UIElement StatsIcon(double size, Color color) => IconBox(size, c =>
    {
        AddRect(c, 3.0, 11.5, 3.4, 7.5, 1.1, color);
        AddRect(c, 8.0, 5.0, 3.4, 14.0, 1.1, color);
        AddRect(c, 13.0, 8.5, 3.4, 10.5, 1.1, color);
        AddRect(c, 18.0, 13.0, 3.4, 6.0, 1.1, color);
        AddRect(c, 2.0, 18.6, 20.0, 1.65, 0.8, color);
    });

    /// <summary>Crisp info.circle icon built from exact geometric circle, circular dot, and rounded vertical stem.</summary>
    public static UIElement InfoCircleIcon(double size, Color color, bool filled = false) => IconBox(size, c =>
    {
        var fill = filled ? Color.FromArgb(0x22, color.R, color.G, color.B) : (Color?)null;
        AddEllipse(c, 2.5, 2.5, 19, 19, fill, color, 1.65);
        AddEllipse(c, 10.9, 6.7, 2.2, 2.2, color);
        AddRect(c, 11.05, 10.6, 1.9, 6.4, 0.95, color);
    });

    /// <summary>Crisp standalone "i" icon for reader top-right Info button.</summary>
    public static UIElement InfoIIcon(double size, Color color) => IconBox(size, c =>
    {
        AddEllipse(c, 10.7, 5.2, 2.6, 2.6, color);
        AddRect(c, 10.9, 10.0, 2.2, 8.8, 1.1, color);
    });

    /// <summary>Crisp three-dot horizontal ellipsis icon.</summary>
    public static UIElement EllipsisIcon(double size, Color color) => IconBox(size, c =>
    {
        AddEllipse(c, 4.2, 10.4, 3.2, 3.2, color);
        AddEllipse(c, 10.4, 10.4, 3.2, 3.2, color);
        AddEllipse(c, 16.6, 10.4, 3.2, 3.2, color);
    });

    /// <summary>Crisp line.3.horizontal.decrease.circle filter icon.</summary>
    public static UIElement FilterCircleIcon(double size, Color color, bool active = false) => IconBox(size, c =>
    {
        var fill = active ? Color.FromArgb(0x22, color.R, color.G, color.B) : (Color?)null;
        AddEllipse(c, 2.5, 2.5, 19, 19, fill, color, 1.65);
        AddRect(c, 6.8, 8.2, 10.4, 1.65, 0.82, color);
        AddRect(c, 8.5, 11.35, 7.0, 1.65, 0.82, color);
        AddRect(c, 10.1, 14.5, 3.8, 1.65, 0.82, color);
    });

    /// <summary>Crisp magnifying glass icon.</summary>
    public static UIElement SearchIcon(double size, Color color) => IconBox(size, c =>
    {
        AddEllipse(c, 3.2, 3.2, 13.4, 13.4, null, color, 1.85);
        c.Children.Add(CanvasPath("M15.1,15.1 L20.4,20.4", color, null, 2.0));
    });

    public static UIElement CloudIcon(double size, Color color) => Vector(CloudData, color, null, size, 1.8);
    public static UIElement BookFillIcon(double size, Color color) => Vector(BookFillData, color, color, size, 0.8);
    public static UIElement ListBulletIcon(double size, Color color) => Vector(ListBulletData, color, null, size, 1.9);
    public static UIElement GridOverviewIcon(double size, Color color) => Vector(GridOverviewData, color, null, size, 1.6);
    public static UIElement CropIcon(double size, Color color) => Vector(CropData, color, null, size, 1.8);
    public static UIElement ShareIcon(double size, Color color) => Vector(ShareData, color, null, size, 1.75);
    public static UIElement FullScreenIcon(double size, Color color, bool exit) =>
        Vector(exit ? ExitFullScreenData : FullScreenData, color, null, size, 1.75);

    /// <summary>Circular reading progress ring with percentage number inside, matching iPadOS ReaderBarIcons.</summary>
    public static Grid ProgressRingIcon(double fraction, Palette p)
    {
        var clamped = Math.Clamp(fraction, 0, 1);
        var percent = (int)Math.Round(clamped * 100);
        const double size = 30;
        const double stroke = 2.4;
        const double r = (size - stroke) / 2;
        const double cx = size / 2;
        const double cy = size / 2;

        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = Brush(Color.FromArgb(0x38, p.Text.R, p.Text.G, p.Text.B)),
            StrokeThickness = stroke,
        });

        if (clamped >= 0.999)
        {
            grid.Children.Add(new Ellipse
            {
                Width = size,
                Height = size,
                Stroke = Brush(p.Text),
                StrokeThickness = stroke,
            });
        }
        else if (clamped > 0.005)
        {
            var angle = clamped * 2 * Math.PI - Math.PI / 2;
            var endX = cx + r * Math.Cos(angle);
            var endY = cy + r * Math.Sin(angle);
            var fig = new PathFigure { StartPoint = new Point(cx, cy - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(endX, endY),
                Size = new Size(r, r),
                IsLargeArc = clamped > 0.5,
                SweepDirection = SweepDirection.Clockwise,
            });
            var geom = new PathGeometry();
            geom.Figures.Add(fig);
            grid.Children.Add(new Path
            {
                Data = geom,
                Stroke = Brush(p.Text),
                StrokeThickness = stroke,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
        }

        grid.Children.Add(new TextBlock
        {
            Text = $"{percent}",
            FontSize = percent >= 100 ? 9 : 10.5,
            FontWeight = FontWeights.Bold,
            FontFamily = Font,
            Foreground = Brush(p.Text),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return grid;
    }

    /// <summary>Single or two-page spread icon matching ReaderBarIcons.PageLayoutIcon.</summary>
    public static UIElement PageLayoutIcon(bool twoPage, bool split, Color color) => IconBox(22, c =>
    {
        var data = twoPage
            ? "M3.5,5 L12,5 L12,19 L3.5,19 C2.7,19 2,18.3 2,17.5 L2,6.5 C2,5.7 2.7,5 3.5,5 Z M12,5 L20.5,5 C21.3,5 22,5.7 22,6.5 L22,17.5 C22,18.3 21.3,19 20.5,19 L12,19 Z M5,10.5 L9,10.5 M5,13.5 L8,13.5 M15,10.5 L19,10.5 M15,13.5 L18,13.5"
            : "M7.5,3.5 L16.5,3.5 C17.6,3.5 18.5,4.4 18.5,5.5 L18.5,18.5 C18.5,19.6 17.6,20.5 16.5,20.5 L7.5,20.5 C6.4,20.5 5.5,19.6 5.5,18.5 L5.5,5.5 C5.5,4.4 6.4,3.5 7.5,3.5 Z M8.5,10.5 L15.5,10.5 M8.5,13.5 L13.5,13.5";
        c.Children.Add(CanvasPath(data, color, null, 1.6));
        if (split)
            c.Children.Add(CanvasPath("M12,2.5 L12,5.5 M12,8.5 L12,11.5 M12,14.5 L12,17.5 M12,20.5 L12,22", color, null, 1.5));
    });

    /// <summary>Four corner brackets with page/width/height indicator, matching ReaderBarIcons.FitIcon.</summary>
    public static UIElement FitIcon(string fit, Color color) => IconBox(22, c =>
    {
        c.Children.Add(CanvasPath("M3,8.5 L3,3 L8.5,3 M15.5,3 L21,3 L21,8.5 M21,15.5 L21,21 L15.5,21 M8.5,21 L3,21 L3,15.5", color, null, 1.7));
        if (fit == "width")
            c.Children.Add(CanvasPath("M6.5,12 L17.5,12 M9.5,9 L6.5,12 L9.5,15 M14.5,9 L17.5,12 L14.5,15", color, null, 1.8));
        else if (fit == "height")
            c.Children.Add(CanvasPath("M12,6.5 L12,17.5 M9,9.5 L12,6.5 L15,9.5 M9,14.5 L12,17.5 L15,14.5", color, null, 1.8));
        else
            AddRect(c, 8.2, 6.8, 7.6, 10.4, 1.5, Color.FromArgb(0xDC, color.R, color.G, color.B));
    });

    /// <summary>Dog-eared page with LTR/RTL arrow, matching ReaderBarIcons.DirectionIcon.</summary>
    public static UIElement DirectionIcon(bool rtl, Color color) => IconBox(22, c =>
    {
        var page = rtl
            ? "M10,3 L17.5,3 C18.6,3 19.5,3.9 19.5,5 L19.5,19 C19.5,20.1 18.6,21 17.5,21 L6.5,21 C5.4,21 4.5,20.1 4.5,19 L4.5,8.5 Z M10,3 L10,8.5 L4.5,8.5"
            : "M6.5,3 L14,3 L19.5,8.5 L19.5,19 C19.5,20.1 18.6,21 17.5,21 L6.5,21 C5.4,21 4.5,20.1 4.5,19 L4.5,5 C4.5,3.9 5.4,3 6.5,3 Z M14,3 L14,8.5 L19.5,8.5";
        var arrow = rtl
            ? "M15.8,14 L8.2,14 M11.2,11.2 L8.2,14 L11.2,16.8"
            : "M8.2,14 L15.8,14 M12.8,11.2 L15.8,14 L12.8,16.8";
        c.Children.Add(CanvasPath(page, color, null, 1.65));
        c.Children.Add(CanvasPath(arrow, color, null, 1.9));
    });

    /// <summary>Background swatch circle matching ReaderBarIcons.BackgroundIcon.</summary>
    public static UIElement BackgroundSwatchIcon(string bgMode, Color resolved, Color borderColor, double size = 20)
    {
        var grid = new Grid { Width = size, Height = size };
        if (bgMode == "dynamic")
        {
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            rainbow.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xFF, 0x95, 0x00), Offset = 0 });
            rainbow.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xFF, 0x37, 0x5F), Offset = 0.35 });
            rainbow.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x5E, 0x5C, 0xE6), Offset = 0.7 });
            rainbow.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x30, 0xB0, 0xC7), Offset = 1 });
            grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = rainbow });
            grid.Children.Add(new Border
            {
                Width = size * 0.34,
                Height = size * 0.48,
                CornerRadius = new CornerRadius(1.5),
                Background = Brush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = Brush(resolved) });
        }
        grid.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = Brush(Color.FromArgb(0xD8, borderColor.R, borderColor.G, borderColor.B)),
            StrokeThickness = 1.6,
        });
        return grid;
    }

    /// <summary>Half-light/half-dark disc with sparkle, matching ReaderBarIcons.AdjustmentsIcon.</summary>
    public static UIElement AdjustmentsIcon(Color color) => IconBox(22, c =>
    {
        AddEllipse(c, 3.5, 4.5, 16, 16, null, color, 1.65);
        c.Children.Add(CanvasPath("M11.5,5.8 A6.7,6.7 0 0 1 11.5,19.2 Z", color, color, 0.4));
        c.Children.Add(CanvasPath("M19,1.5 L19.9,4.1 L22.5,5 L19.9,5.9 L19,8.5 L18.1,5.9 L15.5,5 L18.1,4.1 Z", color, color, 0.2));
    });

    // MARK: Title bar

    public static void UseOwnTitleBar(Window window, UIElement dragArea)
    {
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(dragArea);
        if (window.AppWindow.TitleBar is { } bar) bar.PreferredHeightOption = TitleBarHeightOption.Tall;
    }

    public static void PaintCaptionButtons(Window window, Color foreground, Color secondary, Color hover, Color pressed)
    {
        if (window.AppWindow.TitleBar is not { } bar) return;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = foreground;
        bar.ButtonInactiveForegroundColor = secondary;
        bar.ButtonHoverBackgroundColor = hover;
        bar.ButtonHoverForegroundColor = foreground;
        bar.ButtonPressedBackgroundColor = pressed;
        bar.ButtonPressedForegroundColor = foreground;
    }

    public static void PaintCaptionButtons(Window window, Palette p) =>
        PaintCaptionButtons(window, p.Text, p.Secondary, p.Hover, p.Pressed);

    /// <summary>Paints a standard (non-extended) Windows title bar above the window content using the active theme.</summary>
    public static void PaintTitleBar(Window window, Palette p)
    {
        if (window.AppWindow.TitleBar is not { } bar) return;
        bar.BackgroundColor = p.Background;
        bar.InactiveBackgroundColor = p.Background;
        bar.ForegroundColor = p.Text;
        bar.InactiveForegroundColor = p.Secondary;
        bar.ButtonBackgroundColor = p.Background;
        bar.ButtonInactiveBackgroundColor = p.Background;
        bar.ButtonForegroundColor = p.Text;
        bar.ButtonInactiveForegroundColor = p.Secondary;
        bar.ButtonHoverBackgroundColor = p.Hover;
        bar.ButtonHoverForegroundColor = p.Text;
        bar.ButtonPressedBackgroundColor = p.Pressed;
        bar.ButtonPressedForegroundColor = p.Text;
    }

    /// <summary>Lets clicks through the extended title bar area to the specified interactive controls.</summary>
    public static void PassThrough(Window window, IEnumerable<FrameworkElement> controls)
    {
        if (window.Content is not FrameworkElement root || root.XamlRoot is null) return;
        var scale = root.XamlRoot.RasterizationScale;
        var rects = new List<RectInt32>();
        foreach (var control in controls)
        {
            if (control.Visibility != Visibility.Visible || control.Opacity <= 0.01 || control.ActualWidth <= 0 || control.ActualHeight <= 0)
                continue;
            try
            {
                var box = control.TransformToVisual(root).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                rects.Add(new RectInt32(
                    (int)Math.Floor(box.X * scale),
                    (int)Math.Floor(box.Y * scale),
                    (int)Math.Ceiling(box.Width * scale),
                    (int)Math.Ceiling(box.Height * scale)));
            }
            catch (Exception) { }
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

    /// <summary>
    /// Marks the entire extended title-bar drag area as pass-through (excluding Windows system caption
    /// buttons) so clicking anywhere in the header space dismisses an open sidebar or modal.
    /// </summary>
    public static void PassThroughDragArea(Window window, FrameworkElement dragArea)
    {
        if (window.Content is not FrameworkElement root || root.XamlRoot is null) return;
        if (dragArea.ActualWidth <= 0 || dragArea.ActualHeight <= 0) return;
        var scale = root.XamlRoot.RasterizationScale;
        var leftInset = window.AppWindow.TitleBar?.LeftInset ?? 0;
        var rightInset = window.AppWindow.TitleBar?.RightInset ?? 0;
        try
        {
            var box = dragArea.TransformToVisual(root).TransformBounds(new Rect(0, 0, dragArea.ActualWidth, dragArea.ActualHeight));
            var x = Math.Max(leftInset, (int)Math.Floor(box.X * scale));
            var right = Math.Max(x, (int)Math.Ceiling((box.X + box.Width) * scale) - rightInset);
            var y = (int)Math.Floor(box.Y * scale);
            var h = (int)Math.Ceiling(box.Height * scale);
            if (right <= x || h <= 0) return;
            InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id)
                .SetRegionRects(NonClientRegionKind.Passthrough, new[] { new RectInt32(x, y, right - x, h) });
        }
        catch (Exception e)
        {
            Log.Error("Title bar overlay pass-through", e);
        }
    }
}
