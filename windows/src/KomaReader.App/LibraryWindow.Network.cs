using KomaReader.Core.Remote;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Settings › Libraries › Add Network Library: a WebDAV folder, an SMB shared folder, or a Komga
/// or Kavita server, as on the iPad. The details are checked (the folder is listed, or the share
/// signed in to) before the library is added and opened.
/// </summary>
public sealed partial class LibraryWindow
{
    void ShowNetworkLibraryForm(string kind)
    {
        var p = palette;
        var body = new StackPanel { Spacing = 14 };
        var usesAddress = kind != "smb";

        TextBox Field(string header, string placeholder, string text = "")
        {
            var box = new TextBox { Header = header, PlaceholderText = placeholder, Text = text, FontFamily = Look.Font, IsSpellCheckEnabled = false };
            Monochrome(box.Resources);
            return box;
        }

        PasswordBox Secret(string header)
        {
            var box = new PasswordBox { Header = header, FontFamily = Look.Font };
            Monochrome(box.Resources);
            return box;
        }

        // Server
        var address = Field(kind == "webdav" ? "Folder address" : "Server address", kind switch
        {
            "komga" => "https://komga.local:25600",
            "kavita" => "https://kavita.local:5000",
            _ => "https://nas.local:5006/comics",
        });
        address.InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) } };
        var host = Field("Server (name or address)", "192.168.1.20 or nas.local");
        var share = Field("Share", "Comics");
        var folder = Field("Folder in the share (optional)", "Manga");
        body.Children.Add(SettingsHeader(kind == "webdav" ? "Folder Address" : "Server"));
        body.Children.Add((usesAddress ? FormCard(address) : FormCard(host, share, folder)));
        body.Children.Add(SettingsFooter(kind switch
        {
            "webdav" => "The address of the folder that holds your comics on the WebDAV server, as your NAS or cloud service shows it.",
            "smb" => "A shared folder on a NAS, a Mac with File Sharing on, or another PC. Windows reads it like a folder, so books open straight from the share.",
            "komga" => "Your Komga server's address, with its port.",
            _ => "Your Kavita server's address, with its port.",
        }));

        // Sign in
        var user = Field(kind == "komga" ? "Email or user name" : "User name", kind == "smb" ? "Leave empty to use this PC's account" : "");
        var password = Secret(kind == "kavita" ? "API key" : kind == "komga" ? "Password or API key" : "Password");
        body.Children.Add(SettingsHeader("Sign In"));
        body.Children.Add((kind == "kavita" ? FormCard(password) : FormCard(user, password)));
        var signInHelp = kind switch
        {
            "kavita" => "Your API key is in Kavita under User Settings › 3rd Party Clients (or API Key / OPDS).",
            "komga" => "Your Komga email and password. Or leave the user name empty and put an API key (Komga › Account Settings › API Keys) in the password field.",
            "smb" => "For another Windows PC, use its account's user name and password; with a Microsoft account, its email and password (not your PIN).",
            _ => null,
        };
        if (signInHelp is not null) body.Children.Add(SettingsFooter(signInHelp));

        // Name
        var name = Field("Name (optional)", kind switch { "komga" => "Komga", "kavita" => "Kavita", _ => "" });
        body.Children.Add(FormCard(name));
        body.Children.Add(SettingsFooter(kind switch
        {
            "komga" or "kavita" => "Books are listed from the server and downloaded when you open them. Covers come from the server, and reading progress goes both ways. The password or key is kept in Windows Credential Manager.",
            "smb" => "Reading progress, covers and marks sync with an SMB library added on your iPad from the same server and share. The password is kept in Windows Credential Manager.",
            _ => "Books are listed from the server and downloaded when you open them. The password is kept in Windows Credential Manager.",
        }));

        var error = SettingsText("", 13.5);
        error.Foreground = Look.Brush(Color.FromArgb(255, 0xE5, 0x48, 0x4D));
        error.Visibility = Visibility.Collapsed;
        body.Children.Add(error);

        var add = ActionPillButton("Add Library", primary: true);
        var checking = new ProgressRing { IsActive = false, Width = 20, Height = 20, Foreground = Look.Brush(p.Text), Visibility = Visibility.Collapsed };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(add);
        row.Children.Add(checking);
        body.Children.Add(row);

        void UpdateEnabled() => add.IsEnabled = usesAddress ? address.Text.Trim().Length > 0 : host.Text.Trim().Length > 0 && share.Text.Trim().Length > 0;
        address.TextChanged += (_, _) => UpdateEnabled();
        host.TextChanged += (_, _) => UpdateEnabled();
        share.TextChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();

        add.Click += async (_, _) =>
        {
            var source = new NetworkSource { Kind = kind, User = kind == "kavita" ? null : user.Text.Trim() };
            if (usesAddress)
            {
                var (uri, problem) = NetworkSource.ParseAddress(address.Text, server: kind != "webdav");
                if (uri is null) { Show(problem!); return; }
                // Kept as typed (with https:// added), so the library's key matches the iPad's.
                var typed = address.Text.Trim();
                source.Url = typed.Contains("://", StringComparison.Ordinal) ? typed : "https://" + typed;
            }
            else
            {
                source.Host = host.Text.Trim().TrimStart('\\', '/');
                source.Share = share.Text.Trim().Trim('\\', '/');
                source.Folder = folder.Text.Trim().Trim('\\', '/').Replace('\\', '/');
            }
            if (source.IsServer && password.Password.Length == 0) { Show("Enter the API key or password."); return; }
            add.IsEnabled = false;
            checking.IsActive = true;
            checking.Visibility = Visibility.Visible;
            error.Visibility = Visibility.Collapsed;
            var result = await AddNetworkLibraryAsync(source, password.Password, name.Text.Trim());
            checking.IsActive = false;
            checking.Visibility = Visibility.Collapsed;
            UpdateEnabled();
            if (result is not null) Show(result);
        };

        void Show(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        var title = kind switch
        {
            "webdav" => "WebDAV Library",
            "smb" => "SMB Library",
            "komga" => "Komga Server",
            _ => "Kavita Server",
        };
        ShowSettingsPage(title, body, ShowLibrariesSettings);
    }

    /// <summary>A card of text fields, spaced like the iPad's form sections.</summary>
    Border FormCard(params FrameworkElement[] fields)
    {
        var stack = new StackPanel { Spacing = 12, Padding = new Thickness(14, 12, 14, 14) };
        foreach (var field in fields) stack.Children.Add(field);
        var card = SettingsCard();
        card.Child = stack;
        return card;
    }

    /// <summary>Text fields that underline in the page's text color, not the Windows accent (no blue, as on the iPad).</summary>
    void Monochrome(ResourceDictionary resources)
    {
        var text = Look.Brush(palette.Text);
        resources["TextControlBorderBrushFocused"] = text;
        resources["TextControlSelectionHighlightColor"] = Look.Brush(palette.Secondary);
    }

    /// <summary>
    /// Checks a network library (lists its folder, or signs in to the share), saves its password
    /// in Credential Manager and opens it. The same server added again opens the one already
    /// there with the new password. Returns why it couldn't be added, or null.
    /// </summary>
    async Task<string?> AddNetworkLibraryAsync(NetworkSource source, string password, string name)
    {
        var id = Guid.NewGuid().ToString().ToUpperInvariant();
        if (source.Downloads)
        {
            using var client = source.Client(password)!;
            try
            {
                await client.ListAsync("");
            }
            catch (Exception e)
            {
                Log.Error($"Checking {source.Description}", e);
                return e.Message;
            }
        }
        else if (await NetworkShare.ConnectAsync(source, password) is { } problem)
        {
            return problem;
        }

        var key = source.SourceKey;
        if (settings.Libraries.FirstOrDefault(l => l.Network is not null && l.SourceKey == key && l.Id is not null) is { } existing)
        {
            Credentials.Save(existing.Id!, password);
            existing.Network = source;
            if (name.Length > 0) existing.Name = name;
            settings.Save();
            if (string.Equals(existing.Folder, settings.LibraryFolder, StringComparison.OrdinalIgnoreCase))
            {
                // Already open: list it again with the new details.
                CloseModal();
                settings.LibraryFolder = null;
            }
            await SwitchLibraryAsync(existing);
            return null;
        }

        var place = new LibraryPlace
        {
            Id = id,
            Name = name.Length > 0 ? name : source.FolderName,
            Folder = source.Downloads ? LibraryPlace.DownloadsFolder(id) : source.UncPath,
            FolderName = source.FolderName,
            SourceKey = key,
            Network = source,
        };
        Credentials.Save(id, password);
        settings.Libraries.Add(place);
        settings.Save();
        await SwitchLibraryAsync(place);
        return null;
    }
}
