using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Reusable monochrome controls styled after the iPadOS app, with explicit pointer/active states
/// so theme switches (Light ↔ Dark) are instant and zero default WinUI accent chrome leaks through.
/// </summary>
public sealed class PillButton
{
    public Button Button { get; }
    Palette palette;
    bool hovered, pressed, isOn, isOpen;
    Color? activeTint;

    public PillButton(UIElement? icon, string tip, Palette p, double size = 38)
    {
        palette = p;
        Button = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = icon,
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ToolTipService.SetToolTip(Button, tip);
        AutomationProperties.SetName(Button, tip);
        Button.PointerEntered += (_, _) => { hovered = true; UpdateFill(); };
        Button.PointerExited += (_, _) => { hovered = false; pressed = false; UpdateFill(); };
        Button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { pressed = true; UpdateFill(); }), true);
        Button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { pressed = false; UpdateFill(); }), true);
        UpdateFill();
    }

    public void SetState(bool on, Color? tint = null, bool open = false)
    {
        isOn = on;
        activeTint = tint;
        isOpen = open;
        UpdateFill();
    }

    public void SetIcon(UIElement icon) => Button.Content = icon;

    public void SetTooltip(string tip)
    {
        ToolTipService.SetToolTip(Button, tip);
        AutomationProperties.SetName(Button, tip);
    }

    public void ApplyTheme(Palette p)
    {
        palette = p;
        UpdateFill();
    }

    void UpdateFill()
    {
        Color bg;
        if (isOn)
        {
            bg = activeTint is { } t
                ? Color.FromArgb((byte)(pressed ? 0x50 : hovered ? 0x45 : 0x35), t.R, t.G, t.B)
                : palette.Accent;
        }
        else if (pressed)
        {
            bg = palette.Pressed;
        }
        else if (hovered || isOpen)
        {
            bg = palette.Hover;
        }
        else
        {
            bg = Colors.Transparent;
        }
        Button.Background = Look.Brush(bg);
    }
}

/// <summary>
/// A borderless frosted search pill matching the iPadOS "Search books" bar, with leading
/// magnifying glass, deterministic placeholder, and clear button (zero WinUI blue focus underline).
/// </summary>
public sealed class CleanSearchPill
{
    public Border Pill { get; }
    public TextBox Box { get; }
    readonly ContentControl lensHost = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
    readonly TextBlock placeholder = new()
    {
        Text = "Search books",
        FontSize = 14.5,
        FontFamily = Look.Font,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };
    readonly PillButton clearButton;

    public event Action<string>? TextChanged;

    public string Text
    {
        get => Box.Text;
        set => Box.Text = value;
    }

    public CleanSearchPill(Palette p, double width = 270, double height = 44)
    {
        Box = new TextBox
        {
            Style = Look.BorderlessTextBoxStyle,
            FontSize = 14.5,
            FontFamily = Look.Font,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(Box, "Search books");

        clearButton = new PillButton(Look.CloseIcon(11, p.Secondary), "Clear search", p, 26);
        clearButton.Button.Visibility = Visibility.Collapsed;
        clearButton.Button.Margin = new Thickness(4, 0, 4, 0);
        clearButton.Button.Click += (_, _) => { Box.Text = ""; Box.Focus(FocusState.Programmatic); };

        var grid = new Grid { Width = width };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(lensHost);
        var textLayer = new Grid { VerticalAlignment = VerticalAlignment.Center };
        textLayer.Children.Add(placeholder);
        textLayer.Children.Add(Box);
        Grid.SetColumn(textLayer, 1);
        grid.Children.Add(textLayer);
        Grid.SetColumn(clearButton.Button, 2);
        grid.Children.Add(clearButton.Button);

        Pill = Look.Pill(grid, p, height, horizontalPadding: 2);
        Pill.Tapped += (_, _) => Box.Focus(FocusState.Programmatic);

        Box.TextChanged += (_, _) =>
        {
            var empty = string.IsNullOrEmpty(Box.Text);
            placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            clearButton.Button.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            TextChanged?.Invoke(Box.Text);
        };

        ApplyTheme(p);
    }

    public void Focus() => Box.Focus(FocusState.Keyboard);

    public void ApplyTheme(Palette p)
    {
        Look.PaintPill(Pill, p);
        lensHost.Content = Look.SearchIcon(16, p.Text);
        placeholder.Foreground = Look.Brush(p.Secondary);
        Box.Foreground = Look.Brush(p.Text);
        clearButton.ApplyTheme(p);
        clearButton.SetIcon(Look.CloseIcon(11, p.Secondary));
    }
}

/// <summary>
/// A monochrome segmented choice bar matching the iPadOS <c>ChoiceBar</c>:
/// solid inverted pill for the selected option on a subtle rounded track.
/// </summary>
public sealed class MonoChoiceBar<T> where T : notnull
{
    public Border Root { get; }
    readonly List<(T Value, Button Button, TextBlock Label)> buttons = [];
    readonly Action<T> onSelect;
    Palette palette;
    T selected;

    public MonoChoiceBar((T Value, string Label)[] options, T current, Palette p, Action<T> onSelect)
    {
        palette = p;
        selected = current;
        this.onSelect = onSelect;

        var grid = new Grid { ColumnSpacing = 2 };
        for (var i = 0; i < options.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var (value, text) = options[i];
            var label = new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontFamily = Look.Font,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var btn = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = label,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(10, 0, 10, 0),
            };
            btn.Click += (_, _) =>
            {
                if (EqualityComparer<T>.Default.Equals(selected, value)) return;
                selected = value;
                Paint();
                this.onSelect(value);
            };
            Grid.SetColumn(btn, i);
            grid.Children.Add(btn);
            buttons.Add((value, btn, label));
        }

        Root = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Paint();
    }

    public void SetSelection(T value)
    {
        selected = value;
        Paint();
    }

    public void ApplyTheme(Palette p)
    {
        palette = p;
        Paint();
    }

    void Paint()
    {
        Root.Background = Look.Brush(palette.Hover);
        foreach (var (value, btn, label) in buttons)
        {
            var on = EqualityComparer<T>.Default.Equals(value, selected);
            btn.Background = Look.Brush(on ? palette.Accent : Colors.Transparent);
            label.Foreground = Look.Brush(on ? palette.OnAccent : palette.Text);
            label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}

/// <summary>
/// Monochrome pill toggle matching the iPadOS <c>MonoToggleStyle</c>: solid black/white track
/// with inverted circular knob when on, soft grey track with white knob when off.
/// </summary>
public sealed class MonoToggleRow
{
    public Grid Root { get; }
    readonly TextBlock label;
    readonly Border track;
    readonly Ellipse knob;
    readonly Action<bool> onChanged;
    Palette palette;
    bool isOn;

    public bool IsOn
    {
        get => isOn;
        set { isOn = value; Paint(); }
    }

    public MonoToggleRow(string title, bool initial, Palette p, Action<bool> onChanged)
    {
        palette = p;
        isOn = initial;
        this.onChanged = onChanged;

        label = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            VerticalAlignment = VerticalAlignment.Center,
        };
        knob = new Ellipse
        {
            Width = 22,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2),
        };
        track = new Border
        {
            Width = 44,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Child = knob,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Root = new Grid { Height = 34, Background = Look.Brush(Colors.Transparent) };
        Root.ColumnDefinitions.Add(new ColumnDefinition());
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Root.Children.Add(label);
        Grid.SetColumn(track, 1);
        Root.Children.Add(track);
        Root.Tapped += (_, _) =>
        {
            isOn = !isOn;
            Paint();
            this.onChanged(isOn);
        };
        Paint();
    }

    public void ApplyTheme(Palette p)
    {
        palette = p;
        Paint();
    }

    void Paint()
    {
        label.Foreground = Look.Brush(palette.Text);
        track.Background = Look.Brush(isOn ? palette.Accent : palette.ToggleOffFill);
        knob.Fill = Look.Brush(isOn ? palette.OnAccent : Colors.White);
        knob.HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }
}

/// <summary>
/// Custom iPadOS-style page scrubber: crisp monochrome rounded track, correct LTR and RTL fill
/// direction, sleek white pill thumb (34x22), and orange bookmark tick marks above the track.
/// Completely avoids WinUI Slider's default blue inner-dot thumb and template quirks.
/// </summary>
public sealed class PillScrubber
{
    public Grid Root { get; }
    readonly Canvas tickLayer = new() { Height = 8, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
    readonly Border trackBg = new() { Height = 5, CornerRadius = new CornerRadius(2.5), VerticalAlignment = VerticalAlignment.Center };
    readonly Border trackFill = new() { Height = 5, CornerRadius = new CornerRadius(2.5), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border thumb = new()
    {
        Width = 34,
        Height = 22,
        CornerRadius = new CornerRadius(11),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        BorderThickness = new Thickness(0.75),
    };

    int pageCount = 1;
    int currentPage;
    bool rightToLeft;
    IReadOnlyList<int> bookmarks = Array.Empty<int>();
    bool dragging;

    /// <summary>Raised continuously while dragging or when clicking a position (0-based page index).</summary>
    public event Action<int>? PageSelected;
    /// <summary>Raised while hovering or dragging with (0-based page, x position relative to Root).</summary>
    public event Action<int, double>? HoverChanged;
    /// <summary>Raised when the pointer leaves and is not dragging.</summary>
    public event Action? HoverEnded;

    public PillScrubber(Palette p)
    {
        Root = new Grid
        {
            Height = 36,
            Background = Look.Brush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Root.Children.Add(tickLayer);
        Root.Children.Add(trackBg);
        Root.Children.Add(trackFill);
        Root.Children.Add(thumb);

        Root.SizeChanged += (_, _) => LayoutVisuals();
        Root.PointerPressed += OnPointerPressed;
        Root.PointerMoved += OnPointerMoved;
        Root.PointerReleased += OnPointerReleased;
        Root.PointerCaptureLost += (_, _) => { dragging = false; HoverEnded?.Invoke(); };
        Root.PointerExited += (_, _) => { if (!dragging) HoverEnded?.Invoke(); };

        ApplyTheme(p);
    }

    public void Configure(int count, int page, bool rtl, IReadOnlyList<int> bookmarkPages)
    {
        pageCount = Math.Max(1, count);
        currentPage = Math.Clamp(page, 0, pageCount - 1);
        rightToLeft = rtl;
        bookmarks = bookmarkPages;
        LayoutVisuals();
    }

    public void ApplyTheme(Palette p)
    {
        trackBg.Background = Look.Brush(p.TrackFill);
        trackFill.Background = Look.Brush(p.Accent);
        thumb.Background = Look.Brush(p.ThumbFill);
        thumb.BorderBrush = Look.Brush(Color.FromArgb(0x28, 0, 0, 0));
        LayoutVisuals();
    }

    double ThumbHalf => thumb.Width / 2;

    double TrackSpan => Math.Max(1, Root.ActualWidth - thumb.Width);

    int PageFromX(double x)
    {
        if (pageCount <= 1) return 0;
        var frac = Math.Clamp((x - ThumbHalf) / TrackSpan, 0, 1);
        if (rightToLeft) frac = 1 - frac;
        return Math.Clamp((int)Math.Round(frac * (pageCount - 1)), 0, pageCount - 1);
    }

    void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;
        dragging = true;
        Root.CapturePointer(e.Pointer);
        var x = e.GetCurrentPoint(Root).Position.X;
        var page = PageFromX(x);
        currentPage = page;
        LayoutVisuals();
        HoverChanged?.Invoke(page, x);
        PageSelected?.Invoke(page);
        e.Handled = true;
    }

    void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(Root).Position.X;
        var page = PageFromX(x);
        HoverChanged?.Invoke(page, x);
        if (!dragging) return;
        if (page != currentPage)
        {
            currentPage = page;
            LayoutVisuals();
            PageSelected?.Invoke(page);
        }
        e.Handled = true;
    }

    void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        Root.ReleasePointerCapture(e.Pointer);
        var x = e.GetCurrentPoint(Root).Position.X;
        var page = PageFromX(x);
        currentPage = page;
        LayoutVisuals();
        PageSelected?.Invoke(page);
        HoverEnded?.Invoke();
        e.Handled = true;
    }

    void LayoutVisuals()
    {
        var w = Root.ActualWidth;
        if (w <= thumb.Width) return;
        var span = TrackSpan;
        var progress = pageCount > 1 ? (double)currentPage / (pageCount - 1) : 0;
        // In RTL manga, page 0 starts on the right and fills leftward as you read (matching iPadOS screenshots).
        var pos = rightToLeft ? 1 - progress : progress;
        var centerX = ThumbHalf + pos * span;

        thumb.Margin = new Thickness(centerX - ThumbHalf, 0, 0, 0);
        if (rightToLeft)
        {
            trackFill.HorizontalAlignment = HorizontalAlignment.Right;
            trackFill.Width = Math.Max(0, w - centerX);
        }
        else
        {
            trackFill.HorizontalAlignment = HorizontalAlignment.Left;
            trackFill.Width = Math.Max(0, centerX);
        }

        // Orange bookmark ticks above the track.
        tickLayer.Children.Clear();
        if (pageCount > 1 && bookmarks.Count > 0)
        {
            var orange = Look.Brush(Palette.Bookmark);
            foreach (var bp in bookmarks)
            {
                if (bp < 0 || bp >= pageCount) continue;
                var bf = (double)bp / (pageCount - 1);
                var bx = ThumbHalf + (rightToLeft ? 1 - bf : bf) * span;
                var tick = new Border
                {
                    Width = 3,
                    Height = 7,
                    CornerRadius = new CornerRadius(1.5),
                    Background = orange,
                };
                Canvas.SetLeft(tick, bx - 1.5);
                Canvas.SetTop(tick, 0);
                tickLayer.Children.Add(tick);
            }
        }
    }
}

/// <summary>
/// A titled slider with its value on the right, like the iPad's adjustment rows: monochrome
/// (no accent colour), snapping to Off near zero and to whole percents. <c>changed</c> runs as it
/// moves; <c>committed</c> once it has rested for half a second.
/// </summary>
public sealed class MonoSlider
{
    public StackPanel Root { get; }
    public Slider Slider { get; }
    readonly TextBlock title;
    readonly TextBlock value;
    readonly Func<double, string> format;
    readonly Action<double> commit;
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    bool setting;

    public MonoSlider(string text, double minimum, double maximum, double current, Func<double, string> format, Palette p,
        Action<double> changed, Action<double> committed)
    {
        this.format = format;
        commit = committed;
        title = new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeights.Medium, FontFamily = Look.Font, Foreground = Look.Brush(p.Text) };
        value = new TextBlock
        {
            Text = format(current),
            FontSize = 13.5,
            FontFamily = Look.Font,
            Foreground = Look.Brush(p.Secondary),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var header = new Grid();
        header.Children.Add(title);
        header.Children.Add(value);
        Slider = new Slider
        {
            Minimum = minimum * 100,
            Maximum = maximum * 100,
            StepFrequency = 1,
            Value = current * 100,
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, -4, 0, -6),
        };
        Paint(p);
        Slider.ValueChanged += (_, e) =>
        {
            if (setting) return;
            // Snap to the plain page near zero, so it is easy to turn an effect off.
            var v = Math.Abs(e.NewValue) < 3 ? 0 : Math.Round(e.NewValue) / 100;
            if (v == 0 && e.NewValue != 0) { setting = true; Slider.Value = 0; setting = false; }
            this.value.Text = this.format(v);
            changed(v);
            settle.Stop();
            settle.Start();
        };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            committed(Math.Abs(Slider.Value) < 3 ? 0 : Math.Round(Slider.Value) / 100);
        };
        Root = new StackPanel { Spacing = 2 };
        Root.Children.Add(header);
        Root.Children.Add(Slider);
    }

    public bool IsEnabled
    {
        get => Slider.IsEnabled;
        set { Slider.IsEnabled = value; Root.Opacity = value ? 1 : 0.4; }
    }

    /// <summary>Sets the value without telling anyone (a reset, a look applied).</summary>
    public void Set(double v)
    {
        setting = true;
        Slider.Value = v * 100;
        setting = false;
        value.Text = format(v);
    }

    /// <summary>Saves at once a value still waiting to settle (the panel is closing).</summary>
    public void Flush()
    {
        if (!settle.IsEnabled) return;
        settle.Stop();
        commit(Math.Abs(Slider.Value) < 3 ? 0 : Math.Round(Slider.Value) / 100);
    }

    void Paint(Palette p)
    {
        // The slider's own colours, so no accent blue shows (#55).
        var fill = Look.Brush(p.Accent);
        var track = Look.Brush(p.TrackFill);
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            Slider.Resources[key] = fill;
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed" })
            Slider.Resources[key] = track;
        Slider.Resources["SliderTrackValueFillDisabled"] = Look.Brush(p.Secondary);
        Slider.Resources["SliderThumbBackgroundDisabled"] = Look.Brush(p.Secondary);
    }
}
