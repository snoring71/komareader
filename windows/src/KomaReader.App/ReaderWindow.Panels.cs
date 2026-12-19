using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Themed iPadOS-style reader popovers and panels (supporting both Light and Dark mode):
/// Page Layout, Background Swatches, Image Adjustments / Night Mode, Bookmarks, Book Info,
/// Page Overview grid, Crop Margins, Hand-Off banner, and End-of-Book card.
/// </summary>
public sealed partial class ReaderWindow
{
    // Hand-off capsule banner (top center, below toolbar).
    readonly Border handOffBar = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(16, 128, 16, 0),
        CornerRadius = new CornerRadius(24),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(18, 8, 10, 8),
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock handOffText = new() { FontSize = 13.5, FontWeight = FontWeights.Medium, FontFamily = Look.Font, VerticalAlignment = VerticalAlignment.Center };
    Button handOffGo = null!, handOffStay = null!;
    int handOffPage;

    // End of book card (centered).
    readonly Border endPanel = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(22),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(28, 24, 28, 24),
        MaxWidth = 420,
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock endHeading = new() { Text = "End of Book", FontSize = 22, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont };
    readonly TextBlock endText = new() { FontSize = 14, FontFamily = Look.Font, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 18) };
    Button endNext = null!, endClose = null!;
    LibraryBook? nextBook;

    // Full-screen Page Overview grid.
    readonly Grid pageTablePanel = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock pageTableTitle = new() { Text = "Page Overview", FontSize = 24, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont };
    readonly TextBlock pageTableHint = new()
    {
        Text = "Click a page to jump there. Right-click to hide, join with the next page, stand alone, or bookmark.",
        FontSize = 13,
        FontFamily = Look.Font,
        TextWrapping = TextWrapping.Wrap,
    };
    MonoToggleRow? shiftToggle;
    Button pageTableDone = null!;
    readonly GridView pageGrid = new()
    {
        IsItemClickEnabled = true,
        SelectionMode = ListViewSelectionMode.None,
        ItemContainerStyle = Look.CleanGridItemStyle,
        Padding = new Thickness(24, 8, 24, 24),
    };

    // Floating Crop Margins panel.
    readonly Border cropPanel = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24),
        CornerRadius = new CornerRadius(18),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(20, 18, 20, 18),
        Width = 300,
        Visibility = Visibility.Collapsed,
    };
    readonly TextBlock cropTitle = new() { Text = "Crop Margins", FontSize = 18, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont };
    readonly TextBlock cropHint = new()
    {
        Text = "Trims every page in percent. Outer and inner edges mirror on left and right pages.",
        FontSize = 12.5,
        FontFamily = Look.Font,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 8),
    };
    readonly Slider cropTop = CropSlider("Top");
    readonly Slider cropBottom = CropSlider("Bottom");
    readonly Slider cropOuter = CropSlider("Outer edge");
    readonly Slider cropInner = CropSlider("Inner edge");
    Button cropSave = null!, cropCancel = null!, cropReset = null!;
    PageCrop? editingCrop;
    bool updatingCrop;

    // Book Info overlay.
    readonly Grid infoOverlay = new() { Visibility = Visibility.Collapsed };
    readonly Border infoBackdrop = new() { Background = Look.Brush(Color.FromArgb(0x66, 0, 0, 0)) };
    readonly Border infoCard = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(20),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(24),
        Width = 440,
    };

    bool PanelOpen => pageTablePanel.Visibility == Visibility.Visible;

    static Slider CropSlider(string header) => new()
    {
        Header = header,
        Minimum = 0,
        Maximum = 30,
        StepFrequency = 0.25,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    Button MonoActionButton(string text, bool primary, RoutedEventHandler click)
    {
        var p = chromePalette;
        var btn = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = new TextBlock
            {
                Text = text,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = Look.Font,
                Foreground = Look.Brush(primary ? p.OnAccent : p.Text),
            },
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(17),
            Background = Look.Brush(primary ? p.Text : p.Hover),
            Tag = primary ? "primary" : "secondary",
        };
        btn.Click += click;
        return btn;
    }

    void RepaintActionButton(Button? btn)
    {
        if (btn is null) return;
        var p = chromePalette;
        var primary = Equals(btn.Tag, "primary");
        btn.Background = Look.Brush(primary ? p.Text : p.Hover);
        if (btn.Content is TextBlock tb) tb.Foreground = Look.Brush(primary ? p.OnAccent : p.Text);
    }

    void BuildOverlays()
    {
        // Hand-off banner.
        var handOff = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        handOffGo = MonoActionButton("Jump", primary: true, (_, _) =>
        {
            handOffBar.Visibility = Visibility.Collapsed;
            GoTo(SpreadLayout.SpreadIndex(handOffPage, spreads));
        });
        handOffStay = MonoActionButton("Not Now", primary: false, (_, _) => handOffBar.Visibility = Visibility.Collapsed);
        handOff.Children.Add(handOffText);
        handOff.Children.Add(handOffGo);
        handOff.Children.Add(handOffStay);
        handOffBar.Child = handOff;
        root.Children.Add(handOffBar);

        // End of book card.
        var end = new StackPanel { Spacing = 6 };
        end.Children.Add(endHeading);
        end.Children.Add(endText);
        var endButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        endNext = MonoActionButton("Read Next Book", primary: true, (_, _) =>
        {
            if (nextBook is null) return;
            Show(library, nextBook);
            Close();
        });
        endClose = MonoActionButton("Close Book", primary: false, (_, _) => Close());
        endButtons.Children.Add(endNext);
        endButtons.Children.Add(endClose);
        end.Children.Add(endButtons);
        endPanel.Child = end;
        root.Children.Add(endPanel);

        BuildPageTable();
        BuildCropPanel();

        // Book Info modal.
        infoBackdrop.Tapped += (_, _) => CloseInfoModal();
        infoOverlay.Children.Add(infoBackdrop);
        infoOverlay.Children.Add(infoCard);
        root.Children.Add(infoOverlay);

        PaintOverlays();
    }

    void PaintOverlays()
    {
        var p = chromePalette;
        handOffBar.Background = Look.Brush(p.PanelFill);
        handOffBar.BorderBrush = Look.Brush(p.PanelBorder);
        handOffText.Foreground = Look.Brush(p.Text);
        RepaintActionButton(handOffGo);
        RepaintActionButton(handOffStay);

        endPanel.Background = Look.Brush(p.PanelFill);
        endPanel.BorderBrush = Look.Brush(p.PanelBorder);
        endHeading.Foreground = Look.Brush(p.Text);
        endText.Foreground = Look.Brush(p.Secondary);
        RepaintActionButton(endNext);
        RepaintActionButton(endClose);

        pageTablePanel.Background = Look.Brush(p.Background);
        pageTableTitle.Foreground = Look.Brush(p.Text);
        pageTableHint.Foreground = Look.Brush(p.Secondary);
        shiftToggle?.ApplyTheme(p);
        RepaintActionButton(pageTableDone);
        if (PanelOpen) RefreshPageTable();

        cropPanel.Background = Look.Brush(p.PanelFill);
        cropPanel.BorderBrush = Look.Brush(p.PanelBorder);
        cropTitle.Foreground = Look.Brush(p.Text);
        cropHint.Foreground = Look.Brush(p.Secondary);
        RepaintActionButton(cropSave);
        RepaintActionButton(cropCancel);
        RepaintActionButton(cropReset);

        infoCard.Background = Look.Brush(p.PanelFill);
        infoCard.BorderBrush = Look.Brush(p.PanelBorder);
    }

    // MARK: Popovers (Page Layout, Background, Image Adjustments, Bookmarks)

    FrameworkElement BuildLayoutPopover()
    {
        var p = chromePalette;
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(20), Width = 320, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock { Text = "Page Layout", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });

        panel.Children.Add(new TextBlock { Text = "Pages", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Secondary) });
        var layoutChoice = new MonoChoiceBar<string>(
            new[] { ("single", "Single Page"), ("double", "Two Pages") },
            LayoutNow,
            p,
            v => SetOption(o => { o.PortraitLayout = v; o.LandscapeLayout = v; }));
        panel.Children.Add(layoutChoice.Root);

        panel.Children.Add(new MonoToggleRow("Split Double Pages", SplitDoublePages, p,
            on => SetOption(o => o.SplitDoublePages = on)).Root);

        panel.Children.Add(new TextBlock { Text = "Binding Shadow", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Secondary) });
        var shadowNow = BindingShadow switch { <= 0.01 => "0", < 0.5 => "0.33", < 0.85 => "0.66", _ => "1" };
        var shadowChoice = new MonoChoiceBar<string>(
            new[] { ("0", "Off"), ("0.33", "Light"), ("0.66", "Medium"), ("1", "Strong") },
            shadowNow,
            p,
            v => SetOption(o => o.BindingShadow = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));
        panel.Children.Add(shadowChoice.Root);

        var shift = book.Record?.PageTable?.Shift == true;
        panel.Children.Add(new MonoToggleRow("Shift Pairs by One", shift, p,
            on => EditTable(t => t.Shift = on)).Root);

        return panel;
    }

    FrameworkElement BuildBackgroundPopover(Action close)
    {
        var p = chromePalette;
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(20), Width = 300, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock { Text = "Background", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });

        var row = new Grid { ColumnSpacing = 8 };
        var choices = new[]
        {
            ("black", "Black", Colors.Black),
            ("gray", "Gray", Color.FromArgb(255, 0x6E, 0x6E, 0x73)),
            ("white", "White", Colors.White),
            ("dynamic", "Match", Colors.Transparent),
        };
        var rings = new List<(string Mode, Ellipse Ring, TextBlock Label)>();
        var hint = new TextBlock
        {
            Text = "Match fills the space around the page with the colour at its edges.",
            FontSize = 12,
            Foreground = Look.Brush(p.Secondary),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Background == "dynamic" ? Visibility.Visible : Visibility.Collapsed,
        };

        void SyncSwatches()
        {
            foreach (var (m, ring, lbl) in rings)
            {
                var on = Background == m;
                ring.Opacity = on ? 1 : 0;
                lbl.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                lbl.Foreground = Look.Brush(on ? p.Text : p.Secondary);
            }
            hint.Visibility = Background == "dynamic" ? Visibility.Visible : Visibility.Collapsed;
        }

        for (var i = 0; i < choices.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var (mode, label, color) = choices[i];

            var swatchHost = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center };
            var ring = new Ellipse
            {
                Width = 44,
                Height = 44,
                Stroke = Look.Brush(p.Text),
                StrokeThickness = 2.5,
            };
            swatchHost.Children.Add(ring);
            swatchHost.Children.Add(Look.BackgroundSwatchIcon(mode, color, Color.FromArgb(0x40, p.Text.R, p.Text.G, p.Text.B), size: 34));

            var lbl = new TextBlock
            {
                Text = label,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            rings.Add((mode, ring, lbl));

            var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(swatchHost);
            stack.Children.Add(lbl);

            var btn = new Button { Style = Look.PlainButtonStyle, Content = stack, HorizontalAlignment = HorizontalAlignment.Stretch };
            btn.Click += (_, _) =>
            {
                if (mode == "dynamic") cache.Clear();
                SetOption(o => o.Background = mode);
                SyncSwatches();
                Announce($"Background: {label}");
            };
            Grid.SetColumn(btn, i);
            row.Children.Add(btn);
        }
        SyncSwatches();
        panel.Children.Add(row);
        panel.Children.Add(hint);
        return panel;
    }

    FrameworkElement BuildAdjustmentsPopover(Action close)
    {
        var p = chromePalette;
        var panel = new StackPanel { Spacing = 14, Padding = new Thickness(20), Width = 330, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock { Text = "Image Adjustments", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });

        panel.Children.Add(new TextBlock { Text = "Night Mode", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Secondary) });
        MonoChoiceBar<string>? nightChoice = null;
        Button? resetBtn = null;
        nightChoice = new MonoChoiceBar<string>(
            new[] { ("off", "Off"), ("sepia", "Sepia"), ("dim", "Dim"), ("invert", "Invert") },
            NightMode,
            p,
            v =>
            {
                // Off is saved too, so a book can turn off a Night Mode set in Book Defaults.
                SetOption(o => o.NightMode = v);
                if (resetBtn is not null) resetBtn.Visibility = Visibility.Visible;
            });
        panel.Children.Add(nightChoice.Root);

        var onlyInDark = new MonoToggleRow("Only in Dark Mode", NightOnlyInDark, p, v =>
        {
            SetOption(o => o.NightOnlyInDark = v);
            if (resetBtn is not null) resetBtn.Visibility = Visibility.Visible;
        });
        panel.Children.Add(onlyInDark.Root);

        panel.Children.Add(new TextBlock
        {
            Text = "Sepia warms the page, Dim lowers glare, and Invert gives dark paper with light ink.",
            FontSize = 12,
            Foreground = Look.Brush(p.Secondary),
            TextWrapping = TextWrapping.Wrap,
        });

        panel.Children.Add(Look.SoftDivider(p));
        panel.Children.Add(new TextBlock { Text = "Controls Appearance", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Look.Brush(p.Secondary) });
        var themeChoice = new MonoChoiceBar<string>(
            new[] { ("system", "System"), ("light", "Light"), ("charcoal", "Charcoal"), ("dark", "Black") },
            library.Settings.Theme,
            p,
            v =>
            {
                library.Settings.Theme = v;
                library.Settings.Save();
                Look.NotifyThemeChanged(v);
                close();
            });
        panel.Children.Add(themeChoice.Root);

        resetBtn = MonoActionButton("Reset Adjustments", primary: false, (_, _) =>
        {
            SetOption(o => { o.NightMode = null; o.NightOnlyInDark = null; });
            nightChoice.SetSelection(NightMode);
            onlyInDark.IsOn = NightOnlyInDark;
            resetBtn!.Visibility = Visibility.Collapsed;
        });
        resetBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        resetBtn.Visibility = Own?.NightMode is not null || Own?.NightOnlyInDark is not null ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(resetBtn);

        return panel;
    }

    FrameworkElement BuildBookmarksPopover(Action close)
    {
        var p = chromePalette;
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(18), Width = 280, RequestedTheme = root.ActualTheme };
        panel.Children.Add(new TextBlock { Text = "Bookmarks", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text) });

        var listHost = new StackPanel { Spacing = 4 };
        void PopulateBookmarks()
        {
            listHost.Children.Clear();
            var list = Bookmarks;
            if (list.Count == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = "No bookmarked pages yet. Press B or tap the bookmark button to save a page.",
                    FontSize = 13,
                    Foreground = Look.Brush(p.Secondary),
                    TextWrapping = TextWrapping.Wrap,
                });
                return;
            }
            foreach (var page in list)
            {
                var rowGrid = new Grid { Height = 36, Padding = new Thickness(10, 0, 6, 0) };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition());
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var goStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                goStack.Children.Add(Look.BookmarkIcon(14, filled: true, p.Text));
                goStack.Children.Add(new TextBlock { Text = $"Page {page + 1}", FontSize = 14, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });

                var goBtn = new Button
                {
                    Style = Look.PlainButtonStyle,
                    Content = goStack,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                goBtn.Click += (_, _) => { close(); GoTo(SpreadLayout.SpreadIndex(page, spreads)); };
                rowGrid.Children.Add(goBtn);

                var remove = new PillButton(Look.CloseIcon(10, p.Secondary), "Remove", p, 26);
                remove.Button.Click += (_, _) =>
                {
                    var next = Bookmarks.ToList();
                    next.Remove(page);
                    Save(() => library.SetPageBookmarks(book, next));
                    UpdateBar();
                    PopulateBookmarks();
                };
                Grid.SetColumn(remove.Button, 1);
                rowGrid.Children.Add(remove.Button);

                listHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = Look.Brush(p.Hover),
                    Child = rowGrid,
                });
            }
        }
        PopulateBookmarks();
        panel.Children.Add(new ScrollViewer { MaxHeight = 240, Content = listHost });

        panel.Children.Add(Look.SoftDivider(p));
        panel.Children.Add(new MonoToggleRow("Bookmark Entire Book", book.IsBookmarked, p,
            on => Save(() => library.SetBookmarked(book, on))).Root);

        return panel;
    }

    // MARK: Book Info Modal

    void ShowInfoModal()
    {
        var p = chromePalette;
        var panel = new StackPanel { Spacing = 14 };
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = "Book Info", FontSize = 20, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont, Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center });
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.HorizontalAlignment = HorizontalAlignment.Right;
        close.Button.Click += (_, _) => CloseInfoModal();
        top.Children.Add(close.Button);
        panel.Children.Add(top);

        var header = new Grid { ColumnSpacing = 14 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var thumbBorder = new Border
        {
            Width = 76,
            Height = 112,
            CornerRadius = new CornerRadius(6),
            Background = Look.Brush(p.Placeholder),
            Child = new Image { Source = coverThumbImage.Source, Stretch = Stretch.UniformToFill },
        };
        header.Children.Add(thumbBorder);

        var meta = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = book.Title, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Brush(p.Text), TextWrapping = TextWrapping.Wrap, MaxLines = 3 });
        if (!string.IsNullOrWhiteSpace(book.Series))
            meta.Children.Add(new TextBlock { Text = book.Series, FontSize = 13, Foreground = Look.Brush(p.Secondary) });
        if (!string.IsNullOrWhiteSpace(book.Author))
            meta.Children.Add(new TextBlock { Text = book.Author, FontSize = 13, Foreground = Look.Brush(p.Secondary) });
        meta.Children.Add(new TextBlock
        {
            Text = source is not null ? $"Page {CurrentPage + 1} of {source.PageCount}" : "",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = Look.Brush(p.Text),
            Margin = new Thickness(0, 4, 0, 0),
        });
        Grid.SetColumn(meta, 1);
        header.Children.Add(meta);
        panel.Children.Add(header);

        var details = new StackPanel { Spacing = 6 };
        void Detail(string k, string v)
        {
            var r = new Grid();
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
            r.ColumnDefinitions.Add(new ColumnDefinition());
            r.Children.Add(new TextBlock { Text = k, FontSize = 13, Foreground = Look.Brush(p.Secondary) });
            var val = new TextBlock { Text = v, FontSize = 13, Foreground = Look.Brush(p.Text), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(val, 1);
            r.Children.Add(val);
            details.Children.Add(r);
        }
        Detail("Format", book.File.Format.ToString().ToUpperInvariant());
        Detail("Direction", rightToLeft ? "Right to Left (Manga)" : "Left to Right");
        if (book.Tags.Count > 0) Detail("Tags", string.Join(", ", book.Tags));
        Detail("Location", book.File.RelativePath);
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Background = Look.Brush(p.Hover),
            Child = details,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.Children.Add(MonoActionButton("Show in Explorer", primary: false, (_, _) =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{book.File.FullPath}\"")));
        actions.Children.Add(MonoActionButton("Done", primary: true, (_, _) => CloseInfoModal()));
        panel.Children.Add(actions);

        infoCard.Child = panel;
        infoOverlay.Visibility = Visibility.Visible;
    }

    void CloseInfoModal()
    {
        infoOverlay.Visibility = Visibility.Collapsed;
        infoCard.Child = null;
        root.Focus(FocusState.Programmatic);
    }

    // MARK: Hand-off & End of Book

    void OfferHandOff()
    {
        if (book.Record?.LatestProgress is not { } latest || latest.Device == library.DeviceId) return;
        if (latest.Progress.UpdatedAt <= handledProgress) return;
        handledProgress = latest.Progress.UpdatedAt;
        if (latest.Progress.Finished || source is null) return;
        var page = Math.Clamp(latest.Progress.Page, 0, source.PageCount - 1);
        if (spreads.Count == 0 || SpreadLayout.SpreadIndex(page, spreads) == current) return;
        handOffPage = page;
        handOffText.Text = $"Jump to page {page + 1} from {DeviceIdentity.DisplayName(latest.Device)}?";
        handOffBar.Visibility = Visibility.Visible;
    }

    void ShowEnd()
    {
        SaveProgress();
        nextBook = library.NextBook(book);
        endText.Text = nextBook is null ? "You've reached the last page of this book." : $"Up next: {nextBook.Title}";
        endNext.Visibility = nextBook is null ? Visibility.Collapsed : Visibility.Visible;
        endPanel.Visibility = Visibility.Visible;
    }

    void HideEnd() => endPanel.Visibility = Visibility.Collapsed;

    // MARK: Page Overview (Page Table)

    void BuildPageTable()
    {
        pageTablePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pageTablePanel.RowDefinitions.Add(new RowDefinition());

        var header = new Grid { Padding = new Thickness(24, 20, 24, 14), ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titles = new StackPanel { Spacing = 4 };
        titles.Children.Add(pageTableTitle);
        titles.Children.Add(pageTableHint);
        header.Children.Add(titles);

        shiftToggle = new MonoToggleRow("Shift Pairs by One", false, chromePalette, on => EditTable(t => t.Shift = on));
        shiftToggle.Root.Width = 190;
        shiftToggle.Root.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(shiftToggle.Root, 1);
        header.Children.Add(shiftToggle.Root);

        pageTableDone = MonoActionButton("Done", primary: true, (_, _) => ClosePanels());
        pageTableDone.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pageTableDone, 2);
        header.Children.Add(pageTableDone);
        pageTablePanel.Children.Add(header);

        pageGrid.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel Width="138" Margin="6,6,6,14" Spacing="6">
                <Border Height="186" CornerRadius="6" BorderThickness="2">
                  <Grid>
                    <Image Stretch="Uniform"/>
                    <Border HorizontalAlignment="Left" VerticalAlignment="Bottom" Margin="5" Padding="6,2,6,2" CornerRadius="6" Background="#CC000000" Visibility="Collapsed">
                      <TextBlock Foreground="White" FontSize="11" FontWeight="SemiBold"/>
                    </Border>
                    <ContentControl HorizontalAlignment="Right" VerticalAlignment="Top" Margin="6" IsTabStop="False" Visibility="Collapsed"/>
                  </Grid>
                </Border>
                <TextBlock HorizontalAlignment="Center" FontSize="12.5" FontWeight="Medium"/>
              </StackPanel>
            </DataTemplate>
            """);
        pageGrid.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not int page || args.ItemContainer.ContentTemplateRoot is not StackPanel cell) return;
            cell.DataContext = page;
            FillPageCell(cell, page);
            args.Handled = true;
        };
        pageGrid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not int page) return;
            ClosePanels();
            if (hidden.Contains(page)) return;
            GoTo(SpreadLayout.SpreadIndex(page, spreads));
        };
        pageGrid.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not int page) return;
            PageMenu(page).ShowAt(e.OriginalSource as FrameworkElement, e.GetPosition(e.OriginalSource as UIElement));
            e.Handled = true;
        };
        Grid.SetRow(pageGrid, 1);
        pageTablePanel.Children.Add(pageGrid);
        root.Children.Add(pageTablePanel);
    }

    void FillPageCell(StackPanel cell, int page)
    {
        var p = chromePalette;
        var frame = (Border)cell.Children[0];
        var inner = (Grid)frame.Child;
        var image = (Image)inner.Children[0];
        var badgeBorder = (Border)inner.Children[1];
        var badgeText = (TextBlock)badgeBorder.Child;
        var markHost = (ContentControl)inner.Children[2];
        var label = (TextBlock)cell.Children[1];

        var isCurrent = spreads.Count > 0 && current < spreads.Count && spreads[current].Any(x => x.Page == page);
        frame.Background = Look.Brush(p.Placeholder);
        frame.BorderBrush = Look.Brush(isCurrent ? p.Text : Colors.Transparent);

        label.Text = $"{page + 1}";
        label.Foreground = Look.Brush(isCurrent ? p.Text : p.Secondary);
        label.FontWeight = isCurrent ? FontWeights.Bold : FontWeights.Medium;

        var notes = new List<string>();
        if (hidden.Contains(page)) notes.Add("Hidden");
        if (book.Record?.PageTable?.Joined.Contains(page) == true) notes.Add("Joined");
        if (book.Record?.PageTable?.Alone.Contains(page) == true) notes.Add("Alone");
        badgeText.Text = string.Join(" · ", notes);
        badgeBorder.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var bookmarked = Bookmarks.Contains(page);
        markHost.Visibility = bookmarked ? Visibility.Visible : Visibility.Collapsed;
        if (bookmarked) markHost.Content = Look.BookmarkIcon(16, filled: true, p.Text);

        frame.Opacity = hidden.Contains(page) ? 0.35 : 1;
        image.Source = thumbs.GetValueOrDefault(page);
        if (image.Source is null) _ = LoadThumbAsync(cell, image, page);
    }

    async Task LoadThumbAsync(StackPanel cell, Image image, int page)
    {
        var thumb = await ThumbAsync(page);
        if (cell.DataContext is int still && still == page) image.Source = thumb;
    }

    MenuFlyout PageMenu(int page)
    {
        var table = book.Record?.PageTable;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action<PageTable> edit)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => EditTable(edit);
            menu.Items.Add(item);
        }
        var isHidden = table?.Hidden.Contains(page) == true;
        Add(isHidden ? "Show Page" : "Hide Page", isHidden ? "\uE7B3" : "\uED1A", t => Toggle(t.Hidden, page));
        var isJoined = table?.Joined.Contains(page) == true;
        Add(isJoined ? "Don't Join with Next Page" : "Join with Next Page", "\uE71B", t => Toggle(t.Joined, page));
        var isAlone = table?.Alone.Contains(page) == true;
        Add(isAlone ? "Pair Normally" : "Stand Alone in Two-Page View", "\uE8A0", t => Toggle(t.Alone, page));

        var marked = Bookmarks.Contains(page);
        var bm = new MenuFlyoutItem { Text = marked ? "Remove Bookmark" : "Bookmark Page", Icon = new FontIcon { Glyph = "\uE8A4" } };
        bm.Click += (_, _) =>
        {
            var pages = Bookmarks.ToList();
            if (!pages.Remove(page)) pages.Add(page);
            Save(() => library.SetPageBookmarks(book, pages));
            RefreshPageTable();
            UpdateBar();
        };
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(bm);
        return menu;
    }

    static void Toggle(List<int> pages, int page)
    {
        if (!pages.Remove(page)) pages.Add(page);
    }

    void EditTable(Action<PageTable> edit)
    {
        var old = book.Record?.PageTable;
        var table = new PageTable
        {
            Hidden = old?.Hidden.ToList() ?? [],
            Joined = old?.Joined.ToList() ?? [],
            Alone = old?.Alone.ToList() ?? [],
            Shift = old?.Shift ?? false,
            Extra = old?.Extra,
        };
        edit(table);
        Save(() => library.SetPageTable(book, table));
        Relayout();
        RefreshPageTable();
    }

    void ShowPageTable()
    {
        if (source is null) return;
        HideEnd();
        if (shiftToggle is not null) shiftToggle.IsOn = book.Record?.PageTable?.Shift == true;
        pageGrid.ItemsSource = Enumerable.Range(0, source.PageCount).ToList();
        pageTablePanel.Visibility = Visibility.Visible;
        chrome.Visibility = Visibility.Collapsed;

        var page = CurrentPage;
        pageGrid.Loaded += Scroll;
        void Scroll(object sender, RoutedEventArgs e)
        {
            pageGrid.Loaded -= Scroll;
            pageGrid.ScrollIntoView(page, ScrollIntoViewAlignment.Leading);
        }
        if (pageGrid.IsLoaded) pageGrid.ScrollIntoView(page, ScrollIntoViewAlignment.Leading);
        pageGrid.Focus(FocusState.Programmatic);
    }

    void RefreshPageTable()
    {
        if (!PanelOpen || pageGrid.ItemsPanelRoot is not { } panel) return;
        foreach (var item in panel.Children)
        {
            if (item is GridViewItem { ContentTemplateRoot: StackPanel cell } && cell.DataContext is int page)
                FillPageCell(cell, page);
        }
    }

    void ClosePanels()
    {
        pageTablePanel.Visibility = Visibility.Collapsed;
        pageGrid.ItemsSource = null;
        chrome.Visibility = Visibility.Visible;
        ApplyPageBackground(CurrentPage);
        root.Focus(FocusState.Programmatic);
    }

    // MARK: Crop Margins

    void BuildCropPanel()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(cropTitle);
        panel.Children.Add(cropHint);
        foreach (var slider in new[] { cropTop, cropBottom, cropOuter, cropInner })
        {
            slider.ValueChanged += (_, _) => { if (!updatingCrop) PreviewCrop(); };
            panel.Children.Add(slider);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        cropSave = MonoActionButton("Save", primary: true, (_, _) => SaveCrop());
        cropCancel = MonoActionButton("Cancel", primary: false, (_, _) => CancelCrop());
        cropReset = MonoActionButton("Reset", primary: false, (_, _) =>
        {
            updatingCrop = true;
            foreach (var slider in new[] { cropTop, cropBottom, cropOuter, cropInner }) slider.Value = 0;
            updatingCrop = false;
            PreviewCrop();
        });
        buttons.Children.Add(cropSave);
        buttons.Children.Add(cropCancel);
        buttons.Children.Add(cropReset);
        panel.Children.Add(buttons);
        cropPanel.Child = panel;
        root.Children.Add(cropPanel);
    }

    void ShowCrop()
    {
        var left = Own?.Crop is { } crop && !crop.IsNone ? crop.RectFor(PageSide.Left) : PageCrop.None;
        updatingCrop = true;
        cropOuter.Value = left[0] * 100;
        cropTop.Value = left[1] * 100;
        cropInner.Value = Math.Max(0, 1 - left[0] - left[2]) * 100;
        cropBottom.Value = Math.Max(0, 1 - left[1] - left[3]) * 100;
        updatingCrop = false;
        HideEnd();
        cropPanel.Visibility = Visibility.Visible;
        PreviewCrop();
    }

    PageCrop CropFromSliders()
    {
        var outer = cropOuter.Value / 100;
        var inner = cropInner.Value / 100;
        var top = cropTop.Value / 100;
        var bottom = cropBottom.Value / 100;
        double[] left = [outer, top, Math.Max(0.05, 1 - outer - inner), Math.Max(0.05, 1 - top - bottom)];
        return new PageCrop { Left = left, Right = PageCrop.Mirror(left), Link = "mirrored" };
    }

    void PreviewCrop()
    {
        editingCrop = CropFromSliders();
        _ = ShowAsync();
    }

    void SaveCrop()
    {
        var crop = CropFromSliders();
        editingCrop = null;
        cropPanel.Visibility = Visibility.Collapsed;
        SetOption(o => o.Crop = crop.IsNone ? null : crop);
        Announce(crop.IsNone ? "Crop Removed" : "Crop Saved");
        root.Focus(FocusState.Programmatic);
    }

    void CancelCrop()
    {
        editingCrop = null;
        cropPanel.Visibility = Visibility.Collapsed;
        _ = ShowAsync();
        root.Focus(FocusState.Programmatic);
    }
}
