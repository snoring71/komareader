using System.Security.Cryptography;
using System.Text;

namespace KomaReader.Core;

/// <summary>
/// Ids that every device works out the same way from the same input, so two devices that see
/// a library or a book before iCloud has synced still agree on its id (docs/SCHEMA.md, "Ids").
///
/// SHA-256 of the UTF-8 text <c>komareader:&lt;kind&gt;:&lt;name&gt;</c> with the name in
/// Unicode NFC, cut to 16 bytes and stamped as an RFC 9562 version 8 UUID, in upper case.
/// </summary>
public static class StableId
{
    /// <summary>Id for a new library, from its folder name (or its source key).</summary>
    public static string Library(string folderName) => Make("library", folderName);

    /// <summary>Id for a book seen for the first time, from its path in the library folder.</summary>
    public static string Book(string path) => Make("book", path);

    static string Make(string kind, string name)
    {
        var text = $"komareader:{kind}:{name.Normalize(NormalizationForm.FormC)}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 variant
        var hex = Convert.ToHexString(bytes); // upper case
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }
}
