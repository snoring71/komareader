using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Settings › Theme, as on the iPad: one theme always, or Match System with a light theme and a
/// dark theme that follow Windows' app mode (Settings › Personalization › Colors).
/// </summary>
public sealed partial class LibraryWindow
{
    bool IsPickedTheme(ThemeDef theme)
    {
        if (!Themes.MatchesSystem(settings)) return settings.Theme == theme.Id;
        return theme.Dark ? Themes.DarkPick(settings).Id == theme.Id : Themes.LightPick(settings).Id == theme.Id;
    }

    void PickTheme(ThemeDef theme)
    {
        Themes.Pick(settings, theme);
        settings.Save();
        Look.NotifyThemeChanged();
    }

    void SetMatchSystem(bool on)
    {
        Themes.SetMatchSystem(settings, on, palette.Theme);
        settings.Save();
        Look.NotifyThemeChanged();
    }

    void ShowThemeSettings(Action? back)
    {
        var matchSystem = Themes.MatchesSystem(settings);
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(SettingsCard(SettingsToggle("Match System", matchSystem, on =>
        {
            SetMatchSystem(on);
            ShowThemeSettings(back);
        })));
        body.Children.Add(SettingsFooter(matchSystem
            ? "Uses your light theme while Windows is in Light mode and your dark theme in Dark mode."
            : "Uses one theme all the time, whatever Windows' Light or Dark mode."));

        foreach (var (title, group) in new[]
        {
            (matchSystem ? "Light Theme" : "Light Themes", Themes.LightThemes),
            (matchSystem ? "Dark Theme" : "Dark Themes", Themes.DarkThemes),
        })
        {
            body.Children.Add(SettingsHeader(title));
            var grid = new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = 164,
                ItemHeight = 134,
                Margin = new Thickness(0, 4, 0, 0),
            };
            foreach (var theme in group)
            {
                var swatch = ThemeSwatch(theme, IsPickedTheme(theme));
                swatch.Click += (_, _) =>
                {
                    PickTheme(theme);
                    ShowThemeSettings(back);
                };
                grid.Children.Add(swatch);
            }
            body.Children.Add(grid);
        }

        ShowSettingsPage("Theme", body, back);
    }

    /// <summary>A small picture of the library in a theme (background, sidebar, covers, text, accent Resume pill) with its name.</summary>
    Button ThemeSwatch(ThemeDef theme, bool selected)
    {
        var p = palette;
        var t = new Palette(theme);
        const double w = 148, h = 96;

        var sidebar = new StackPanel { Spacing = 6, Padding = new Thickness(7, 14, 7, 0), Width = w * 0.28, Background = Look.Brush(t.SidebarTint) };
        sidebar.Children.Add(Bar(w * 0.16, 5, Fade(t.Text, 0x8C)));
        sidebar.Children.Add(Bar(w * 0.2, 7, Fade(t.Accent, 0x5A)));
        sidebar.Children.Add(Bar(w * 0.14, 5, Fade(t.Text, 0x4C)));
        sidebar.Children.Add(Bar(w * 0.17, 5, Fade(t.Text, 0x4C)));

        var main = new Grid { Padding = new Thickness(9, 14, 9, 9) };
        var top = new StackPanel { Spacing = 7 };
        top.Children.Add(Bar(w * 0.3, 7, t.Text));
        var covers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        for (var i = 0; i < 3; i++)
            covers.Children.Add(new Rectangle { Width = w * 0.13, Height = h * 0.3, RadiusX = 2, RadiusY = 2, Fill = Look.Brush(t.Placeholder) });
        top.Children.Add(covers);
        top.Children.Add(Bar(w * 0.36, 4, Fade(t.Secondary, 0xB4)));
        main.Children.Add(top);
        var resume = new Border
        {
            Width = w * 0.24, Height = 12, CornerRadius = new CornerRadius(6),
            Background = Look.Brush(t.Accent),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new Border { Width = w * 0.12, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Look.Brush(t.OnAccent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        main.Children.Add(resume);

        var preview = new Grid { Width = w, Height = h, Background = Look.Brush(t.Background) };
        preview.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        preview.ColumnDefinitions.Add(new ColumnDefinition());
        preview.Children.Add(sidebar);
        Grid.SetColumn(main, 1);
        preview.Children.Add(main);

        var frame = new Border
        {
            Child = new Border { Child = preview, CornerRadius = new CornerRadius(10), BorderBrush = Look.Brush(Fade(t.Text, 0x24)), BorderThickness = new Thickness(1) },
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(3),
            BorderThickness = new Thickness(2.5),
            BorderBrush = Look.Brush(selected ? p.Accent : Colors.Transparent),
        };

        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        if (selected) name.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 11, Foreground = Look.Brush(p.Accent) });
        name.Children.Add(new TextBlock
        {
            Text = theme.Name,
            FontSize = 12.5,
            FontFamily = Look.Font,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Look.Brush(p.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(frame);
        stack.Children.Add(name);
        var button = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = stack,
            Padding = new Thickness(0),
            Background = Look.Brush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(button, theme.Name);
        ToolTipService.SetToolTip(button, theme.Name);
        return button;

        static Border Bar(double width, double height, Color color) => new()
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(height / 2),
            Background = Look.Brush(color), HorizontalAlignment = HorizontalAlignment.Left,
        };

        static Color Fade(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
    }
}
