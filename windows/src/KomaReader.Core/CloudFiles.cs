namespace KomaReader.Core;

/// <summary>Files that a sync engine (iCloud for Windows) shows but has not downloaded yet.</summary>
public static class CloudFiles
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS and FILE_ATTRIBUTE_RECALL_ON_OPEN: reading the file
    // makes Windows download it first, which can take seconds per file.
    const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    public static bool IsCloudOnly(System.IO.FileInfo file)
    {
        try
        {
            var attributes = file.Attributes;
            return (attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0;
        }
        catch (IOException) { return false; }
    }

    public static bool IsCloudOnly(string path) => IsCloudOnly(new System.IO.FileInfo(path));

    /// <summary>
    /// Downloads files by reading them, several at a time, calling <paramref name="progress"/>
    /// with the number done now and then. Returns when all are done or <paramref name="cancel"/> fires.
    /// </summary>
    public static async Task DownloadAsync(IReadOnlyList<string> paths, Action<int> progress, CancellationToken cancel)
    {
        var done = 0;
        await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancel }, async (path, token) =>
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
                var buffer = new byte[4096];
                while (await stream.ReadAsync(buffer, token) > 0) { }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var count = Interlocked.Increment(ref done);
            if (count % 100 == 0) progress(count);
        });
        progress(done);
    }
}
