import Foundation

/// Unpacks a whole archive (a backup's .zip, #167).
public enum ArchiveExtract {
    /// Writes every file in the archive under `folder`, keeping its folders. Entries that
    /// would land outside `folder` (absolute paths, "..") are skipped.
    public static func extractAll(from archive: URL, to folder: URL) throws {
        let fm = FileManager()
        try fm.createDirectory(at: folder, withIntermediateDirectories: true)
        try LibArchive.forEachEntry(in: archive) { path, reader in
            let parts = path.split(separator: "/").map(String.init)
            guard !parts.isEmpty, !path.hasPrefix("/"), !parts.contains(".."), !parts.contains("__MACOSX") else { return .next }
            let target = parts.reduce(folder) { $0.appendingPathComponent($1) }
            try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            try reader.readAll().write(to: target, options: .atomic)
            return .next
        }
    }
}
