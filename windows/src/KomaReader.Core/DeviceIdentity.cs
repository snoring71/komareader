namespace KomaReader.Core;

/// <summary>
/// A stable, anonymous id for this PC, used as its key in a book's <c>progress</c>. The iPad
/// app names ids that start with <c>windows-</c> "Windows" in its hand-off prompt.
/// </summary>
public static class DeviceIdentity
{
    public const string Prefix = "windows";

    /// <summary>The id kept in <paramref name="file"/> (on this PC only), made on first use.</summary>
    public static string Current(string file)
    {
        try
        {
            var existing = File.ReadAllText(file).Trim();
            if (existing.Length > 0) return existing;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        var id = $"{Prefix}-{Guid.NewGuid().ToString("N")[..8]}";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, id);
        return id;
    }

    /// <summary>A friendly name for a device id, from its prefix ("ipad-1a2b3c4d" gives "iPad").</summary>
    public static string DisplayName(string deviceId) => deviceId.Split('-')[0].ToLowerInvariant() switch
    {
        "ipad" => "iPad",
        "iphone" => "iPhone",
        "mac" => "Mac",
        "win" or "windows" => "Windows",
        _ => "another device",
    };
}
