using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace KomaReader.Core.Remote;

/// <summary>
/// Reads a folder on a WebDAV server: Synology, QNAP, Nextcloud, ownCloud, Apache, rclone serve
/// and so on. Listing is PROPFIND with Depth 1; downloads are plain GETs. A port of the iPad's
/// WebDAVClient. Basic, Digest and NTLM sign-in are answered by .NET's handler.
/// </summary>
public sealed class WebDavClient : IRemoteFileClient
{
    /// <summary>The library's folder on the server, ending in "/".</summary>
    public Uri BaseUri { get; }
    readonly HttpClient http;

    public WebDavClient(Uri baseUri, string user, string password, HttpMessageHandler? handler = null)
    {
        var text = baseUri.AbsoluteUri;
        if (!text.EndsWith('/')) text += "/";
        BaseUri = new Uri(text);
        handler ??= new SocketsHttpHandler
        {
            Credentials = user.Length == 0 ? null : new NetworkCredential(user, password),
            PreAuthenticate = true,
            MaxConnectionsPerServer = 6,
            AutomaticDecompression = DecompressionMethods.All,
        };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KomaReader", "1.0"));
    }

    /// <summary>The address of a path below the library folder, each part percent-encoded.</summary>
    public Uri UriFor(string path, bool directory)
    {
        var encoded = string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        var suffix = encoded.Length == 0 ? "" : encoded + (directory ? "/" : "");
        return new Uri(BaseUri, suffix);
    }

    static readonly HttpMethod Propfind = new("PROPFIND");

    public async Task<List<RemoteItem>> ListAsync(string path, CancellationToken cancel = default)
    {
        var folder = UriFor(path, directory: true);
        using var request = new HttpRequestMessage(Propfind, folder)
        {
            Content = new StringContent(
                """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>""",
                Encoding.UTF8, "application/xml"),
        };
        request.Headers.Add("Depth", "1");
        try
        {
            using var response = await http.SendAsync(request, cancel);
            var code = (int)response.StatusCode;
            if (code != 207 && code != 200) throw RemoteException.Http(code);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancel);
            return Parse(bytes, folder);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            throw RemoteException.Explain(e, BaseUri.Host);
        }
    }

    /// <summary>Reads a PROPFIND multistatus answer, leaving out the folder itself.</summary>
    public static List<RemoteItem> Parse(byte[] xml, Uri folder)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(xml);
            document = XDocument.Load(stream);
        }
        catch (System.Xml.XmlException)
        {
            throw RemoteException.BadResponse();
        }
        var folderPath = Uri.UnescapeDataString(folder.AbsolutePath).Trim('/');
        var items = new List<RemoteItem>();
        foreach (var response in document.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
        {
            string? Value(string name) => response.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            var href = Value("href");
            if (string.IsNullOrEmpty(href)) continue;
            // href is a path or a whole address, percent-encoded.
            var raw = Uri.TryCreate(folder, href, out var resolved) ? resolved.AbsolutePath : href;
            var itemPath = Uri.UnescapeDataString(raw).Trim('/');
            if (itemPath.Length == 0 || itemPath == folderPath) continue;
            var name = itemPath[(itemPath.LastIndexOf('/') + 1)..];
            if (name.Length == 0) continue;
            var isCollection = response.Descendants().Any(e => e.Name.LocalName.Equals("collection", StringComparison.OrdinalIgnoreCase));
            long? size = long.TryParse(Value("getcontentlength"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
            DateTimeOffset? modified = DateTimeOffset.TryParse(Value("getlastmodified"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var m) ? m : null;
            items.Add(new RemoteItem(name, isCollection, isCollection ? null : size, modified));
        }
        return items;
    }

    public async Task DownloadAsync(string path, string destination, IProgress<double>? progress, CancellationToken cancel = default)
    {
        try
        {
            await HttpDownload.ToFileAsync(http, new HttpRequestMessage(HttpMethod.Get, UriFor(path, directory: false)), destination, progress, cancel);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            throw RemoteException.Explain(e, BaseUri.Host);
        }
    }

    public void Dispose() => http.Dispose();
}

/// <summary>Streams a response to a file, reporting progress from its length.</summary>
static class HttpDownload
{
    public static async Task ToFileAsync(HttpClient http, HttpRequestMessage request, string destination, IProgress<double>? progress, CancellationToken cancel)
    {
        using (request)
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode) throw RemoteException.Http((int)response.StatusCode);
            var total = response.Content.Headers.ContentLength;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = await response.Content.ReadAsStreamAsync(cancel);
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long written = 0;
            var lastReport = -1.0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancel)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                written += read;
                if (total is > 0 && progress is not null)
                {
                    // Whole percents, so the window isn't redrawn on every block.
                    var fraction = Math.Min(0.99, Math.Floor(written * 100.0 / total.Value) / 100);
                    if (fraction != lastReport) { lastReport = fraction; progress.Report(fraction); }
                }
            }
        }
    }
}
