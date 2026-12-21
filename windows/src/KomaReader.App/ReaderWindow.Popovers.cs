using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// The small panels that open from items in the reader's menu bar, as the iPad's
/// ReaderBarPanels: Page Layout, Background, Image Adjustments (Adjust, Scan, Night, Paper and
/// Looks), Bookmarks and Book Settings (•••). Every change applies to this book at once and is
/// saved as its own; Use as Defaults under ••• hands the book's settings on to every book.
/// </summary>
public sealed partial class ReaderWindow
{
    // MARK: Building blocks

    /// <summary>A titled panel of a fixed width (the iPad's BarPanel).</summary>
    StackPanel BarPanel(string title, double width = 340)
    {
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(20), Width = width, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            FontFamily = Look.Font,
            Foreground = Look.Brush(chromePalette.Text),
        });
        return panel;
    }

    /// <summary>A caption above a control (the iPad's PanelRow).</summary>
    StackPanel PanelRow(string title, UIElement control)
    {
        var row = new StackPanel { Spacing = 8 };
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(chromePalette.Text),
        });
        row.Children.Add(control);
        return row;
    }

    TextBlock PanelNote(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontFamily = Look.Font,
        Foreground = Look.Brush(chromePalette.Secondary),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A rounded inset list, like the iPad's PanelFill boxes.</summary>
    Border PanelList(UIElement content) => new()
    {
        Child = content,
        CornerRadius = new CornerRadius(12),
        Background = Look.Brush(chromePalette.Hover),
        BorderBrush = Look.Brush(chromePalette.PanelBorder),
        BorderThickness = new Thickness(1),
    };

    static string Percent(double v) => v == 0 ? "Off" : $"{Math.Round(v * 100):0}%";

    static string SignedPercent(double v) => v == 0 ? "Off" : $"{(v > 0 ? "+" : "−")}{Math.Abs(Math.Round(v * 100)):0}%";

    // MARK: Page Layout

    FrameworkElement BuildLayoutPopover(Action close)
    {
        var p = chromePalette;
        var panel = BarPanel("Page Layout");
        var layouts = new[] { ("single", LayoutTitle("single")), ("double", LayoutTitle("double")) };
        panel.Children.Add(PanelRow("Portrait", new MonoChoiceBar<string>(layouts, PortraitLayout, p,
            v => SetOption(o => o.PortraitLayout = v)).Root));
        panel.Children.Add(PanelRow("Landscape", new MonoChoiceBar<string>(layouts, LandscapeLayout, p,
            v => SetOption(o => o.LandscapeLayout = v)).Root));
        panel.Children.Add(new MonoToggleRow("Split Double Pages", SplitDoublePages, p,
            on => SetOption(o => o.SplitDoublePages = on)).Root);
        var strengths = ShadowStrengths.Select(s => (s.Value, s.Title)).ToArray();
        panel.Children.Add(PanelRow("Binding Shadow", new MonoChoiceBar<double>(strengths, NearestShadow(BindingShadow), p,
            v => SetOption(o => o.BindingShadow = v)).Root));
        // The page table (#165): hide, join or shift pages.
        panel.Children.Add(new MonoToggleRow("Shift Pairs by One", book.Record?.PageTable?.Shift == true, p,
            on => EditTable(t => t.Shift = on)).Root);
        panel.Children.Add(new MonoToggleRow("Page Edges", PageEdges, p, on => SetOption(o => o.PageEdges = on)).Root);
        var turns = new[] { "slide", "fade", "instant" }.Select(t => (t, PageTurnTitle(t))).ToArray();
        panel.Children.Add(PanelRow("Page Turn", new MonoChoiceBar<string>(turns, PageTurn, p,
            v => SetOption(o => o.PageTurn = v)).Root));
        // Always shown, so choosing a style never changes the panel's height.
        panel.Children.Add(PanelNote("Page Turn is how a click, an arrow key or the wheel turns the page. Jumps from the page bar or Page Overview are instant."));
        return panel;
    }

    // MARK: Background

    FrameworkElement BuildBackgroundPopover(Action close)
    {
        var p = chromePalette;
        var panel = BarPanel("Background", 360);
        var choices = new[] { "black", "gray", "white", "dynamic", "custom" };
        string Choice(string background) => background is "black" or "gray" or "white" or "dynamic" ? background : "custom";

        var row = new Grid();
        var rings = new List<(string Choice, Ellipse Ring, TextBlock Label, Grid Swatch)>();
        var customHost = new StackPanel { Spacing = 8 };
        var hint = PanelNote("Match Page fills the space around the page with the colour at its edges.");

        UIElement SwatchFill(string choice) => choice switch
        {
            "dynamic" => Look.BackgroundSwatchIcon("dynamic", Colors.Transparent, Color.FromArgb(0x40, p.Text.R, p.Text.G, p.Text.B), size: 34),
            "custom" when ParseHex(Background) is { } color => Look.BackgroundSwatchIcon("custom", color, Color.FromArgb(0x40, p.Text.R, p.Text.G, p.Text.B), size: 34),
            "custom" => RainbowSwatch(34),
            _ => Look.BackgroundSwatchIcon(choice, BackgroundColorFor(choice, CurrentPage), Color.FromArgb(0x40, p.Text.R, p.Text.G, p.Text.B), size: 34),
        };

        void Sync()
        {
            var now = Choice(Background);
            foreach (var (choice, ring, label, swatch) in rings)
            {
                var on = choice == now;
                ring.Opacity = on ? 1 : 0;
                label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                label.Foreground = Look.Brush(on ? p.Text : p.Secondary);
                if (choice == "custom")
                {
                    swatch.Children.RemoveAt(1);
                    swatch.Children.Insert(1, SwatchFill("custom"));
                }
            }
            hint.Visibility = now == "dynamic" ? Visibility.Visible : Visibility.Collapsed;
            customHost.Visibility = now == "custom" ? Visibility.Visible : Visibility.Collapsed;
        }

        // The custom colour while it is being picked; saved once it rests.
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        string? picked = null;
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (picked is { } hex && hex != Background) SetOption(o => o.Background = hex);
            Sync();
        };

        for (var i = 0; i < choices.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var choice = choices[i];
            var swatch = new Grid { Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Center };
            var ring = new Ellipse { Width = 42, Height = 42, Stroke = Look.Brush(p.Text), StrokeThickness = 2.5 };
            swatch.Children.Add(ring);
            swatch.Children.Add(SwatchFill(choice));
            var label = new TextBlock
            {
                Text = choice switch { "dynamic" => "Match", "custom" => "Custom", _ => BackgroundTitle(choice) },
                FontSize = 12,
                FontFamily = Look.Font,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            rings.Add((choice, ring, label, swatch));
            var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(swatch);
            stack.Children.Add(label);
            var button = new Button { Style = Look.PlainButtonStyle, Content = stack, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Look.Brush(Colors.Transparent) };
            ToolTipService.SetToolTip(button, BackgroundTitle(choice == "custom" ? "#" : choice));
            button.Click += (_, _) =>
            {
                switch (choice)
                {
                    case "custom":
                        if (Choice(Background) == "custom") return;
                        SetOption(o => o.Background = "#262626");
                        break;
                    case "dynamic":
                        cache.Clear();
                        SetOption(o => o.Background = "dynamic");
                        break;
                    default:
                        SetOption(o => o.Background = choice);
                        break;
                }
                Sync();
                ShowCustomPicker();
            };
            Grid.SetColumn(button, i);
            row.Children.Add(button);
        }

        void ShowCustomPicker()
        {
            customHost.Children.Clear();
            if (ParseHex(Background) is not { } color) return;
            customHost.Children.Add(new TextBlock { Text = "Custom Color", FontSize = 13.5, FontWeight = FontWeights.Medium, FontFamily = Look.Font, Foreground = Look.Brush(p.Text) });
            var picker = new ColorPicker
            {
                Color = color,
                IsAlphaEnabled = false,
                IsMoreButtonVisible = false,
                IsColorChannelTextInputVisible = false,
                IsHexInputVisible = true,
                IsColorSliderVisible = true,
                ColorSpectrumShape = ColorSpectrumShape.Box,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            picker.ColorChanged += (_, e) =>
            {
                picked = $"#{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}";
                // Shown at once behind the page; saved once it rests.
                root.Background = Look.Brush(Color.FromArgb(255, e.NewColor.R, e.NewColor.G, e.NewColor.B));
                settle.Stop();
                settle.Start();
            };
            customHost.Children.Add(picker);
        }

        Sync();
        ShowCustomPicker();
        panel.Children.Add(row);
        panel.Children.Add(customHost);
        panel.Children.Add(hint);
        return panel;
    }

    static Grid RainbowSwatch(double size)
    {
        var grid = new Grid { Width = size, Height = size };
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        var colors = new[] { Colors.Red, Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta, Colors.Red };
        for (var i = 0; i < colors.Length; i++) brush.GradientStops.Add(new GradientStop { Color = colors[i], Offset = i / (double)(colors.Length - 1) });
        grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = brush });
        return grid;
    }

    // MARK: Image Adjustments

    /// <summary>Which group of adjustments shows; kept while the app runs, so the panel reopens where it was.</summary>
    static string adjustmentsTab = "adjust";

    readonly List<MonoSlider> openSliders = [];

    FrameworkElement BuildAdjustmentsPopover(Action close)
    {
        var p = chromePalette;
        var panel = BarPanel("Image Adjustments", 360);
        openSliders.Clear();
        var tabs = new[] { ("adjust", "Adjust"), ("scan", "Scan"), ("night", "Night"), ("paper", "Paper"), ("looks", "Looks") };
        // Every tab is laid out and only the chosen one shows, so the panel keeps the height of
        // its tallest tab (a panel that resized on each tab jumped).
        var pages = new Grid();
        var pageFor = new Dictionary<string, StackPanel>();
        foreach (var (key, _) in tabs)
        {
            var page = new StackPanel { Spacing = 14 };
            pageFor[key] = page;
            pages.Children.Add(page);
        }
        void ShowTab()
        {
            foreach (var (key, page) in pageFor)
            {
                var on = key == adjustmentsTab;
                page.Opacity = on ? 1 : 0;
                page.IsHitTestVisible = on;
            }
        }
        panel.Children.Add(new MonoChoiceBar<string>(tabs, adjustmentsTab, p, v => { adjustmentsTab = v; ShowTab(); }).Root);
        panel.Children.Add(pages);

        Button compare = null!, reset = null!;
        var refresh = new List<Action>();
        void Refresh()
        {
            var none = CurrentLook.IsNone;
            compare.IsEnabled = !none;
            reset.IsEnabled = !none;
            compare.Opacity = reset.Opacity = none ? 0.4 : 1;
            foreach (var action in refresh) action();
        }

        MonoToggleRow Toggle(string title, Func<PageLook, bool> get, Func<PageLook, bool, PageLook> set)
        {
            MonoToggleRow toggle = null!;
            toggle = new MonoToggleRow(title, get(CurrentLook), p, on =>
            {
                SetLook(set(CurrentLook, on));
                Refresh();
            });
            refresh.Add(() => toggle.IsOn = get(CurrentLook));
            return toggle;
        }

        MonoSlider Slider(string title, double min, Func<PageLook, double> get, Func<PageLook, double, PageLook> set, bool signed)
        {
            var slider = new MonoSlider(title, min, 1, get(CurrentLook), signed ? SignedPercent : Percent, p,
                v => PreviewLook(set(CurrentLook, v)),
                _ => { CommitLook(); Refresh(); });
            openSliders.Add(slider);
            refresh.Add(() => slider.Set(get(CurrentLook)));
            return slider;
        }

        // Adjust
        var adjust = pageFor["adjust"];
        adjust.Children.Add(Toggle("Auto-Fix Scans", l => l.AutoFix, (l, v) => l with { AutoFix = v }).Root);
        adjust.Children.Add(Slider("Brightness", -1, l => l.Brightness, (l, v) => l with { Brightness = v }, true).Root);
        adjust.Children.Add(Slider("Contrast", -1, l => l.Contrast, (l, v) => l with { Contrast = v }, true).Root);
        adjust.Children.Add(Slider("Gamma", -1, l => l.Gamma, (l, v) => l with { Gamma = v }, true).Root);
        var saturation = Slider("Saturation", -1, l => l.Saturation, (l, v) => l with { Saturation = v }, true);
        adjust.Children.Add(saturation.Root);
        refresh.Add(() => saturation.IsEnabled = !CurrentLook.BlackAndWhite);
        adjust.Children.Add(Toggle("Black and White", l => l.BlackAndWhite, (l, v) => l with { BlackAndWhite = v }).Root);
        adjust.Children.Add(PanelNote("Auto-Fix sets each page's white and black from the page itself, so yellowed paper turns white and faded ink black."));

        // Scan
        var scan = pageFor["scan"];
        scan.Children.Add(Slider("Sharpness", 0, l => l.Sharpness, (l, v) => l with { Sharpness = v }, false).Root);
        scan.Children.Add(Slider("Descreen", 0, l => l.Descreen, (l, v) => l with { Descreen = v }, false).Root);
        scan.Children.Add(Slider("Clean Up JPEG", 0, l => l.JpegCleanup, (l, v) => l with { JpegCleanup = v }, false).Root);
        scan.Children.Add(Toggle("Sharper Scaling", l => l.SharperScaling, (l, v) => l with { SharperScaling = v }).Root);
        scan.Children.Add(Toggle("Upscale Small Scans", l => l.Upscale, (l, v) => l with { Upscale = v }).Root);
        var hasCrop = Crop is { IsNone: false };
        var autoTrim = new MonoToggleRow("Auto Trim Margins", AutoTrim, p, on => SetOption(o => o.AutoTrim = on));
        if (hasCrop) { autoTrim.Root.Opacity = 0.4; autoTrim.Root.IsHitTestVisible = false; }
        scan.Children.Add(autoTrim.Root);
        scan.Children.Add(Toggle("Keep Color Pages", l => l.KeepColorPages, (l, v) => l with { KeepColorPages = v }).Root);
        scan.Children.Add(PanelNote(hasCrop
            ? "This book has its own crop, which Auto Trim leaves in place."
            : "Descreen softens printing dots and JPEG blocks. Sharper Scaling resizes pages with Lanczos. Upscale Small Scans doubles pages under 1,800 pixels. Keep Color Pages leaves colour pages alone under Black and White, Auto-Fix and Sepia."));

        // Night
        var night = pageFor["night"];
        MonoToggleRow onlyInDark = null!;
        var nightChoice = new MonoChoiceBar<string>(PageLook.NightModes.Select(m => (m, PageLook.NightTitle(m))).ToArray(), CurrentLook.NightMode, p, v =>
        {
            // Off is saved too, so a book can turn off a Night Mode set in Book Defaults.
            SetLook(CurrentLook with { NightMode = v });
            Refresh();
        });
        refresh.Add(() => nightChoice.SetSelection(CurrentLook.NightMode));
        night.Children.Add(PanelRow("Night Mode", nightChoice.Root));
        onlyInDark = Toggle("Only in Dark Mode", l => l.NightOnlyInDark, (l, v) => l with { NightOnlyInDark = v });
        refresh.Add(() =>
        {
            var off = CurrentLook.NightMode == "off";
            onlyInDark.Root.Opacity = off ? 0.4 : 1;
            onlyInDark.Root.IsHitTestVisible = !off;
        });
        night.Children.Add(onlyInDark.Root);
        night.Children.Add(PanelNote("Sepia warms the page, Dim greys white paper down, and Invert gives dark paper with light ink, keeping colours. Only in Dark Mode follows Windows' app mode."));

        // Paper
        var paper = pageFor["paper"];
        TextBlock paperNote = PanelNote(PageLook.PaperNote(CurrentLook.PaperStock));
        var stockChoice = new MonoChoiceBar<string>(PageLook.PaperStocks.Select(s => (s, PageLook.PaperTitle(s))).ToArray(), CurrentLook.PaperStock, p, v =>
        {
            SetLook(CurrentLook with { PaperStock = v });
            Refresh();
        });
        refresh.Add(() =>
        {
            stockChoice.SetSelection(CurrentLook.PaperStock);
            paperNote.Text = PageLook.PaperNote(CurrentLook.PaperStock);
        });
        paper.Children.Add(PanelRow("Paper", stockChoice.Root));
        paper.Children.Add(Slider("Paper Grain", 0, l => l.PaperGrain, (l, v) => l with { PaperGrain = v }, false).Root);
        paper.Children.Add(Slider("Paper Tone", 0, l => l.PaperTint, (l, v) => l with { PaperTint = v }, false).Root);
        paper.Children.Add(paperNote);

        // Looks (#123)
        BuildLooksTab(pageFor["looks"], Refresh);
        ShowTab();

        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Shows the page with and without the adjustments (press and hold).
        compare = MonoActionButton("Compare", primary: false, (_, _) =>
        {
            FlushSliders();
            close();
            ShowCompare();
        });
        buttons.Children.Add(compare);
        reset = MonoActionButton("Reset", primary: false, (_, _) =>
        {
            SetLook(new PageLook { DarkAppearance = SystemDark });
            Refresh();
        });
        Grid.SetColumn(reset, 2);
        buttons.Children.Add(reset);
        panel.Children.Add(buttons);
        panel.Children.Add(PanelNote("Changes show as you drag."));
        Refresh();
        return panel;
    }

    void BuildLooksTab(StackPanel host, Action refreshPanel)
    {
        var p = chromePalette;
        var listHost = new StackPanel();
        var list = new ScrollViewer { MaxHeight = 220, Content = listHost };
        var listBox = PanelList(list);
        var empty = PanelNote("Save this book's adjustments as a look, then apply it to any other book in one click.");
        host.Children.Add(empty);
        host.Children.Add(listBox);

        void Populate()
        {
            listHost.Children.Clear();
            var saved = NamedLooks;
            empty.Visibility = saved.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            listBox.Visibility = saved.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var dark = SystemDark;
            for (var i = 0; i < saved.Count; i++)
            {
                var named = saved[i];
                if (i > 0) listHost.Children.Add(new Border { Height = 1, Background = Look.Brush(p.Divider), Margin = new Thickness(12, 0, 0, 0) });
                var applied = named.Look(dark) == CurrentLook;
                var rowGrid = new Grid { Padding = new Thickness(12, 6, 6, 6), ColumnSpacing = 4 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition());
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
                nameStack.Children.Add(new FontIcon { Glyph = applied ? "\uEC61" : "\uEA3A", FontSize = 15, Foreground = Look.Brush(applied ? p.Text : p.Secondary) });
                nameStack.Children.Add(new TextBlock { Text = named.Name, FontSize = 14, FontFamily = Look.Font, Foreground = Look.Brush(p.Text), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 });
                var apply = new Button
                {
                    Style = Look.PlainButtonStyle,
                    Content = nameStack,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Look.Brush(Colors.Transparent),
                };
                apply.Click += (_, _) =>
                {
                    SetLook(named.Look(SystemDark));
                    refreshPanel();
                    Populate();
                };
                rowGrid.Children.Add(apply);

                var rename = new PillButton(new FontIcon { Glyph = "\uE70F", FontSize = 13, Foreground = Look.Brush(p.Text) }, $"Rename {named.Name}", p, 30);
                rename.Button.Click += (_, _) =>
                {
                    // The row becomes a name box with Done.
                    rowGrid.Children.Clear();
                    var box = new TextBox { Text = named.Name, FontFamily = Look.Font, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
                    void Finish()
                    {
                        var name = box.Text.Trim();
                        var looks = NamedLooks;
                        if (name.Length > 0 && looks.FirstOrDefault(l => l.Id == named.Id) is { } entry)
                        {
                            entry.Name = name;
                            SaveNamedLooks(looks);
                        }
                        Populate();
                    }
                    box.KeyDown += (_, e) =>
                    {
                        if (e.Key == Windows.System.VirtualKey.Enter) { Finish(); e.Handled = true; }
                    };
                    rowGrid.Children.Add(box);
                    var done = MonoActionButton("Done", primary: false, (_, _) => Finish());
                    Grid.SetColumn(done, 2);
                    rowGrid.Children.Add(done);
                    box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
                };
                Grid.SetColumn(rename.Button, 1);
                rowGrid.Children.Add(rename.Button);

                var delete = new PillButton(new FontIcon { Glyph = "\uE74D", FontSize = 13, Foreground = Look.Brush(p.Text) }, $"Delete {named.Name}", p, 30);
                delete.Button.Click += (_, _) =>
                {
                    SaveNamedLooks(NamedLooks.Where(l => l.Id != named.Id).ToList());
                    Populate();
                };
                Grid.SetColumn(delete.Button, 2);
                rowGrid.Children.Add(delete.Button);
                listHost.Children.Add(rowGrid);
            }
        }

        var nameRow = new Grid { ColumnSpacing = 8 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition());
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nameBox = new TextBox { PlaceholderText = "Name, e.g. 1980s tankobon", FontFamily = Look.Font, FontSize = 13.5 };
        var save = MonoActionButton("Save", primary: false, (_, _) => { });
        save.IsEnabled = false;
        save.Opacity = 0.4;
        void SaveLook()
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0) return;
            SaveNamedLooks(NamedLook.Saving(NamedLooks, name, CurrentLook));
            nameBox.Text = "";
            Populate();
        }
        save.Click += (_, _) => SaveLook();
        nameBox.TextChanged += (_, _) =>
        {
            var any = nameBox.Text.Trim().Length > 0;
            save.IsEnabled = any;
            save.Opacity = any ? 1 : 0.4;
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { SaveLook(); e.Handled = true; }
        };
        nameRow.Children.Add(nameBox);
        Grid.SetColumn(save, 1);
        nameRow.Children.Add(save);
        host.Children.Add(nameRow);
        Populate();
    }

    /// <summary>Shows a look on the pages as a slider moves, without saving it.</summary>
    void PreviewLook(PageLook look)
    {
        previewLook = look;
        previewRender.Stop();
        previewRender.Start();
    }

    /// <summary>Draws the pages on screen again with the previewed look, a moment after the slider last moved.</summary>
    readonly DispatcherTimer previewRender = new() { Interval = TimeSpan.FromMilliseconds(60) };

    void FlushSliders()
    {
        foreach (var slider in openSliders) slider.Flush();
        CommitLook();
    }

    // MARK: Bookmarks

    FrameworkElement BuildBookmarksPopover(Action close)
    {
        var p = chromePalette;
        var panel = BarPanel("Bookmarks", 320);
        var list = Bookmarks;
        if (list.Count == 0)
        {
            panel.Children.Add(PanelNote("No bookmarked pages yet. Click the bookmark button or press B to bookmark the page you're on."));
            return panel;
        }
        var rows = new StackPanel();
        var onScreen = spreads.Count > 0 && current < spreads.Count ? spreads[current].Select(d => d.Page).ToHashSet() : new HashSet<int>();
        void Populate()
        {
            rows.Children.Clear();
            var pages = Bookmarks.Order().ToList();
            for (var i = 0; i < pages.Count; i++)
            {
                var page = pages[i];
                if (i > 0) rows.Children.Add(new Border { Height = 1, Background = Look.Brush(p.Divider), Margin = new Thickness(60, 0, 0, 0) });
                var row = new Grid { Padding = new Thickness(12, 8, 8, 8), ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                var thumb = new Image { Stretch = Stretch.Uniform };
                content.Children.Add(new Border
                {
                    Width = 36,
                    Height = 52,
                    CornerRadius = new CornerRadius(3),
                    Background = Look.Brush(p.Placeholder),
                    Child = thumb,
                });
                _ = LoadBookmarkThumbAsync(thumb, page);
                content.Children.Add(new TextBlock { Text = $"Page {page + 1}", FontSize = 14.5, FontFamily = Look.Font, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });
                if (onScreen.Contains(page))
                    content.Children.Add(new TextBlock { Text = "Showing", FontSize = 12, FontFamily = Look.Font, Foreground = Look.Brush(p.Secondary), VerticalAlignment = VerticalAlignment.Center });
                var open = new Button
                {
                    Style = Look.PlainButtonStyle,
                    Content = content,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Look.Brush(Colors.Transparent),
                };
                open.Click += (_, _) => { close(); GoTo(SpreadLayout.SpreadIndex(page, spreads), dismissChrome: false); };
                row.Children.Add(open);
                var remove = new PillButton(new FontIcon { Glyph = "\uEB90", FontSize = 17, Foreground = Look.Brush(p.Secondary) }, $"Remove Bookmark on Page {page + 1}", p, 30);
                remove.Button.Click += (_, _) =>
                {
                    var next = Bookmarks.ToList();
                    next.Remove(page);
                    Save(() => library.SetPageBookmarks(book, next));
                    UpdateBar();
                    if (next.Count == 0) close();
                    else Populate();
                };
                Grid.SetColumn(remove.Button, 1);
                row.Children.Add(remove.Button);
                rows.Children.Add(row);
            }
        }
        Populate();
        panel.Children.Add(PanelList(new ScrollViewer { MaxHeight = 380, Content = rows }));
        return panel;
    }

    async Task LoadBookmarkThumbAsync(Image image, int page) => image.Source = await ThumbAsync(page);

    // MARK: Book Settings (•••)

    /// <summary>Hands this book's settings on to every book, or drops them (#92), each asked first in place of its row.</summary>
    FrameworkElement BuildBookSettingsPopover(Action close)
    {
        var p = chromePalette;
        var panel = BarPanel("Book Settings", 320);
        var box = new StackPanel();
        var footer = PanelNote("");
        string? confirming = null;

        Button Row(string title, string glyph, bool enabled, Action click)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Width = 20, Foreground = Look.Brush(p.Text) });
            content.Children.Add(new TextBlock { Text = title, FontSize = 14.5, FontFamily = Look.Font, Foreground = Look.Brush(p.Text) });
            var button = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = content,
                MinHeight = 46,
                Padding = new Thickness(12, 0, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Look.Brush(Colors.Transparent),
                IsEnabled = enabled,
                Opacity = enabled ? 1 : 0.4,
            };
            button.Click += (_, _) => click();
            return button;
        }

        StackPanel Confirm(string question, string action, Action perform)
        {
            var stack = new StackPanel { Spacing = 10, Padding = new Thickness(12) };
            stack.Children.Add(new TextBlock { Text = question, FontSize = 13.5, FontFamily = Look.Font, Foreground = Look.Brush(p.Text), TextWrapping = TextWrapping.Wrap });
            var buttons = new Grid();
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons.Children.Add(MonoActionButton("Cancel", primary: false, (_, _) => { confirming = null; Build(); }));
            var go = MonoActionButton(action, primary: true, (_, _) => { perform(); confirming = null; Build(); });
            Grid.SetColumn(go, 2);
            buttons.Children.Add(go);
            stack.Children.Add(buttons);
            return stack;
        }

        void Build()
        {
            box.Children.Clear();
            if (confirming == "defaults")
                box.Children.Add(Confirm("Use this book's settings for every book that hasn't set its own?", "Use as Defaults", () =>
                {
                    UseAsDefaults();
                    Announce("Settings Used as Defaults");
                }));
            else
                box.Children.Add(Row("Use as Defaults for All Books", "\uE930", true, () => { confirming = "defaults"; Build(); }));
            box.Children.Add(new Border { Height = 1, Background = Look.Brush(p.Divider), Margin = new Thickness(44, 0, 0, 0) });
            if (confirming == "reset")
                box.Children.Add(Confirm("Reset this book's reader settings? " + ResetText, "Reset", () =>
                {
                    ResetToDefaults();
                    Announce("Reset to Defaults");
                }));
            else
                box.Children.Add(Row("Reset to Defaults", "\uE7A7", CanReset, () => { confirming = "reset"; Build(); }));
            footer.Text = HasOwnSettings ? "This book has its own settings." : "This book follows the defaults in Settings › Book Defaults.";
        }

        Build();
        panel.Children.Add(PanelList(box));
        panel.Children.Add(footer);
        return panel;
    }

    /// <summary>What Reset to Defaults does, in the reader and in Book Info alike (#90).</summary>
    const string ResetText = "Direction, page layout, fit, background, crop and image adjustments go back to your Book Defaults on all your devices. Reading progress, favorites, bookmarks and tags stay.";
}
