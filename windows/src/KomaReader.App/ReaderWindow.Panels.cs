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
/// The reader's larger panels (Light and Dark mode): Book Info, the Page Overview grid, the
/// hand-off banner and the end-of-book card. The menu bar's popovers are in ReaderWindow.Popovers.cs.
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
    NextBook? nextBook;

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
            Background = Look.Brush(primary ? p.Accent : p.Hover),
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
        btn.Background = Look.Brush(primary ? p.Accent : p.Hover);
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
            if (nextBook is not { Book: var next }) return;
            // The same grid or list goes on in the next book.
            Show(shelf, next, context);
            Close();
        });
        endClose = MonoActionButton("Close Book", primary: false, (_, _) => Close());
        endButtons.Children.Add(endNext);
        endButtons.Children.Add(endClose);
        end.Children.Add(endButtons);
        endPanel.Child = end;
        root.Children.Add(endPanel);

        BuildPageTable();
        BuildCropEditor();
        BuildCompare();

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

        infoCard.Background = Look.PanelGlass(p);
        infoCard.BorderBrush = Look.Brush(p.PanelBorder);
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

        // What the PC's ••• menu used to hold: the book's marks, as in the iPad's Book Info.
        // Two to a row, each half the card wide, so long titles like Remove Bookmark always fit.
        var buttons = new List<Button>();
        if (!book.IsFinished)
            buttons.Add(MonoActionButton("Mark as Read", primary: false, (_, _) => { MarkAsRead(); ShowInfoModal(); }));
        if (book.Latest is not null)
            buttons.Add(MonoActionButton("Mark as Unread", primary: false, (_, _) => { MarkAsUnread(); ShowInfoModal(); }));
        var bookmarked = book.IsBookmarked;
        buttons.Add(MonoActionButton(bookmarked ? "Remove Bookmark" : "Bookmark Book", primary: false, (_, _) =>
        {
            Save(() => library.SetBookmarked(book, !bookmarked));
            ShowInfoModal();
        }));
        buttons.Add(MonoActionButton("Show in Explorer", primary: false, (_, _) =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{book.File.FullPath}\"")));
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < buttons.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var b = buttons[i];
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            Grid.SetRow(b, i / 2);
            Grid.SetColumn(b, i % 2);
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);

        var done = MonoActionButton("Done", primary: true, (_, _) => CloseInfoModal());
        done.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(done);

        infoCard.Child = panel;
        infoOverlay.Visibility = Visibility.Visible;
    }

    void CloseInfoModal()
    {
        infoOverlay.Visibility = Visibility.Collapsed;
        infoCard.Child = null;
        root.Focus(FocusState.Programmatic);
    }

    void MarkAsRead()
    {
        // The open book knows its page count even when no device has saved one yet.
        if (source is { PageCount: > 0 } s) Save(() => library.SaveProgress(book, s.PageCount - 1, s.PageCount, finished: true));
        else Save(() => library.MarkRead(book));
        saveSoon.Stop();
        savedSpread = current;
        UpdateBar();
        Announce("Marked as Read");
    }

    void MarkAsUnread()
    {
        Save(() => library.MarkUnread(book));
        tracker?.ReadingAgain();
        GoTo(0);
        // Back on page 1 without saving it: the book stays Unread until a page is turned.
        saveSoon.Stop();
        savedSpread = current;
        UpdateBar();
        Announce("Marked as Unread");
    }

    // MARK: Hand-off & End of Book

    void OfferHandOff()
    {
        if (book.Record?.LatestProgress is not { } latest || latest.Device == library.DeviceId) return;
        if (latest.Progress.UpdatedAt <= handledProgress) return;
        // Older than a page turned here that isn't saved yet.
        if (saveSoon.IsEnabled && latest.Progress.UpdatedAt <= turnedAt) return;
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
        nextBook = NextBook.After(book, context, shelf.Books);
        endText.Text = nextBook is null ? "You've reached the last page of this book." : $"{nextBook.Heading}: {nextBook.Book.Title}";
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
}
