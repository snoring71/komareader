using System.Numerics;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Book cells, cover cache, borderless rounded cover art, Cover Info overlay, cloud badge,
/// flush Read tab, and smooth hover elevation + diagonal glass sheen animation.
/// </summary>
public sealed partial class LibraryWindow
{
    readonly Dictionary<string, (BitmapImage Image, long Used)> bitmaps = [];
    long uses;

    static DataTemplate? cachedBookCellTemplate;

    /// <summary>
    /// Book cell template:
    /// - Row 0: Fixed-height icon row ABOVE cover (Heart, Bookmark, Tag slots on left; % or flush ReadTab on right).
    /// - Row 1: Borderless cover frame with hardware-accelerated rounded shadow, hover lift/scale,
    ///          diagonal sheen overlay, Cover Info overlay, and cloud badge.
    /// - Row 2: Two-line title below (hidden when Show Titles is off or Cover Info is on).
    /// </summary>
    static DataTemplate BookCellTemplate() => cachedBookCellTemplate ??= (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <StackPanel Width="136" Margin="7,4,7,14" Spacing="0" Background="Transparent">
            <Grid Height="22">
              <StackPanel Orientation="Horizontal" Spacing="5" Margin="7,0,0,4" VerticalAlignment="Bottom">
                <ContentControl IsTabStop="False"/>
                <ContentControl IsTabStop="False"/>
                <ContentControl IsTabStop="False"/>
              </StackPanel>
              <TextBlock HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="0,0,7,4" FontSize="11.5" FontWeight="SemiBold"/>
              <Border HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="0,0,7,0" CornerRadius="6,6,0,0" Width="30" Height="19" Visibility="Collapsed">
                <ContentControl IsTabStop="False" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,1,0,0"/>
              </Border>
            </Grid>
            <Grid>
              <Border IsHitTestVisible="False"/>
              <Rectangle IsHitTestVisible="False"/>
              <Border CornerRadius="6" BorderThickness="0">
                <Grid>
                  <TextBlock Margin="8" TextWrapping="Wrap" VerticalAlignment="Center" HorizontalAlignment="Center" TextAlignment="Center" FontSize="12" FontWeight="SemiBold"/>
                  <Image Stretch="UniformToFill" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  <Border IsHitTestVisible="False" Opacity="0"/>
                  <Grid Visibility="Collapsed" IsHitTestVisible="False">
                    <Border VerticalAlignment="Top" Background="#9E000000" Padding="7,4,7,4">
                      <TextBlock Foreground="White" FontSize="10.5" FontWeight="Medium" TextWrapping="Wrap" MaxLines="2"/>
                    </Border>
                    <Border VerticalAlignment="Bottom" Background="#9E000000" Padding="7,5,7,5">
                      <TextBlock Foreground="White" FontSize="11.5" FontWeight="SemiBold" TextWrapping="Wrap" MaxLines="2"/>
                    </Border>
                  </Grid>
                  <Border HorizontalAlignment="Right" VerticalAlignment="Top" Margin="6" Width="26" Height="26" CornerRadius="13" Visibility="Collapsed" IsHitTestVisible="False">
                    <ContentControl IsTabStop="False" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                </Grid>
              </Border>
            </Grid>
            <TextBlock TextTrimming="CharacterEllipsis" MaxLines="2" TextWrapping="Wrap" FontSize="13.2" FontWeight="SemiBold" LineHeight="17.5" Margin="0,7,0,0"/>
          </StackPanel>
        </DataTemplate>
        """);

    /// <summary>Creates a standalone cell for the Continue Reading and Up Next horizontal shelves.</summary>
    StackPanel MakeShelfCell(LibraryBook book, bool upNext)
    {
        var cell = (StackPanel)BookCellTemplate().LoadContent();
        cell.Margin = new Thickness(0, 4, 0, 2);
        cell.DataContext = book;
        Fill(cell, book, withCover: true, allowCoverInfo: false);
        cell.DoubleTapped += (_, e) => { QueueOpen(book); e.Handled = true; };
        cell.RightTapped += (_, e) =>
        {
            ContextMenu(book, inUpNext: upNext).ShowAt(cell, e.GetPosition(cell));
            e.Handled = true;
        };
        return cell;
    }

    void FillCell(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is BookGroup group && args.ItemContainer.ContentTemplateRoot is StackPanel groupCell)
        {
            groupCell.DataContext = group;
            FillGroup(groupCell, group);
            args.Handled = true;
            return;
        }
        if (args.InRecycleQueue || args.Item is not LibraryBook book || args.ItemContainer.ContentTemplateRoot is not StackPanel cell) return;
        cell.DataContext = book;
        if (args.Phase == 0)
        {
            var ready = bitmaps.ContainsKey(book.BookId);
            Fill(cell, book, withCover: ready, allowCoverInfo: true);
            // Only what is still missing: the cover, or the shadow of a tile not laid out yet.
            if (!ready || !HasShadow(cell)) args.RegisterUpdateCallback(1, FillCell);
        }
        else
        {
            FillShadow(cell);
            FillCover(cell, Bitmap(book));
        }
        args.Handled = true;
    }

    void Refresh(LibraryBook book)
    {
        if (grid.ContainerFromItem(book) is SelectorItem { ContentTemplateRoot: StackPanel cell })
            Fill(cell, book, withCover: true, allowCoverInfo: true);
        RefreshShelfCell(continueRow, book);
        RefreshShelfCell(upNextRow, book);
    }

    void RefreshShelfCell(StackPanel row, LibraryBook book)
    {
        foreach (var child in row.Children)
        {
            if (child is StackPanel cell && ReferenceEquals(cell.DataContext, book))
                Fill(cell, book, withCover: true, allowCoverInfo: false);
        }
    }

    void RefreshCover(string bookId)
    {
        bitmaps.Remove(bookId);
        RefreshHistoryCovers(bookId);
        var book = library?.Book(bookId);
        if (book is not null) Refresh(book);
    }

    void RefreshVisibleCells()
    {
        if (grid.ItemsPanelRoot is { } panel)
        {
            foreach (var item in panel.Children)
            {
                if (item is SelectorItem { ContentTemplateRoot: StackPanel cell } && cell.DataContext is LibraryBook book)
                    Fill(cell, book, withCover: true, allowCoverInfo: true);
                else if (item is SelectorItem { ContentTemplateRoot: StackPanel groupCell } && groupCell.DataContext is BookGroup group)
                    FillGroup(groupCell, group);
            }
        }
        foreach (var row in new[] { continueRow, upNextRow })
        {
            foreach (var child in row.Children)
            {
                if (child is StackPanel cell && cell.DataContext is LibraryBook book)
                    Fill(cell, book, withCover: true, allowCoverInfo: false);
            }
        }
    }

    BitmapImage? Bitmap(LibraryBook book)
    {
        if (covers?.Get(book) is not { } path) return null;
        var width = (int)(BaseWidth * settings.GridScale * (root.XamlRoot?.RasterizationScale ?? 1));
        if (bitmaps.TryGetValue(book.BookId, out var entry) && entry.Image.DecodePixelWidth >= width)
        {
            bitmaps[book.BookId] = (entry.Image, ++uses);
            return entry.Image;
        }
        var image = new BitmapImage
        {
            CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            DecodePixelWidth = Math.Max(64, width),
            DecodePixelType = DecodePixelType.Physical,
            UriSource = new Uri(path),
        };
        bitmaps[book.BookId] = (image, ++uses);
        if (bitmaps.Count > 800)
        {
            foreach (var old in bitmaps.OrderBy(p => p.Value.Used).Take(200).Select(p => p.Key).ToList())
                bitmaps.Remove(old);
        }
        return image;
    }

    /// <summary>
    /// Attaches a subtle physical lift + micro-scale + soft diagonal glass sheen on mouse hover
    /// once per recycled cell container.
    /// </summary>
    void EnsureHoverAnimation(StackPanel cell, Grid art, Border shadowHost, Rectangle maskRect, Border sheen)
    {
        if (Equals(cell.Tag, "hover-wired")) return;
        cell.Tag = "hover-wired";

        art.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(190) };
        art.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(190) };
        sheen.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };

        var sheenBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        sheenBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF), Offset = 0 });
        sheenBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), Offset = 0.32 });
        sheenBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.62 });
        sheen.Background = sheenBrush;

        cell.PointerEntered += (_, _) =>
        {
            art.Translation = new Vector3(0, -3.5f, 0);
            art.Scale = new Vector3(1.024f, 1.024f, 1f);
            sheen.Opacity = 1;
            try { Look.ApplyRoundedShadow(shadowHost, maskRect, art.Width, art.Height, CornerRadius, ShadowStrength, ShadowDirection, palette, elevated: true); }
            catch (Exception) { }
        };
        cell.PointerExited += (_, _) =>
        {
            art.Translation = Vector3.Zero;
            art.Scale = Vector3.One;
            sheen.Opacity = 0;
            try { Look.ApplyRoundedShadow(shadowHost, maskRect, art.Width, art.Height, CornerRadius, ShadowStrength, ShadowDirection, palette, elevated: false); }
            catch (Exception) { }
        };
    }

    static bool HasShadow(StackPanel cell) => Look.HasRoundedShadow((Border)((Grid)cell.Children[1]).Children[0]);

    void FillShadow(StackPanel cell)
    {
        var art = (Grid)cell.Children[1];
        try { Look.ApplyRoundedShadow((Border)art.Children[0], (Rectangle)art.Children[1], art.Width, art.Height, CornerRadius, ShadowStrength, ShadowDirection, palette, elevated: false); }
        catch (Exception) { }
    }

    /// <summary>The cover, or the title in its place until there is one.</summary>
    void FillCover(StackPanel cell, BitmapImage? bitmap)
    {
        var frame = (Border)((Grid)cell.Children[1]).Children[2];
        var inner = (Grid)frame.Child;
        ((Image)inner.Children[1]).Source = bitmap;
        ((TextBlock)inner.Children[0]).Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        // Transparent once bitmap is ready so no placeholder fringe ever appears around rounded corners.
        frame.Background = Look.Brush(bitmap is null ? palette.Placeholder : Colors.Transparent);
    }

    void Fill(StackPanel cell, LibraryBook book, bool withCover, bool allowCoverInfo)
    {
        var p = palette;
        var width = Snap(BaseWidth * settings.GridScale);
        var height = Snap(width / CoverAspect);
        var radius = CornerRadius;
        var iconSize = Math.Clamp(width * 0.095, 10.5, 19);
        var edgeInset = Math.Max(radius, 3) + iconSize * 0.18;

        cell.Width = width;
        ClearGroupLook(cell);

        // Row 0: Status mark row ABOVE the cover (fixed height, zero overlap/clipping).
        var marks = (Grid)cell.Children[0];
        var tabHeight = Math.Round(iconSize * 1.65);
        marks.Height = Math.Max(Math.Round(iconSize + 7), tabHeight);

        var slots = (StackPanel)marks.Children[0];
        slots.Margin = new Thickness(edgeInset, 0, 0, 5);
        slots.Spacing = iconSize * 0.42;
        SetMark((ContentControl)slots.Children[0], book.IsFavorite, iconSize, p.ThemeId, () => Look.Heart(iconSize, true, p.Text));
        SetMark((ContentControl)slots.Children[1], book.HasBookmarks, iconSize, p.ThemeId, () => Look.BookmarkIcon(iconSize, true, p.Text));
        SetMark((ContentControl)slots.Children[2], book.Tags.Count > 0, iconSize, p.ThemeId, () => Look.TagIcon(iconSize));

        var percent = (TextBlock)marks.Children[1];
        percent.FontSize = iconSize;
        percent.FontFamily = Look.Font;
        percent.Foreground = Look.Brush(p.Secondary);
        percent.Margin = new Thickness(0, 0, edgeInset, 4);
        percent.Text = book.IsInProgress ? $"{(int)(book.Fraction * 100)}%" : "";

        // Flush Read tab standing right on the cover's top-right edge.
        var readTab = (Border)marks.Children[2];
        readTab.Visibility = book.IsFinished ? Visibility.Visible : Visibility.Collapsed;
        if (book.IsFinished)
        {
            readTab.Width = Math.Round(iconSize * 2.45);
            readTab.Height = tabHeight;
            readTab.Margin = new Thickness(0, 0, edgeInset, 0);
            readTab.Background = Look.Brush(p.ReadTabFill);
            SetMark((ContentControl)readTab.Child, true, iconSize, p.ThemeId, () => Look.Check(iconSize * 0.88, p.ReadTabCheck, thickness: 2.7));
        }

        // Row 1: Borderless rounded cover frame + inset shadow mask + hover lift/sheen.
        var art = (Grid)cell.Children[1];
        art.Width = width;
        art.Height = height;
        art.CenterPoint = new Vector3((float)(width / 2), (float)(height / 2), 0);
        art.Translation = Vector3.Zero;
        art.Scale = Vector3.One;

        var shadowHost = (Border)art.Children[0];
        var maskRect = (Rectangle)art.Children[1];
        FillShadow(cell);

        var frame = (Border)art.Children[2];
        frame.CornerRadius = new CornerRadius(radius);
        frame.BorderThickness = new Thickness(0);
        frame.BorderBrush = null;

        var inner = (Grid)frame.Child;
        var placeholder = (TextBlock)inner.Children[0];
        var image = (Image)inner.Children[1];
        var sheen = (Border)inner.Children[2];
        var infoOverlay = (Grid)inner.Children[3];
        var cloudBadge = (Border)inner.Children[4];

        sheen.Opacity = 0;
        EnsureHoverAnimation(cell, art, shadowHost, maskRect, sheen);

        placeholder.Text = book.Title;
        placeholder.Foreground = Look.Brush(p.Secondary);
        image.Width = width;
        image.Height = height;
        FillCover(cell, withCover ? Bitmap(book) : null);

        var showInfo = allowCoverInfo && ShowCoverInfo;
        infoOverlay.Visibility = showInfo ? Visibility.Visible : Visibility.Collapsed;
        if (showInfo)
        {
            var topBand = (Border)infoOverlay.Children[0];
            var bottomBand = (Border)infoOverlay.Children[1];
            var details = CoverInfoDetails(book);
            topBand.Visibility = details.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)topBand.Child).Text = details;
            var lines = new List<string>();
            if (CoverInfoNameText(book) is { } name) lines.Add(name);
            if (CoverInfoLocation) lines.Add(book.FolderPath.Length == 0 ? library?.Own(book).Name ?? System.IO.Path.GetFileName(library?.Own(book).Folder ?? "") : book.FolderPath);
            bottomBand.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var bottomText = (TextBlock)bottomBand.Child;
            bottomText.MaxLines = lines.Count + 1;
            bottomText.Text = string.Join("\n", lines);
        }

        var isCloudOnly = !showInfo && !IsDownloaded(book);
        cloudBadge.Visibility = isCloudOnly ? Visibility.Visible : Visibility.Collapsed;
        if (isCloudOnly)
        {
            cloudBadge.Background = Look.Brush(p.Dark ? Color.FromArgb(0xB8, 0x2C, 0x2C, 0x2E) : Color.FromArgb(0xCC, 0xF5, 0xF5, 0xF7));
            cloudBadge.BorderBrush = Look.Brush(p.PillBorder);
            cloudBadge.BorderThickness = new Thickness(0.75);
            SetMark((ContentControl)cloudBadge.Child, true, 14, p.ThemeId, () => Look.CloudIcon(14, p.Text));
        }

        // Row 2: Two-line title below cover.
        var title = (TextBlock)cell.Children[2];
        var showTitle = ShowTitles && !showInfo;
        title.Visibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        if (showTitle)
        {
            title.Text = book.Title;
            title.Foreground = Look.Brush(p.Text);
            title.FontFamily = Look.Font;
            title.Height = title.LineHeight * 2 + 1;
        }

        if (!Equals(ToolTipService.GetToolTip(cell), book.File.RelativePath))
            ToolTipService.SetToolTip(cell, book.File.RelativePath);
    }

    /// <summary>The top band: pages, size, format and rating, as chosen in Cover Info.</summary>
    string CoverInfoDetails(LibraryBook book)
    {
        var parts = new List<string>();
        if (CoverInfoPages && book.PageCount is { } pages and > 0) parts.Add(pages == 1 ? "1 page" : $"{pages} pages");
        if (CoverInfoSize && book.File.Size is { } size and > 0) parts.Add(FormatFileSize(size));
        if (CoverInfoFormat) parts.Add(LibraryFilter.FormatDisplayName(book.File.Format));
        if (CoverInfoRating && book.Rating is { } r and > 0) parts.Add(new string('★', Math.Clamp(r, 1, 5)));
        return string.Join(" · ", parts);
    }

    /// <summary>The bottom band's name line, or null for None; a dash when the book doesn't say.</summary>
    string? CoverInfoNameText(LibraryBook book) => CoverInfoName switch
    {
        "none" => null,
        "fileName" => System.IO.Path.GetFileName(book.File.RelativePath),
        "series" => book.Number is { } n ? $"{book.Series} {n}" : book.Series,
        "author" => book.Author ?? "–",
        "publisher" => book.Publisher ?? "–",
        _ => book.Info.Title ?? book.Title,
    };

    static string FormatFileSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }

    static void SetMark(ContentControl slot, bool shown, double size, string mode, Func<UIElement> make)
    {
        var key = (size, mode);
        if (slot.Content is null || !Equals(slot.Tag, key))
        {
            slot.Content = make();
            slot.Tag = key;
        }
        slot.Opacity = shown ? 1 : 0;
    }
}
