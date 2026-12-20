namespace KomaReader.Core.Remote;

/// <summary>
/// Where a network library's books come from, as the iPad's LibrarySource has it: a WebDAV
/// folder, an SMB share, or a Komga or Kavita server. The password or API key is not kept here
/// (it is in Windows Credential Manager under the library's id).
/// </summary>
public sealed class NetworkSource
{
    /// <summary><c>webdav</c>, <c>smb</c>, <c>komga</c> or <c>kavita</c>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>The folder's or server's address (WebDAV, Komga, Kavita).</summary>
    public string? Url { get; set; }
    public string? User { get; set; }
    /// <summary>SMB: the server's name or address, the share, and the folder in the share ("" for the share itself).</summary>
    public string? Host { get; set; }
    public string? Share { get; set; }
    public string? Folder { get; set; }

    public bool IsServer => Kind is "komga" or "kavita";

    /// <summary>Books are listed from a server and downloaded on demand (SMB is read in place, as a Windows network folder).</summary>
    public bool Downloads => Kind != "smb";

    /// <summary>What Settings shows under the library's name: "WebDAV · nas.local".</summary>
    public string Description => Kind switch
    {
        "webdav" => $"WebDAV · {HostOf(Url)}",
        "smb" => $"SMB · {Host}/{Share}",
        "komga" => $"Komga · {HostOf(Url)}",
        "kavita" => $"Kavita · {HostOf(Url)}",
        _ => Kind,
    };

    static string HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url ?? "";

    /// <summary>The SMB share's folder as Windows names it: <c>\\host\share\folder</c>.</summary>
    public string UncPath
    {
        get
        {
            var parts = new[] { Host ?? "", Share ?? "" }.Concat(Parts(Folder));
            return @"\\" + string.Join('\\', parts.Select(p => p.Trim('\\', '/')).Where(p => p.Length > 0));
        }
    }

    /// <summary>The share alone (<c>\\host\share</c>), which Windows signs in to.</summary>
    public string UncShare => $@"\\{Host?.Trim('\\', '/')}\{Share?.Trim('\\', '/')}";

    static IEnumerable<string> Parts(string? path) =>
        (path ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The address as typed, checked: an http or https address with a host. Null with a reason
    /// otherwise.
    /// </summary>
    public static (Uri? Uri, string? Error) ParseAddress(string text, bool server)
    {
        text = text.Trim();
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            return (null, server ? "Enter the server's address, starting with https:// or http://." : "Enter the folder's address, starting with https:// or http://.");
        return (uri, null);
    }

    /// <summary>
    /// <c>library.json</c>'s <c>sourceKey</c>, worked out as the iPad does, so a library added on
    /// both shares its progress, covers and marks: <c>webdav://host:port/path</c>,
    /// <c>smb://host/share/folder</c>, <c>komga://host:port/path</c>, <c>kavita://…</c>.
    /// </summary>
    public string SourceKey
    {
        get
        {
            if (Kind == "smb")
                return $"smb://{Host?.Trim()}/{string.Join('/', new[] { Share?.Trim() ?? "" }.Concat(Parts(Folder)).Where(p => p.Length > 0))}";
            var uri = new Uri(Url!);
            var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
            return $"{Kind}://{uri.Host}{port}{PathOf(Url!, uri)}";
        }
    }

    /// <summary>The address's path, decoded, as Foundation's URL.path gives it ("" when there is none).</summary>
    static string PathOf(string text, Uri uri)
    {
        var afterScheme = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..];
        if (!afterScheme.Contains('/')) return "";
        return Uri.UnescapeDataString(uri.AbsolutePath);
    }

    /// <summary><c>library.json</c>'s <c>folderName</c>: the folder's last name, or the server's kind.</summary>
    public string FolderName
    {
        get
        {
            switch (Kind)
            {
                case "komga": return "Komga";
                case "kavita": return "Kavita";
                case "smb":
                    return new[] { Share ?? "" }.Concat(Parts(Folder)).LastOrDefault(p => p.Length > 0) ?? Host ?? "SMB";
                default:
                    var uri = new Uri(Url!);
                    var last = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/').Split('/').Last();
                    return last.Length == 0 ? uri.Host : last;
            }
        }
    }

    /// <summary>A client for the source (WebDAV, Komga, Kavita); SMB has none, as Windows reads the share itself.</summary>
    public IRemoteFileClient? Client(string password, HttpMessageHandler? handler = null) => Kind switch
    {
        "webdav" => new WebDavClient(new Uri(Url!), User ?? "", password, handler),
        "komga" => new KomgaClient(new Uri(Url!), User ?? "", password, handler),
        "kavita" => new KavitaClient(new Uri(Url!), password, handler),
        _ => null,
    };
}
