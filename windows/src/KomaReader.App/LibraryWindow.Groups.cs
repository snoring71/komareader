using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Series, Authors, Publishers and Folders, as on the iPad: each a grid of stacked tiles that
/// opens the group's books; pins to the sidebar; and Back to the grid a group was opened from.
/// </summary>
public sealed partial class LibraryWindow
{
    readonly Stack<string> backStack = new();
    Button? backButton;

    /// <summary>Back with the mouse's back button or Alt+Left, as in File Explorer.</summary>
    void WireBackNavigation()
    {
        root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(root).Properties.IsXButton1Pressed && backStack.Count > 0) { GoBack(); e.Handled = true; }
        }), handledEventsToo: true);
        root.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Menu, GoBack));
    }

    static bool IsGroupGrid(string key) => key is "series" or "authors" or "publishers" or "folders";

    /// <summary>The sort a group grid uses (its own, apart from the books'): folders inside a folder go by the Folders view's.</summary>
    string GroupSortFor(string key) =>
        settings.GroupSort.GetValueOrDefault(key.StartsWith("folder:", StringComparison.Ordinal) ? "folders" : key, "title");

    /// <summary>The group tiles a section shows above its books (or instead of them), in the grid's sort.</summary>
    List<BookGroup> GroupsFor(string key)
    {
        var groups = UnsortedGroupsFor(key);
        return GroupSortFor(key) switch
        {
            "recentlyAdded" => groups.OrderByDescending(g => g.Books.Max(b => b.File.Modified) ?? DateTimeOffset.MinValue).ToList(),
            "recentlyRead" => groups.OrderByDescending(g => g.Books.Max(b => b.LastReadAt) ?? DateTimeOffset.MinValue).ToList(),
            _ => groups,
        };
    }

    List<BookGroup> UnsortedGroupsFor(string key)
    {
        if (library is not { } lib) return [];
        return key switch
        {
            "series" => lib.SeriesGroups,
            "authors" => lib.AuthorGroups,
            "publishers" => lib.PublisherGroups,
            "folders" => LibraryCatalog.Subfolders(lib.Books, ""),
            var s when s.StartsWith("folder:", StringComparison.Ordinal) => LibraryCatalog.Subfolders(lib.Books, s[7..]),
            _ => [],
        };
    }

    /// <summary>Opens a group (or any section) with Back leading to where it was opened from.</summary>
    void Navigate(string key)
    {
        if (key == section) return;
        backStack.Push(section);
        section = key;
        searchPill.Text = "";
        ShowGrid();
    }

    void GoBack()
    {
        if (backStack.Count == 0) return;
        section = backStack.Pop();
        searchPill.Text = "";
        ShowGrid();
    }

    /// <summary>"‹ Series" over the title while a group is open.</summary>
    void UpdateBackButton()
    {
        if (backStack.Count == 0)
        {
            if (backButton is not null) backButton.Visibility = Visibility.Collapsed;
            return;
        }
        if (backButton is null)
        {
            backButton = TextButton("", GoBack);
            backButton.Padding = new Thickness(0, 0, 8, 0);
            backButton.Margin = new Thickness(-2, 0, 0, -2);
            backButton.HorizontalAlignment = HorizontalAlignment.Left;
            titleBlock.Children.Insert(0, backButton);
        }
        backButton.Visibility = Visibility.Visible;
        backButton.Content = new TextBlock
        {
            Text = "‹ " + SectionTitle(backStack.Peek()),
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            FontFamily = Look.Font,
            Foreground = Look.Brush(palette.Secondary),
        };
    }

    static BookGroup? FindGroup(DependencyObject? node)
    {
        for (var cur = node; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is FrameworkElement fe && fe.DataContext is BookGroup group) return group;
        }
        return null;
    }

    /// <summary>A group's tile: its first cover with the volumes behind it peeking out above, then its name and count.</summary>
    void FillGroup(StackPanel cell, BookGroup group)
    {
        if (group.Cover is not { } cover) return;
        Fill(cell, cover, withCover: true, allowCoverInfo: false);
        var p = palette;

        var marks = (Grid)cell.Children[0];
        foreach (var slot in ((StackPanel)marks.Children[0]).Children) ((UIElement)slot).Opacity = 0;
        ((TextBlock)marks.Children[1]).Text = "";
        marks.Children[2].Visibility = Visibility.Collapsed;

        // Two volumes behind the cover, narrower, standing up over its top edge.
        var width = Snap(BaseWidth * settings.GridScale);
        var layers = marks.Children.OfType<Border>().Where(b => Equals(b.Tag, "stack")).ToList();
        while (layers.Count < 2)
        {
            var layer = new Border { Tag = "stack", VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            marks.Children.Add(layer);
            layers.Add(layer);
        }
        var radius = Math.Max(2, CornerRadius - 1);
        for (var i = 0; i < 2; i++)
        {
            var layer = layers[i];
            var depth = i + 1;
            layer.Visibility = Visibility.Visible;
            layer.Width = Math.Round(width * (1 - 0.08 * depth));
            layer.Height = 4 * depth;
            layer.CornerRadius = new CornerRadius(radius, radius, 0, 0);
            var shade = (byte)(p.Dark ? 0x60 - 0x18 * i : 0x48 - 0x14 * i);
            layer.Background = Look.Brush(Color.FromArgb(shade, p.Text.R, p.Text.G, p.Text.B));
            Canvas.SetZIndex(layer, -depth);
        }

        var title = (TextBlock)cell.Children[2];
        if (title.Visibility == Visibility.Visible)
        {
            title.Inlines.Clear();
            title.TextWrapping = TextWrapping.NoWrap;
            title.Inlines.Add(new Run { Text = group.DisplayName });
            title.Inlines.Add(new LineBreak());
            var count = group.Books.Count == 1 ? "1 book" : $"{group.Books.Count:N0} books";
            if (group.Kind == "series" && group.AverageRating is { } average) count += $" · ★ {average:0.#}";
            title.Inlines.Add(new Run { Text = count, FontSize = 11.5, FontWeight = FontWeights.Normal, Foreground = Look.Brush(p.Secondary) });
        }
        ToolTipService.SetToolTip(cell, group.DisplayName);
    }

    /// <summary>Hides a group tile's stack when the cell shows a book again.</summary>
    static void ClearGroupLook(StackPanel cell)
    {
        foreach (var layer in ((Grid)cell.Children[0]).Children.OfType<Border>().Where(b => Equals(b.Tag, "stack")))
            layer.Visibility = Visibility.Collapsed;
        ((TextBlock)cell.Children[2]).TextWrapping = TextWrapping.Wrap;
    }

    // MARK: Pins

    bool IsPinned(string key) => settings.Pinned.Contains(key);

    void SetPinned(string key, bool pinned)
    {
        settings.Pinned.Remove(key);
        if (pinned) settings.Pinned.Add(key);
        settings.Save();
        if (sidebarOpen) BuildSidebarRows();
    }

    MenuFlyoutItem PinItem(string key, string noun)
    {
        var pinned = IsPinned(key);
        var item = new MenuFlyoutItem
        {
            Text = pinned ? $"Unpin {noun} from Sidebar" : $"Pin {noun} to Sidebar",
            Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" },
        };
        item.Click += (_, _) => SetPinned(key, !pinned);
        return item;
    }

    MenuFlyout GroupMenu(BookGroup group)
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE8E5" } };
        open.Click += (_, _) => Navigate(group.Section);
        menu.Items.Add(open);
        if (group.Books.FirstOrDefault(b => !b.IsFinished) is { } next)
        {
            var read = new MenuFlyoutItem { Text = next.IsInProgress ? "Continue Reading" : "Read Next", Icon = new FontIcon { Glyph = "\uE736" } };
            read.Click += (_, _) => Read(next);
            menu.Items.Add(read);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (group.Kind == "series")
        {
            var lookUp = new MenuFlyoutItem { Text = "Look Up Series Online…", Icon = new FontIcon { Glyph = "\uE721" } };
            lookUp.Click += (_, _) => ShowLookup(group.Books, group.Name);
            menu.Items.Add(lookUp);
        }
        menu.Items.Add(PinItem(group.Section, group.Kind switch { "series" => "Series", "author" => "Author", "publisher" => "Publisher", _ => "Folder" }));
        // The folder in its own library (in All Libraries, its name starts with the library's).
        if (group.Kind == "folder" && library is { } lib && group.Books.FirstOrDefault() is { } first
            && lib.Own(first) is { Remote: null } owner && (first.FolderPrefix is not { } prefix ? group.Name
                : group.Name == prefix ? "" : group.Name.StartsWith(prefix + "/", StringComparison.Ordinal) ? group.Name[(prefix.Length + 1)..] : null) is { } inLibrary)
        {
            var show = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "\uEC50" } };
            show.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe",
                $"\"{System.IO.Path.Combine(owner.Folder, inLibrary.Replace('/', System.IO.Path.DirectorySeparatorChar))}\"");
            menu.Items.Add(show);
        }
        return menu;
    }

    /// <summary>Sort By for a group grid: by name, recently added or recently read, as on the iPad.</summary>
    MenuFlyoutSubItem GroupSortMenu()
    {
        var key = section.StartsWith("folder:", StringComparison.Ordinal) ? "folders" : section;
        var sub = new MenuFlyoutSubItem { Text = "Sort By", Icon = new FontIcon { Glyph = "\uE8CB" } };
        foreach (var (value, label) in new[] { ("title", "Name"), ("recentlyAdded", "Recently Added"), ("recentlyRead", "Recently Read") })
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "groupSort", IsChecked = GroupSortFor(key) == value };
            item.Click += (_, _) =>
            {
                settings.GroupSort[key] = value;
                settings.Save();
                ShowGrid();
            };
            sub.Items.Add(item);
        }
        return sub;
    }

    /// <summary>The sidebar glyph of a section.</summary>
    static string GlyphFor(string key) => key switch
    {
        "series" => "\uE8F1",
        "authors" => "\uE716",
        "publishers" => "\uE80F",
        "folders" => "\uE8B7",
        var s when s.StartsWith("series:", StringComparison.Ordinal) => "\uE8F1",
        var s when s.StartsWith("author:", StringComparison.Ordinal) => "\uE77B",
        var s when s.StartsWith("publisher:", StringComparison.Ordinal) => "\uE80F",
        var s when s.StartsWith("folder:", StringComparison.Ordinal) => "\uE8B7",
        _ => "\uE8F1",
    };
}
