namespace KomaReader.Core;

/// <summary>
/// Changes files in the synced data folder in place, never by swapping in a new file.
///
/// iCloud for Windows refuses to let a file be moved, replaced or deleted while it is downloading
/// it ("Download In Progress: You can move or delete files in iCloud Drive when they're done
/// syncing"), and the program that tried waits until someone closes that message. A swapped-in
/// file is also a new file to iCloud, which it uploads from scratch and may refuse to mark as
/// synced. Writing into the existing file avoids both. The file is open to nobody else meanwhile,
/// so iCloud never reads half of it, and nothing can change it between the read and the write.
/// </summary>
public static class SyncedFile
{
    static readonly int[] RetryDelays = [20, 40, 80, 160, 320];

    /// <summary>
    /// Reads the file (null when it is missing or empty), and writes what <paramref name="change"/>
    /// makes of it, or leaves it alone when that is null. iCloud holds a file for a moment while it
    /// uploads it, so opening it is tried for a little under a second before giving up.
    /// </summary>
    public static void Update(string path, Func<byte[]?, byte[]?> change)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = Open(path);
        byte[]? existing = null;
        if (stream.Length > 0)
        {
            existing = new byte[stream.Length];
            stream.ReadExactly(existing);
        }
        if (change(existing) is not { } data) return;
        stream.Position = 0;
        stream.Write(data);
        stream.SetLength(data.Length);
    }

    public static void Write(string path, byte[] data) => Update(path, _ => data);

    static FileStream Open(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
            }
            catch (Exception e) when (attempt < RetryDelays.Length && (e is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }

    /// <summary>
    /// The file's bytes, or null when it is missing or can't be read. Lets iCloud replace or delete
    /// the file meanwhile, and tries again for a moment when another program is writing it.
    /// </summary>
    public static byte[]? Read(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
                var data = new byte[stream.Length];
                stream.ReadExactly(data);
                return data;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return null; }
            catch (IOException)
            {
                if (attempt >= 2) return null;
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }
}
