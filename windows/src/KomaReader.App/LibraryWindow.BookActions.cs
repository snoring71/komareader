using KomaReader.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KomaReader.App;

/// <summary>
/// The iPad's book menu items that the PC lacked: Edit Info…, Tags…, Add to Reading List…,
/// Pin…, Rating and Remove Bookmark; and reading lists made, renamed and emptied here.
/// </summary>
public sealed partial class LibraryWindow
{
    static MenuFlyoutItem Item(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Edit Info…, Tags…, Add to Reading List… and Pin…, as at the top of the iPad's menu.</summary>
    void AddTopActions(MenuFlyout menu, LibraryBook book, List<LibraryBook> books)
    {
        if (library is not { } lib) return;

        // Edit Info…, Tags…, Add to Reading List… and Pin…, as at the top of the iPad's menu.
        var top = new List<MenuFlyoutItemBase>();
        if (books.Count == 1) top.Add(Item("Edit Info…", "\uE70F", () => _ = EditInfoAsync(book)));
        top.Add(Item("Tags…", "\uE8EC", () => _ = EditTagsAsync(books)));

        var lists = new MenuFlyoutSubItem { Text = "Add to Reading List", Icon = new FontIcon { Glyph = "\uE8FD" } };
        foreach (var list in lib.ReadingLists)
        {
            var id = list.Id;
            lists.Items.Add(Item(list.Name, "\uE8FD", () =>
            {
                lib.AddToReadingList(id, books.Select(b => b.BookId));
                AfterListChange();
            }));
        }
        if (lists.Items.Count > 0) lists.Items.Add(new MenuFlyoutSeparator());
        lists.Items.Add(Item("New Reading List…", "\uE710", () => _ = NewReadingListAsync(books)));
        top.Add(lists);

        if (section.StartsWith("list:", StringComparison.Ordinal))
        {
            var listId = section[5..];
            top.Add(Item("Remove from List", "\uE738", () =>
            {
                lib.RemoveFromReadingList(listId, books.Select(b => b.BookId));
                AfterListChange();
            }));
        }

        if (books.Count == 1)
        {
            var pins = new MenuFlyoutSubItem { Text = "Pin", Icon = new FontIcon { Glyph = "\uE718" } };
            if (book.Series.Trim().Length > 0) pins.Items.Add(PinItem("series:" + book.Series, "Series"));
            if (book.File.Folder.Length > 0) pins.Items.Add(PinItem("folder:" + book.File.Folder, "Folder"));
            if (pins.Items.Count > 0) top.Add(pins);
        }

        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in top) menu.Items.Add(item);
    }

    /// <summary>Rating, and Remove Bookmark for a book bookmarked the old way (after Favorite).</summary>
    void AddMarkActions(MenuFlyout menu, LibraryBook book, List<LibraryBook> books)
    {
        if (library is not { } lib) return;
        var rating = new MenuFlyoutSubItem { Text = "Rating", Icon = new FontIcon { Glyph = books.Any(b => b.Rating is > 0) ? "\uE735" : "\uE734" } };
        var current = books.Select(b => b.Rating ?? 0).Distinct().Count() == 1 ? book.Rating ?? 0 : -1;
        for (var stars = 5; stars >= 1; stars--)
        {
            var value = stars;
            var choice = new ToggleMenuFlyoutItem
            {
                Text = new string('★', stars) + new string('☆', 5 - stars),
                IsChecked = current == stars,
            };
            choice.Click += (_, _) => Each(books, b => lib.SetRating(b, value));
            rating.Items.Add(choice);
        }
        if (books.Any(b => b.Rating is > 0))
        {
            rating.Items.Add(new MenuFlyoutSeparator());
            rating.Items.Add(Item("No Rating", "\uE711", () => Each(books, b => lib.SetRating(b, null))));
        }
        menu.Items.Add(rating);
        if (books.Any(b => b.IsBookmarked))
            menu.Items.Add(Item("Remove Bookmark", "\uE8A4", () => Each(books, b => lib.SetBookmarked(b, false))));
    }

    void AfterListChange()
    {
        if (sidebarOpen) BuildSidebarRows();
        if (section.StartsWith("list:", StringComparison.Ordinal)) ShowGrid(userAction: false, Array.Empty<LibraryBook>());
    }

    ContentDialog Dialog(string title, UIElement content, string primary) => new()
    {
        XamlRoot = root.XamlRoot,
        RequestedTheme = root.ActualTheme,
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
    };

    async Task<string?> AskName(string title, string initial, string primary)
    {
        var box = new TextBox { PlaceholderText = "Name", Text = initial };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        if (await Dialog(title, box, primary).ShowAsync() != ContentDialogResult.Primary) return null;
        var name = box.Text.Trim();
        return name.Length == 0 ? null : name;
    }

    async Task NewReadingListAsync(List<LibraryBook> books)
    {
        if (library is not { } lib || await AskName("New Reading List", "", "Create") is not { } name) return;
        try
        {
            lib.CreateReadingList(name, books.Select(b => b.BookId));
            AfterListChange();
        }
        catch (IOException e) { Log.Error("Creating a reading list", e); }
    }

    async Task RenameListAsync(LibraryLists.Entry list)
    {
        if (library is not { } lib || await AskName("Rename List", list.Name, "Rename") is not { } name) return;
        try
        {
            lib.RenameList(list.Id, name);
            if (sidebarOpen) BuildSidebarRows();
            if (section.EndsWith(":" + list.Id, StringComparison.Ordinal)) ShowGrid(userAction: false, Array.Empty<LibraryBook>());
        }
        catch (IOException e) { Log.Error("Renaming a list", e); }
    }

    async Task DeleteListAsync(LibraryLists.Entry list)
    {
        if (library is not { } lib) return;
        var noun = list.Kind == "smart" ? "smart list" : "reading list";
        var dialog = Dialog($"Delete “{list.Name}”?", new TextBlock { Text = $"The {noun} is deleted on all your devices. Its books stay in the library.", TextWrapping = TextWrapping.Wrap }, "Delete");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        lib.DeleteList(list.Id);
        if (section.EndsWith(":" + list.Id, StringComparison.Ordinal)) SelectSection("all");
        else if (sidebarOpen) BuildSidebarRows();
    }

    /// <summary>Rename and Delete for a reading or smart list's sidebar row.</summary>
    MenuFlyout ListMenu(LibraryLists.Entry list)
    {
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "Rename…", Icon = new FontIcon { Glyph = "\uE8AC" } };
        rename.Click += (_, _) => _ = RenameListAsync(list);
        var delete = new MenuFlyoutItem { Text = list.Kind == "smart" ? "Delete Smart List" : "Delete Reading List", Icon = new FontIcon { Glyph = "\uE74D" } };
        delete.Click += (_, _) => _ = DeleteListAsync(list);
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        return menu;
    }

    /// <summary>
    /// Tags… for one or more books: each tag in the library, checked when every book has it, plus
    /// new ones typed in. Only tags that were changed are added or removed.
    /// </summary>
    async Task EditTagsAsync(List<LibraryBook> books)
    {
        if (library is not { } lib) return;
        var names = lib.TagSummary().Select(t => t.Name).ToList();
        var panel = new StackPanel { Spacing = 4, MinWidth = 320 };
        var boxes = new List<(string Name, CheckBox Box, bool? Before)>();
        void AddTag(string name, bool? state)
        {
            var box = new CheckBox { Content = name, IsThreeState = state is null, IsChecked = state };
            boxes.Add((name, box, state));
            panel.Children.Add(box);
        }
        foreach (var name in names)
        {
            var having = books.Count(b => b.Tags.Contains(name, StringComparer.OrdinalIgnoreCase));
            AddTag(name, having == books.Count ? true : having == 0 ? false : null);
        }
        var newTag = new TextBox { PlaceholderText = "New tag", Margin = new Thickness(0, 8, 0, 0) };
        newTag.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var name = newTag.Text.Trim();
            if (name.Length > 0 && !boxes.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                panel.Children.Remove(newTag);
                AddTag(name, false);
                boxes[^1].Box.IsChecked = true;
                panel.Children.Add(newTag);
            }
            newTag.Text = "";
            e.Handled = true;
        };
        panel.Children.Add(newTag);
        var scroll = new ScrollViewer { Content = panel, MaxHeight = 420 };
        var title = books.Count == 1 ? "Tags" : $"Tags for {books.Count} Books";
        if (await Dialog(title, scroll, "Done").ShowAsync() != ContentDialogResult.Primary) return;

        // A name typed but not yet entered counts too.
        var typed = newTag.Text.Trim();
        foreach (var book in books)
        {
            var tags = book.Tags.ToList();
            foreach (var (name, box, before) in boxes)
            {
                if (box.IsChecked == before) continue;
                tags.RemoveAll(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase));
                if (box.IsChecked == true) tags.Add(name);
            }
            if (typed.Length > 0 && !tags.Contains(typed, StringComparer.OrdinalIgnoreCase)) tags.Add(typed);
            if (!tags.SequenceEqual(book.Tags)) lib.SetTags(book, tags);
        }
        if (sidebarOpen) BuildSidebarRows();
    }

    /// <summary>
    /// Edit Info… for the fields the library files books under. Only the fields changed are saved
    /// as the user's own (the rest keep following the file name and online match, as on the iPad).
    /// </summary>
    async Task EditInfoAsync(LibraryBook book)
    {
        if (library is not { } lib) return;
        var info = book.Info;
        var fields = new (string Label, string Value, Action<Metadata, string> Save)[]
        {
            ("Series", info.Series, (m, v) => m.Series = Blank(v)),
            ("Number", info.Number ?? "", (m, v) => m.Number = Blank(v)),
            ("Title", info.Title ?? "", (m, v) => m.Title = Blank(v)),
            ("Writers", string.Join(", ", info.Authors), (m, v) => m.Writers = Names(v)),
            ("Publisher", info.Publisher ?? "", (m, v) => m.Publisher = Blank(v)),
            ("Release Year", info.Year?.ToString() ?? "", (m, v) => m.Year = int.TryParse(v, out var y) ? y : null),
            ("Genres", string.Join(", ", info.Genres), (m, v) => m.Genres = Names(v)),
            ("Language", info.Language ?? "", (m, v) => m.Language = Blank(v)),
        };
        static string? Blank(string v) => v.Trim().Length == 0 ? null : v.Trim();
        static List<string>? Names(string v)
        {
            var names = v.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
            return names.Count == 0 ? null : names;
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        var boxes = new List<TextBox>();
        foreach (var (label, value, _) in fields)
        {
            var box = new TextBox { Header = label, Text = value };
            boxes.Add(box);
            panel.Children.Add(box);
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Separate names with commas. Changes reach your other devices.",
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        var dialog = Dialog("Edit Info", new ScrollViewer { Content = panel, MaxHeight = 520 }, "Save");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var changed = fields.Select((f, i) => (f, Text: boxes[i].Text)).Where(x => x.Text.Trim() != x.f.Value.Trim()).ToList();
        if (changed.Count == 0) return;
        try
        {
            lib.SetMetadata(book, m => { foreach (var (field, text) in changed) field.Save(m, text); });
            ShowGrid(userAction: false, new[] { book });
            if (sidebarOpen) BuildSidebarRows();
        }
        catch (IOException e) { Log.Error("Saving book info", e); }
    }
}
