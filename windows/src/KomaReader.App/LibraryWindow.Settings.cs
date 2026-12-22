using System.Globalization;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System.Text.Json.Nodes;

namespace KomaReader.App;

/// <summary>
/// Settings, as the iPad's Settings screen has them for the library: Libraries (switch, add,
/// rename, remove), File Names, Online Lookup and Backups (with the settings file). Pages open
/// inside one frosted modal, with Back to the page before.
/// </summary>
public sealed partial class LibraryWindow
{
    // MARK: Building blocks

    /// <summary>A settings page: Back (when there is a page before), the title and Close, over a scrolling body.</summary>
    void ShowSettingsPage(string title, UIElement body, Action? back)
    {
        var p = palette;
        var panel = new StackPanel { Spacing = 14, Width = 520, RequestedTheme = root.ActualTheme };
        var top = new Grid { ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (back is not null)
        {
            var backBtn = new PillButton(new FontIcon { Glyph = "\uE72B", FontSize = 14, Foreground = Look.Brush(p.Text) }, "Back", p, 34);
            backBtn.Button.Click += (_, _) => back();
            top.Children.Add(backBtn.Button);
        }
        var heading = new TextBlock
        {
            Text = title, FontSize = 20, FontWeight = FontWeights.Bold, FontFamily = Look.DisplayFont,
            Foreground = Look.Brush(p.Text), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(heading, 1);
        top.Children.Add(heading);
        var close = new PillButton(Look.CloseIcon(14, p.Text), "Close", p, 34);
        close.Button.Click += (_, _) => CloseModal();
        Grid.SetColumn(close.Button, 2);
        top.Children.Add(close.Button);
        panel.Children.Add(top);
        panel.Children.Add(new ScrollViewer
        {
            Content = body,
            MaxHeight = Math.Max(240, root.ActualHeight - 190),
            Padding = new Thickness(0, 0, 12, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        ShowModal(panel, 580);
    }

    TextBlock SettingsText(string text, double size = 14, bool secondary = false, bool bold = false, bool wrap = true) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = Look.Font,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Look.Brush(secondary ? palette.Secondary : palette.Text),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    TextBlock SettingsHeader(string text)
    {
        var t = SettingsText(text.ToUpperInvariant(), 11.5, secondary: true, bold: true);
        t.CharacterSpacing = 40;
        t.Margin = new Thickness(6, 8, 0, -6);
        return t;
    }

    TextBlock SettingsFooter(string text)
    {
        var t = SettingsText(text, 12.5, secondary: true);
        t.Margin = new Thickness(6, -6, 6, 0);
        return t;
    }

    /// <summary>A rounded group of rows with hairlines between them, like the iPad's inset list sections.</summary>
    Border SettingsCard(IEnumerable<UIElement> rows)
    {
        var p = palette;
        var stack = new StackPanel();
        var first = true;
        foreach (var row in rows)
        {
            if (!first) stack.Children.Add(new Border { Height = 1, Background = Look.Brush(p.PillBorder), Margin = new Thickness(14, 0, 0, 0) });
            first = false;
            stack.Children.Add(row);
        }
        return new Border
        {
            Child = stack,
            CornerRadius = new CornerRadius(14),
            Background = Look.Brush(p.Hover),
            BorderBrush = Look.Brush(p.PillBorder),
            BorderThickness = new Thickness(1),
        };
    }

    Border SettingsCard(params UIElement[] rows) => SettingsCard((IEnumerable<UIElement>)rows);

    /// <summary>A row that opens something: its label, a value on the right and a chevron.</summary>
    Button SettingsNavRow(string label, string? value, Action click, string? detail = null, bool chevron = true)
    {
        var p = palette;
        var grid = new Grid { ColumnSpacing = 10, MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        left.Children.Add(SettingsText(label, wrap: false));
        if (detail is not null) left.Children.Add(SettingsText(detail, 12, secondary: true, wrap: false));
        grid.Children.Add(left);
        if (value is not null)
        {
            var v = SettingsText(value, 13.5, secondary: true, wrap: false);
            v.MaxWidth = 220;
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
        }
        if (chevron)
        {
            var c = new FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = Look.Brush(p.Secondary), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(c, 2);
            grid.Children.Add(c);
        }
        var button = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 4, 14, 4),
            Background = Look.Brush(Colors.Transparent),
        };
        button.Click += (_, _) => click();
        return button;
    }

    Grid SettingsValueRow(string label, string value)
    {
        var grid = new Grid { MinHeight = 44, Padding = new Thickness(14, 4, 14, 4), ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(SettingsText(label, wrap: false));
        var v = SettingsText(value, 13.5, secondary: true, wrap: false);
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
        return grid;
    }

    FrameworkElement SettingsToggle(string label, bool on, Action<bool> changed, string? detail = null)
    {
        var toggle = new MonoToggleRow(label, on, palette, changed);
        if (detail is null)
        {
            toggle.Root.Margin = new Thickness(14, 5, 14, 5);
            return toggle.Root;
        }
        var stack = new StackPanel { Padding = new Thickness(14, 5, 14, 8) };
        stack.Children.Add(toggle.Root);
        var d = SettingsText(detail, 12, secondary: true);
        d.Margin = new Thickness(0, -4, 60, 0);
        stack.Children.Add(d);
        return stack;
    }

    /// <summary>Small up and down arrows for putting a row in order.</summary>
    StackPanel MoveButtons(bool canUp, bool canDown, Action up, Action down)
    {
        var p = palette;
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (glyph, tip, enabled, act) in new[] { ("\uE70E", "Move Up", canUp, up), ("\uE70D", "Move Down", canDown, down) })
        {
            var b = new Button
            {
                Style = Look.PlainButtonStyle,
                Content = new FontIcon { Glyph = glyph, FontSize = 11, Foreground = Look.Brush(p.Secondary) },
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), IsEnabled = enabled,
                Opacity = enabled ? 1 : 0.3, Background = Look.Brush(Colors.Transparent),
            };
            ToolTipService.SetToolTip(b, tip);
            b.Click += (_, _) => act();
            stack.Children.Add(b);
        }
        return stack;
    }

    // MARK: Settings

    void ShowSettings()
    {
        var body = new StackPanel { Spacing = 14 };
        var place = settings.CurrentPlace();
        var count = library?.Books.Count ?? 0;

        body.Children.Add(SettingsHeader("Appearance"));
        body.Children.Add(SettingsCard(SettingsNavRow("Theme", Themes.Summary(settings), () => ShowThemeSettings(ShowSettings))));

        body.Children.Add(SettingsHeader("Library"));
        body.Children.Add(SettingsCard(
            SettingsNavRow("Libraries", place?.Name, ShowLibrariesSettings),
            SettingsValueRow("Books", count.ToString("N0", CultureInfo.CurrentCulture)),
            SettingsNavRow("File Names", null, ShowFileNameSettings),
            SettingsNavRow("Online Lookup", null, ShowLookupSettings)));

        body.Children.Add(SettingsHeader("Reading"));
        body.Children.Add(SettingsCard(SettingsNavRow("Book Defaults", null, ShowBookDefaultsSettings)));
        body.Children.Add(SettingsFooter("The reader settings every book starts with. A setting changed while reading a book applies to that book only."));

        body.Children.Add(SettingsCard(SettingsNavRow("Backups", backupWorking, ShowBackupSettings)));
        body.Children.Add(SettingsFooter("Back up and restore your tags, marks, book data, lists and settings, and export or import your settings as a file."));

        var version = typeof(LibraryWindow).Assembly.GetName().Version;
        body.Children.Add(SettingsHeader("About"));
        body.Children.Add(SettingsCard(SettingsValueRow("Version", version is null ? "" : $"{version.Major}.{version.Minor}.{version.Build}")));

        ShowSettingsPage("Settings", body, null);
    }

    // MARK: Book Defaults

    /// <summary>
    /// Settings › Book Defaults, as on the iPad: the reader settings every book starts with,
    /// shared with your other devices (settings.json › bookDefaults).
    /// </summary>
    void ShowBookDefaultsSettings()
    {
        if (library is not { } lib) return;
        var p = palette;
        ReaderDefaults Current() => new(lib.SharedValue("bookDefaults", "readerDefaults"));
        void Set(string key, JsonNode? value)
        {
            var next = Current().With(key, value);
            lib.SetShared("bookDefaults", values => values["readerDefaults"] = next);
            ReaderWindow.RefreshAll();
        }
        var d = Current();
        var look = d.Look;

        FrameworkElement Choice<T>(string label, (T Value, string Label)[] options, T current, Action<T> changed) where T : notnull
        {
            var grid = new Grid { MinHeight = 46, Padding = new Thickness(14, 6, 14, 6), ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(options.Length > 3 ? 300 : 240) });
            grid.Children.Add(SettingsText(label, wrap: false));
            var bar = new MonoChoiceBar<T>(options, current, p, changed);
            Grid.SetColumn(bar.Root, 1);
            grid.Children.Add(bar.Root);
            return grid;
        }

        FrameworkElement Slider(string label, string key, double min, double current)
        {
            var slider = new MonoSlider(label, min, 1, current, v => v == 0 ? "Off" : $"{Math.Round(v * 100):0}%", p, _ => { }, v => Set(key, v));
            slider.Root.Margin = new Thickness(14, 8, 14, 6);
            return slider.Root;
        }

        var layouts = new[] { ("single", "Single Page"), ("double", "Two Pages") };
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(SettingsCard(
            Choice("Reading Direction", new[] { ("ltr", "Left to Right"), ("rtl", "Right to Left") }, d.Direction, v => Set("direction", v)),
            Choice("Fit", new[] { ("screen", "Screen"), ("width", "Width"), ("height", "Height") }, d.Fit, v => Set("fit", v))));

        body.Children.Add(SettingsHeader("Page Layout"));
        body.Children.Add(SettingsCard(
            Choice("In Portrait", layouts, d.PortraitLayout, v => Set("portraitLayout", v)),
            Choice("In Landscape", layouts, d.LandscapeLayout, v => Set("landscapeLayout", v)),
            SettingsToggle("Split Double Pages", d.SplitDoublePages, on => Set("splitDoublePages", on)),
            Choice("Binding Shadow", ReaderWindow.ShadowStrengths.Select(s => (s.Value, s.Title)).ToArray(), ReaderWindow.NearestShadow(d.BindingShadow), v => Set("bindingShadow", v)),
            SettingsToggle("Page Edges", d.PageEdges, on => Set("pageEdges", on)),
            Choice("Page Turn", new[] { ("slide", "Slide"), ("fade", "Fade"), ("instant", "Instant") }, d.PageTurn, v => Set("pageTurn", v))));
        body.Children.Add(SettingsFooter("Split Double Pages shows an image that holds two pages as two separate pages, in reading order. With Two Pages, the halves still share the screen. Binding Shadow darkens the middle of two-page spreads, like the fold of a printed book. Page Edges draws the stack of pages beside the page, shifting as you read. Page Turn is how a click, an arrow key or the wheel turns the page."));

        body.Children.Add(SettingsHeader("Appearance"));
        var background = d.Background is "black" or "gray" or "white" or "dynamic" ? d.Background : "custom";
        var backgroundRows = new List<UIElement>
        {
            Choice("Background", new[] { ("black", "Black"), ("gray", "Gray"), ("white", "White"), ("dynamic", "Match"), ("custom", "Custom") }, background, v =>
            {
                if (v == "custom")
                {
                    if (background != "custom") Set("background", "#262626");
                }
                else Set("background", v);
                ShowBookDefaultsSettings();
            }),
        };
        if (background == "custom")
        {
            var box = new TextBox { Text = d.Background, Width = 120, FontFamily = Look.Font, PlaceholderText = "#RRGGBB" };
            box.LostFocus += (_, _) =>
            {
                var hex = box.Text.Trim().ToUpperInvariant();
                if (!hex.StartsWith('#')) hex = "#" + hex;
                if (hex.Length == 7 && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, null, out _)) Set("background", hex);
                else box.Text = Current().Background;
            };
            var row = new Grid { MinHeight = 46, Padding = new Thickness(14, 6, 14, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(SettingsText("Custom Color", wrap: false));
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            backgroundRows.Add(row);
        }
        body.Children.Add(SettingsCard(backgroundRows));
        body.Children.Add(SettingsFooter("Match Page fills the space around the page with the colour at its edges. A custom colour is written as #RRGGBB; the reader's Background panel has a colour picker."));

        body.Children.Add(SettingsHeader("Image Adjustments"));
        body.Children.Add(SettingsCard(
            SettingsToggle("Auto-Fix Scans", look.AutoFix, on => Set("autoFix", on)),
            Slider("Brightness", "brightness", -1, look.Brightness),
            Slider("Contrast", "contrast", -1, look.Contrast),
            Slider("Gamma", "gamma", -1, look.Gamma),
            Slider("Saturation", "saturation", -1, look.Saturation),
            SettingsToggle("Black and White", look.BlackAndWhite, on => Set("blackAndWhite", on))));
        body.Children.Add(SettingsFooter("Auto-Fix sets each page's white and black from the page itself, so yellowed paper turns white and faded ink black."));

        body.Children.Add(SettingsHeader("Scans"));
        body.Children.Add(SettingsCard(
            Slider("Sharpness", "sharpness", 0, look.Sharpness),
            Slider("Descreen", "descreen", 0, look.Descreen),
            Slider("Clean Up JPEG", "jpegCleanup", 0, look.JpegCleanup),
            SettingsToggle("Sharper Scaling", look.SharperScaling, on => Set("sharperScaling", on)),
            SettingsToggle("Upscale Small Scans", look.Upscale, on => Set("upscale", on)),
            SettingsToggle("Auto Trim Margins", d.AutoTrim, on => Set("autoTrim", on)),
            SettingsToggle("Keep Color Pages", look.KeepColorPages, on => Set("keepColorPages", on))));
        body.Children.Add(SettingsFooter("Descreen softens printing dots and JPEG blocks. Sharper Scaling resizes pages to the screen with Lanczos. Upscale Small Scans doubles the resolution of pages under 1,800 pixels (a trial). Auto Trim cuts each page's plain border as it loads, unless the book has its own crop. Keep Color Pages leaves colour pages alone under Black and White, Auto-Fix and Sepia."));

        body.Children.Add(SettingsHeader("Night"));
        body.Children.Add(SettingsCard(
            Choice("Night Mode", PageLook.NightModes.Select(m => (m, PageLook.NightTitle(m))).ToArray(), look.NightMode, v => Set("nightMode", v)),
            SettingsToggle("Only in Dark Mode", look.NightOnlyInDark, on => Set("nightOnlyInDark", on))));
        body.Children.Add(SettingsFooter("Only in Dark Mode uses the night mode only while Windows' app mode is dark."));

        body.Children.Add(SettingsHeader("Paper"));
        body.Children.Add(SettingsCard(
            Choice("Paper", PageLook.PaperStocks.Select(s => (s, PageLook.PaperTitle(s))).ToArray(), look.PaperStock, v => Set("paperStock", v)),
            Slider("Paper Grain", "paperGrain", 0, look.PaperGrain),
            Slider("Paper Tone", "paperTint", 0, look.PaperTint)));
        body.Children.Add(SettingsFooter("Paper Grain lays a scanned-paper texture over pages in the chosen paper; Paper Tone warms white paper. Off by default."));

        body.Children.Add(SettingsFooter("To make one book's settings the defaults, open it and choose Use as Defaults for All Books under ••• in the reader's menu bar. Reset to Defaults there makes a book follow these again."));
        ShowSettingsPage("Book Defaults", body, ShowSettings);
    }

    // MARK: Libraries

    void ShowLibrariesSettings()
    {
        var p = palette;
        settings.CurrentPlace();
        var body = new StackPanel { Spacing = 14 };
        var rows = new List<UIElement>();
        if (settings.Libraries.Count > 1)
            rows.Add(SettingsNavRow("All Libraries", settings.IsAllLibraries ? "Open" : null, () => _ = SwitchToAllAsync(),
                "Books from every library together", chevron: false));
        foreach (var place in settings.Libraries)
        {
            var isCurrent = string.Equals(place.Folder, settings.LibraryFolder, StringComparison.OrdinalIgnoreCase);
            var row = SettingsNavRow(place.Name, isCurrent ? "Open" : null, () => _ = SwitchLibraryAsync(place), place.Detail, chevron: false);
            var menu = new MenuFlyout();
            menu.Items.Add(Item("Rename…", "\uE8AC", () => _ = RenameLibraryAsync(place)));
            var remove = Item("Remove from This PC", "\uE738", () => _ = RemoveLibraryAsync(place));
            remove.IsEnabled = !isCurrent;
            menu.Items.Add(remove);
            row.ContextFlyout = menu;
            rows.Add(row);
        }
        body.Children.Add(SettingsCard(rows));
        body.Children.Add(SettingsFooter("Click a library to open it; right-click to rename or remove it. Reading progress, covers, tags and lists are kept for each library and sync through iCloud. Removing a library from this PC never deletes its books (a network library's downloads on this PC are removed)."));

        var add = ActionPillButton("Add Library Folder…", primary: false);
        add.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is not { } path) return;
            var existing = settings.Libraries.FirstOrDefault(l => string.Equals(l.Folder, path, StringComparison.OrdinalIgnoreCase));
            var place = existing ?? new LibraryPlace { Folder = path, Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) };
            if (existing is null) settings.Libraries.Add(place);
            settings.Save();
            await SwitchLibraryAsync(place);
        };
        var network = ActionPillButton("Add Network Library…", primary: false);
        var networkMenu = new MenuFlyout { Placement = FlyoutPlacementMode.Bottom };
        networkMenu.Items.Add(Item("WebDAV Folder…", "\uE774", () => ShowNetworkLibraryForm("webdav")));
        networkMenu.Items.Add(Item("SMB Shared Folder…", "\uE8CE", () => ShowNetworkLibraryForm("smb")));
        networkMenu.Items.Add(Item("Komga Server…", "\uE968", () => ShowNetworkLibraryForm("komga")));
        networkMenu.Items.Add(Item("Kavita Server…", "\uE968", () => ShowNetworkLibraryForm("kavita")));
        network.Click += (_, _) => networkMenu.ShowAt(network);
        var adds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        adds.Children.Add(add);
        adds.Children.Add(network);
        body.Children.Add(adds);
        ShowSettingsPage("Libraries", body, ShowSettings);
    }

    async Task RenameLibraryAsync(LibraryPlace place)
    {
        if (await AskName("Rename Library", place.Name, "Rename") is not { } name) return;
        place.Name = name;
        settings.Save();
        UpdateSidebarTitle();
        ShowLibrariesSettings();
    }

    async Task RemoveLibraryAsync(LibraryPlace place)
    {
        var text = SettingsText("The books are not deleted, and their progress and covers stay in iCloud for when you add the library again.");
        if (await Dialog($"Remove “{place.Name}” from this PC?", text, "Remove Library").ShowAsync() != ContentDialogResult.Primary) return;
        settings.Libraries.Remove(place);
        settings.HiddenFromAll.RemoveAll(f => string.Equals(f, place.Folder, StringComparison.OrdinalIgnoreCase));
        settings.Save();
        if (settings.IsAllLibraries)
        {
            // All Libraries shows the rest, or the one left on its own.
            if (settings.Libraries.Count > 1) await ReopenAllAsync();
            else if (settings.Libraries.FirstOrDefault() is { } last) { settings.LibraryFolder = null; await SwitchLibraryAsync(last); }
        }
        if (place is { Network: not null, Id: { } id })
        {
            // Its password, and the books downloaded from its server.
            Credentials.Delete(id);
            if (place.Network.Downloads)
            {
                try { if (Directory.Exists(place.Folder)) Directory.Delete(place.Folder, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Removing a library's downloads", e); }
            }
        }
        UpdateSidebarTitle();
        ShowLibrariesSettings();
    }

    /// <summary>Opens another library: open books close, and the library opens as at startup.</summary>
    async Task SwitchLibraryAsync(LibraryPlace place)
    {
        CloseModal();
        CloseSidebar();
        if (string.Equals(place.Folder, settings.LibraryFolder, StringComparison.OrdinalIgnoreCase)) return;
        string? networkError = null;
        if (place.Network is not null)
        {
            syncStatus.Text = $"Connecting to {place.Name}…";
            syncStatus.Visibility = Visibility.Visible;
            networkError = await PrepareNetworkAsync(place);
        }
        else if (!Directory.Exists(place.Folder))
        {
            ShowNotice($"Could not find {place.Folder}.");
            return;
        }
        ReaderWindow.CloseAll();
        settings.CurrentPlace();
        settings.LibraryFolder = place.Folder;
        settings.LibraryFolderName = place.FolderName;
        settings.LibrarySourceKey = place.SourceKey;
        settings.Save();
        backStack.Clear();
        filter = new LibraryFilter();
        SelectSection("all");
        await OpenLibraryAsync(networkError);
        settings.CurrentPlace();
        settings.Save();
        UpdateSidebarTitle();
    }

    /// <summary>Opens All Libraries: every library's books in one view, as on the iPad.</summary>
    async Task SwitchToAllAsync()
    {
        CloseModal();
        CloseSidebar();
        if (settings.IsAllLibraries || settings.Libraries.Count < 2) return;
        await ReopenAllAsync();
    }

    /// <summary>(Re)opens All Libraries, after it is chosen or its libraries change.</summary>
    async Task ReopenAllAsync()
    {
        ReaderWindow.CloseAll();
        settings.CurrentPlace();
        settings.LibraryFolder = AppSettings.AllLibrariesFolder;
        settings.LibraryFolderName = null;
        settings.LibrarySourceKey = null;
        settings.Save();
        backStack.Clear();
        filter = new LibraryFilter();
        SelectSection("all");
        await OpenLibraryAsync(await PrepareAllAsync());
        UpdateSidebarTitle();
    }

    /// <summary>Shows or hides a library in All Libraries (one always stays).</summary>
    async Task ToggleInAllAsync(LibraryPlace place)
    {
        var hidden = settings.HiddenFromAll;
        if (hidden.RemoveAll(f => string.Equals(f, place.Folder, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            if (settings.Libraries.Count(l => !hidden.Contains(l.Folder, StringComparer.OrdinalIgnoreCase)) <= 1) return;
            hidden.Add(place.Folder);
        }
        settings.Save();
        await ReopenAllAsync();
        if (sidebarOpen) BuildSidebarRows();
    }

    /// <summary>The sidebar's title is the open library's name, a menu of libraries when there are several (the iPad's switch at the top of the sidebar).</summary>
    void UpdateSidebarTitle()
    {
        var place = settings.CurrentPlace();
        sidebarTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        sidebarTitle.Text = settings.IsAllLibraries ? "All Libraries" : settings.Libraries.Count > 1 && place is not null ? place.Name : "Library";
        sidebarTitleChevron.Visibility = settings.Libraries.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    MenuFlyout LibrariesMenu()
    {
        var menu = new MenuFlyout();
        var all = new ToggleMenuFlyoutItem { Text = "All Libraries", IsChecked = settings.IsAllLibraries };
        all.Click += (_, _) => _ = SwitchToAllAsync();
        menu.Items.Add(all);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var place in settings.Libraries)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = place.Name,
                IsChecked = string.Equals(place.Folder, settings.LibraryFolder, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => _ = SwitchLibraryAsync(place);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Libraries…", "\uE8F1", () => { CloseSidebar(); ShowLibrariesSettings(); }));
        return menu;
    }

    // MARK: File Names

    static readonly Dictionary<string, (string Title, string Example)> RuleText = new()
    {
        ["leadingAuthor"] = ("Author in Leading Brackets", "[天野こずえ] ARIA 第07巻"),
        ["japaneseVolume"] = ("Japanese Volume (第07巻)", "ARIA 第07巻, 全12巻"),
        ["westernVolume"] = ("Volume (v03, Vol. 3, #12)", "Berserk v02, Batman #12"),
        ["trailingNumber"] = ("Number at the End", "Starfall 3, Saga - 001"),
        ["yearPublisher"] = ("Year and Publisher in Brackets", "Saga v03 (2019) (Image)"),
        ["folderName"] = ("Series from the Folder Name", "ARIA/第07巻"),
    };

    void ShowFileNameSettings() => ShowFileNameSettings(LibraryBook.NameRules.Rules.ToList());

    void ShowFileNameSettings(List<(string Kind, bool IsOn)> rules)
    {
        var body = new StackPanel { Spacing = 14 };

        void Save(List<(string Kind, bool IsOn)> changed)
        {
            if (library is null) return;
            var json = new JsonObject
            {
                ["rules"] = new JsonArray(changed.Select(r => (JsonNode?)new JsonObject { ["kind"] = r.Kind, ["isOn"] = r.IsOn }).ToArray()),
            };
            library.SetShared("fileNames", values => values["fileNameRules"] = json);
            library.RefreshNameRules();
            ShowGrid(userAction: false, Array.Empty<LibraryBook>());
            ShowFileNameSettings(changed);
        }

        body.Children.Add(SettingsHeader("Patterns"));
        var rows = new List<UIElement>();
        for (var i = 0; i < rules.Count; i++)
        {
            var index = i;
            var (kind, on) = rules[i];
            var (title, example) = RuleText.GetValueOrDefault(kind, (kind, ""));
            var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(SettingsToggle(title, on, value =>
            {
                var changed = rules.ToList();
                changed[index] = (kind, value);
                Save(changed);
            }, example));
            var move = MoveButtons(index > 0, index < rules.Count - 1,
                () => { var c = rules.ToList(); (c[index - 1], c[index]) = (c[index], c[index - 1]); Save(c); },
                () => { var c = rules.ToList(); (c[index + 1], c[index]) = (c[index], c[index + 1]); Save(c); });
            Grid.SetColumn(move, 1);
            grid.Children.Add(move);
            rows.Add(grid);
        }
        body.Children.Add(SettingsCard(rows));
        body.Children.Add(SettingsFooter("Patterns higher in the list are tried first. What a file name says is used only where you have not edited the book's info or matched it online. The rules are shared with your other devices."));

        var standard = FileNameRules.Standard.Rules;
        var isStandard = rules.SequenceEqual(standard);
        var restore = ActionPillButton("Restore Standard Patterns", primary: false);
        restore.HorizontalAlignment = HorizontalAlignment.Left;
        restore.IsEnabled = !isStandard;
        restore.Opacity = isStandard ? 0.45 : 1;
        restore.Click += (_, _) => Save(standard.ToList());
        body.Children.Add(restore);

        // A sample of the library's file names and what is read from each.
        if (library is { } lib && lib.Books.Count > 0)
        {
            body.Children.Add(SettingsHeader("From Your Library"));
            var books = lib.Books;
            var sample = books.Count <= 30 ? books.ToList()
                : Enumerable.Range(0, 30).Select(i => books[(int)(i * (books.Count / 30.0))]).ToList();
            var rulesNow = new FileNameRules(rules);
            var sampleRows = new List<UIElement>();
            foreach (var book in sample)
            {
                var read = FileNameReader.Read(book.Title, book.File.Folder, rulesNow);
                var stack = new StackPanel { Padding = new Thickness(14, 8, 14, 8), Spacing = 2 };
                var path = SettingsText(book.File.RelativePath, 13, wrap: false);
                stack.Children.Add(path);
                stack.Children.Add(SettingsText(NameSummary(read), 12, secondary: true));
                sampleRows.Add(stack);
            }
            body.Children.Add(SettingsCard(sampleRows));
            body.Children.Add(SettingsFooter("A sample of your file names and what is read from each with the patterns above."));
        }
        ShowSettingsPage("File Names", body, ShowSettings);
    }

    /// <summary>"Series: ARIA · Number: 7 · Author: 天野こずえ".</summary>
    static string NameSummary(NameData info)
    {
        var parts = new List<string>();
        if (info.Series is { } s) parts.Add("Series: " + s);
        if (info.Number is { } n) parts.Add("Number: " + n);
        if (info.Count is { } c) parts.Add("Of: " + c);
        if (info.Writers is { Count: > 0 } w) parts.Add("Author: " + string.Join(", ", w));
        if (info.Year is { } y) parts.Add("Year: " + y);
        if (info.Publisher is { } pub) parts.Add("Publisher: " + pub);
        return parts.Count == 0 ? "Nothing read" : string.Join(" · ", parts);
    }

    // MARK: Online Lookup

    void ShowLookupSettings()
    {
        if (library is not { } lib) return;
        var current = lib.LookupSettings;
        var body = new StackPanel { Spacing = 14 };

        void Save(LookupSettings changed)
        {
            lib.LookupSettings = changed;
            ShowLookupSettings();
        }

        body.Children.Add(SettingsHeader("Sources"));
        var rows = new List<UIElement>();
        var sources = current.Sources;
        for (var i = 0; i < sources.Count; i++)
        {
            var index = i;
            var (source, on) = sources[i];
            var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(SettingsToggle(source.Name, on, value =>
            {
                var list = sources.ToList();
                list[index] = (source, value);
                Save(new LookupSettings(list, current.NameStyle, current.WriteComicInfo, current.MatchNewVolumes));
            }, source.About));
            var move = MoveButtons(index > 0, index < sources.Count - 1,
                () => { var c = sources.ToList(); (c[index - 1], c[index]) = (c[index], c[index - 1]); Save(new LookupSettings(c, current.NameStyle, current.WriteComicInfo, current.MatchNewVolumes)); },
                () => { var c = sources.ToList(); (c[index + 1], c[index]) = (c[index], c[index + 1]); Save(new LookupSettings(c, current.NameStyle, current.WriteComicInfo, current.MatchNewVolumes)); });
            Grid.SetColumn(move, 1);
            grid.Children.Add(move);
            rows.Add(grid);
        }
        body.Children.Add(SettingsCard(rows));
        body.Children.Add(SettingsFooter("Look Up Online searches the sources that are on, in this order. Series sources fill in what a whole series shares; a volume source adds each volume's own title, date and ISBN."));

        body.Children.Add(SettingsHeader("Titles and Names"));
        var style = new MonoChoiceBar<string>(NameStyle.All.Select(s => (s.Id, s.Title)).ToArray(), current.NameStyle, palette, id =>
        {
            current.NameStyle = id;
            lib.LookupSettings = current;
        });
        style.Root.Margin = new Thickness(0, 2, 0, 0);
        body.Children.Add(style.Root);
        body.Children.Add(SettingsFooter("How titles and creators' names are written when a source has them in several forms."));

        body.Children.Add(SettingsCard(SettingsToggle("Match New Volumes", current.MatchNewVolumes, on =>
        {
            current.MatchNewVolumes = on;
            lib.LookupSettings = current;
            if (on) _ = lib.MatchNewVolumesAsync();
        })));
        body.Children.Add(SettingsFooter("A book added to a series you've matched gets the series' data too."));
        body.Children.Add(SettingsFooter(string.Join(" ", LookupSource.All.Select(s => s.Credit))));
        ShowSettingsPage("Online Lookup", body, ShowSettings);
    }

    // MARK: Backups

    string? backupWorking;
    const int KeepAutomaticBackups = 5;

    static string Scratch => Path.Combine(AppSettings.Directory, "Scratch");

    static void DeleteBackup(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        else Directory.Delete(path, true);
    }

    string? BackupsFolder => settings.DataRoot is { } data ? Path.Combine(data, "Backups") : null;

    List<(string Folder, DataBackup.Manifest Manifest)> ListBackups()
    {
        if (BackupsFolder is not { } folder || !Directory.Exists(folder)) return [];
        // The iPad's backups are folders; the PC's are one .zip each.
        return Directory.EnumerateDirectories(folder)
            .Concat(Directory.EnumerateFiles(folder, "*.zip"))
            .Where(d => !Path.GetFileName(d).StartsWith('.'))
            .Select(d => (d, DataBackup.ReadManifest(d)))
            .Where(x => x.Item2 is not null)
            .Select(x => (x.d, x.Item2!))
            .OrderByDescending(x => x.Item2.CreatedAt)
            .ToList();
    }

    void ShowBackupSettings()
    {
        var body = new StackPanel { Spacing = 14 };
        var actions = new List<UIElement>();
        if (backupWorking is not null) actions.Add(SettingsValueRow(backupWorking, ""));
        else actions.Add(SettingsNavRow("Back Up Now", null, () => _ = BackUpNowAsync(), chevron: false));
        actions.Add(SettingsToggle("Back Up Every Week", settings.AutomaticBackup, on => { settings.AutomaticBackup = on; settings.Save(); }));
        actions.Add(SettingsNavRow("Restore from File…", null, () => _ = RestorePickedAsync(), chevron: false));
        body.Children.Add(SettingsCard(actions));
        body.Children.Add(SettingsFooter($"A backup holds each library's tags, Read and Favorite marks, ratings, book data, edited covers, reader settings, page tables, lists and reading progress, plus your settings. It doesn't hold the comics themselves. Backups are kept in iCloud Drive › Comic Reader › Backups, shared with your other devices; the PC makes each one as a single .zip, which uploads to iCloud far more easily than thousands of small files. The latest {KeepAutomaticBackups} weekly backups are kept."));

        body.Children.Add(SettingsHeader("Backups"));
        var list = ListBackups();
        var rows = new List<UIElement>();
        if (list.Count == 0) rows.Add(SettingsValueRow("No backups yet", ""));
        foreach (var (folder, manifest) in list)
        {
            var when = manifest.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            var detail = $"{manifest.Device} · {manifest.BookCount:N0} books with saved data{(manifest.Automatic ? " · Weekly" : "")}";
            Button row = null!;
            row = SettingsNavRow(when, null, () => BackupMenu(folder, manifest).ShowAt(row), detail, chevron: false);
            row.ContextFlyout = BackupMenu(folder, manifest);
            rows.Add(row);
        }
        body.Children.Add(SettingsCard(rows));

        body.Children.Add(SettingsHeader("Settings File"));
        body.Children.Add(SettingsCard(
            SettingsNavRow("Export Settings…", null, () => _ = ExportSettingsAsync(), chevron: false),
            SettingsNavRow("Import Settings…", null, () => _ = ImportSettingsAsync(), chevron: false)));
        body.Children.Add(SettingsFooter("Book Defaults, saved looks, file-name rules, library appearance, cover labels and reading settings, as one file. Importing replaces those settings, and iCloud takes them to your other devices."));
        ShowSettingsPage("Backups", body, ShowSettings);
    }

    MenuFlyout BackupMenu(string folder, DataBackup.Manifest manifest)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Restore…", "\uE777", () => _ = RestoreAsync(folder, manifest)));
        menu.Items.Add(Item("Show in File Explorer", "\uE838", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{folder}\"") { UseShellExecute = true }); }
            catch (Exception e) { Log.Error("Opening a backup folder", e); }
        }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Delete", "\uE74D", async () =>
        {
            var text = SettingsText("The backup is deleted from iCloud Drive on every device.");
            if (await Dialog("Delete this backup?", text, "Delete").ShowAsync() != ContentDialogResult.Primary) return;
            try { DeleteBackup(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await ShowNotice("Could not delete the backup.", e.Message); }
            ShowBackupSettings();
        }));
        return menu;
    }

    async Task ShowNotice(string title, string text)
    {
        var dialog = Dialog(title, SettingsText(text), "OK");
        dialog.CloseButtonText = "";
        await dialog.ShowAsync();
    }

    /// <summary>Makes a backup; returns false (after saying why) when it failed.</summary>
    async Task<bool> BackUpAsync(bool automatic)
    {
        if (backupWorking is not null || settings.DataRoot is not { } data || BackupsFolder is not { } folder) return false;
        backupWorking = "Backing Up…";
        if (!automatic && modalCard.Visibility == Visibility.Visible) ShowBackupSettings();
        var now = DateTimeOffset.Now;
        try
        {
            await Library.FinishSavesAsync(TimeSpan.FromSeconds(10));
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var name = "Backup " + now.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
                var target = Path.Combine(folder, name + ".zip");
                for (var n = 2; File.Exists(target) || Directory.Exists(target[..^4]); n++) target = Path.Combine(folder, $"{name} ({n}).zip");
                DataBackup.MakeZip(data, target, Scratch, now, automatic, Library.DeviceName);
                if (automatic)
                {
                    foreach (var old in ListBackups().Where(b => b.Manifest.Automatic).Skip(KeepAutomaticBackups))
                    {
                        try { DeleteBackup(old.Folder); } catch (IOException) { }
                    }
                }
            });
            if (automatic)
            {
                settings.LastAutomaticBackup = now;
                settings.Save();
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Backing up", e);
            if (!automatic) await ShowNotice("Could not back up", e.Message);
            return false;
        }
        finally
        {
            backupWorking = null;
        }
    }

    async Task BackUpNowAsync()
    {
        await BackUpAsync(automatic: false);
        if (modalCard.Visibility == Visibility.Visible) ShowBackupSettings();
    }

    /// <summary>The weekly backup, if it is on and due. Called when a library opens.</summary>
    async Task BackUpIfDueAsync()
    {
        if (!settings.AutomaticBackup) return;
        if (settings.LastAutomaticBackup is { } last && DateTimeOffset.Now - last < TimeSpan.FromDays(7)) return;
        // After the library has settled.
        await Task.Delay(TimeSpan.FromSeconds(20));
        await BackUpAsync(automatic: true);
    }

    /// <summary>A backup .zip, or a backup folder's backup.json.</summary>
    async Task RestorePickedAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".zip");
        picker.FileTypeFilter.Add(".json");
        if ((await picker.PickSingleFileAsync())?.Path is not { } path) return;
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path)!;
        if (DataBackup.ReadManifest(path) is not { } manifest)
        {
            await ShowNotice("Not a backup", "That isn't a Comic Reader backup. Pick a backup .zip, or the backup.json inside a backup folder.");
            return;
        }
        await RestoreAsync(path, manifest);
    }

    async Task RestoreAsync(string folder, DataBackup.Manifest manifest)
    {
        if (settings.DataRoot is not { } data) return;
        var when = manifest.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        var text = SettingsText("Tags, marks, ratings, book data, covers, reader settings and lists go back to how they were in the backup. Reading progress since then is kept, and books added since are left alone. A backup of how things are now is made first.");
        if (await Dialog($"Restore the backup from {when}?", text, "Restore").ShowAsync() != ContentDialogResult.Primary) return;
        if (!await BackUpAsync(automatic: false)) return;
        backupWorking = "Restoring…";
        if (modalCard.Visibility == Visibility.Visible) ShowBackupSettings();
        try
        {
            await Task.Run(() =>
            {
                var source = folder;
                string? unpacked = null;
                if (File.Exists(folder))
                {
                    Directory.CreateDirectory(Scratch);
                    unpacked = DataBackup.Unpack(folder, Scratch) ?? throw new IOException("The .zip holds no backup.");
                    source = unpacked;
                }
                try { DataBackup.Restore(source, data, DateTimeOffset.UtcNow); }
                finally
                {
                    // The unpacked copy: Scratch\restore-… (the backup may be a folder inside it).
                    var work = unpacked;
                    while (work is not null && !string.Equals(Path.GetDirectoryName(work), Scratch, StringComparison.OrdinalIgnoreCase)) work = Path.GetDirectoryName(work);
                    if (work is not null) try { Directory.Delete(work, true); } catch (IOException) { }
                }
            });
            backupWorking = null;
            Library.ForgetSaved();
            if (library is not null) await library.ReloadAsync(scanFolder: false);
            await ShowNotice("Restored", "The library now has the backup's data.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("Restoring a backup", e);
            backupWorking = null;
            await ShowNotice("Could not restore", e.Message);
        }
        if (modalCard.Visibility == Visibility.Visible) ShowBackupSettings();
    }

    async Task ExportSettingsAsync()
    {
        if (settings.DataRoot is not { } data) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
        {
            SuggestedFileName = "Comic Reader Settings " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        picker.FileTypeChoices.Add("Settings file", new List<string> { ".json" });
        var result = await picker.PickSaveFileAsync();
        if (result?.Path is not { } path) return;
        try
        {
            var current = RecordStore.ReadSettings(data) ?? new SyncedSettings();
            await File.WriteAllBytesAsync(path, current.Serialize());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await ShowNotice("Could not export the settings", e.Message);
        }
    }

    async Task ImportSettingsAsync()
    {
        if (settings.DataRoot is not { } data || library is null) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".json");
        var result = await picker.PickSingleFileAsync();
        if (result?.Path is not { } path) return;
        try
        {
            DataBackup.ImportSettings(data, await File.ReadAllBytesAsync(path), DateTimeOffset.UtcNow);
            await library.ReloadAsync(scanFolder: false);
            bitmaps.Clear();
            ShowGrid(userAction: false, Array.Empty<LibraryBook>());
            UpdateTopIcons();
            await ShowNotice("Settings imported", "Your other devices get them through iCloud.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await ShowNotice("Could not import", "That file isn't a Comic Reader settings file.");
        }
    }
}
