import ComicCore
import Foundation

/// Puts a ComicInfo.xml into a CBZ (ZIP) file (#175), so other apps can read the book's data
/// from the file itself. The pages are not touched or recompressed: the new entry goes where
/// the archive's index (central directory) was, and the index is written again after it, with
/// any older ComicInfo.xml left out. The work is done on a copy that replaces the file only
/// once it is complete.
public enum ZipComicInfoWriter {
    public enum Failure: LocalizedError, Equatable {
        case notZip
        case tooLarge
        case unsupported

        public var errorDescription: String? {
            switch self {
            case .notZip: return "The file is not a ZIP archive."
            case .tooLarge: return "The file is larger than 4 GB, which needs ZIP64. It was left as it is."
            case .unsupported: return "The archive is split over several files, which is not supported."
            }
        }
    }

    /// Writes `xml` as `ComicInfo.xml` at the top of the archive at `url`, replacing any
    /// ComicInfo.xml already in it. Coordinated with iCloud and other apps.
    public static func write(_ xml: Data, intoZipAt url: URL) throws {
        var coordinationError: NSError?
        var failure: Error?
        NSFileCoordinator().coordinate(writingItemAt: url, options: .forReplacing, error: &coordinationError) { target in
            do {
                try writeUncoordinated(xml, intoZipAt: target)
            } catch {
                failure = error
            }
        }
        if let coordinationError { throw coordinationError }
        if let failure { throw failure }
    }

    /// The work of `write`, without file coordination (for tests and files the app owns).
    public static func writeUncoordinated(_ xml: Data, intoZipAt url: URL) throws {
        let fm = FileManager.default
        let scratch = try fm.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: url, create: true)
        defer { try? fm.removeItem(at: scratch) }
        let copy = scratch.appendingPathComponent(url.lastPathComponent)
        try fm.copyItem(at: url, to: copy)
        try rewrite(copy, xml: xml)
        _ = try fm.replaceItemAt(url, withItemAt: copy)
    }

    // MARK: ZIP

    private static let endSignature: UInt32 = 0x0605_4B50
    private static let zip64LocatorSignature: UInt32 = 0x0706_4B50
    private static let centralSignature: UInt32 = 0x0201_4B50
    private static let localSignature: UInt32 = 0x0403_4B50

    private static func rewrite(_ url: URL, xml: Data) throws {
        let handle = try FileHandle(forUpdating: url)
        defer { try? handle.close() }
        let size = try handle.seekToEnd()
        guard size >= 22 else { throw Failure.notZip }

        // The end record is in the last 22 bytes plus up to 64 KB of comment.
        let tailLength = min(size, 22 + 0xFFFF)
        try handle.seek(toOffset: size - tailLength)
        guard let tail = try handle.read(upToCount: Int(tailLength)), tail.count == Int(tailLength) else { throw Failure.notZip }
        var endAt: Int?
        var i = tail.count - 22
        while i >= 0 {
            if tail.uint32(at: i) == endSignature {
                let commentLength = Int(tail.uint16(at: i + 20))
                if i + 22 + commentLength == tail.count { endAt = i; break }
            }
            i -= 1
        }
        guard let end = endAt else { throw Failure.notZip }
        if end >= 20, tail.uint32(at: end - 20) == zip64LocatorSignature { throw Failure.tooLarge }
        let disk = tail.uint16(at: end + 4), directoryDisk = tail.uint16(at: end + 6)
        let entriesHere = tail.uint16(at: end + 8), entries = tail.uint16(at: end + 10)
        let directorySize = tail.uint32(at: end + 12), directoryOffset = tail.uint32(at: end + 16)
        let comment = tail.subdata(in: (end + 22)..<tail.count)
        guard disk == 0, directoryDisk == 0, entriesHere == entries else { throw Failure.unsupported }
        guard entries != 0xFFFF, directorySize != 0xFFFF_FFFF, directoryOffset != 0xFFFF_FFFF else { throw Failure.tooLarge }
        guard UInt64(directoryOffset) + UInt64(directorySize) <= size else { throw Failure.notZip }

        try handle.seek(toOffset: UInt64(directoryOffset))
        guard let directory = try handle.read(upToCount: Int(directorySize)), directory.count == Int(directorySize) else { throw Failure.notZip }

        // Keep every entry of the index but older ComicInfo.xml files.
        var kept = Data()
        var keptCount = 0
        var at = 0
        for _ in 0..<Int(entries) {
            guard at + 46 <= directory.count, directory.uint32(at: at) == centralSignature else { throw Failure.notZip }
            let nameLength = Int(directory.uint16(at: at + 28))
            let extraLength = Int(directory.uint16(at: at + 30))
            let commentLength = Int(directory.uint16(at: at + 32))
            let length = 46 + nameLength + extraLength + commentLength
            guard at + length <= directory.count else { throw Failure.notZip }
            let nameData = directory.subdata(in: (at + 46)..<(at + 46 + nameLength))
            let name = String(data: nameData, encoding: .utf8) ?? String(decoding: nameData, as: UTF8.self)
            if !BookData.isComicInfo(path: name) {
                kept.append(directory.subdata(in: at..<(at + length)))
                keptCount += 1
            }
            at += length
        }
        guard keptCount + 1 < 0xFFFF else { throw Failure.tooLarge }

        let name = Data("ComicInfo.xml".utf8)
        let crc = CRC32.checksum(xml)
        let (time, date) = dosDateTime(Date())
        let localOffset = UInt64(directoryOffset)

        var local = Data()
        local.append(le32: localSignature)
        local.append(le16: 20)          // version needed
        local.append(le16: 0x0800)      // UTF-8 names
        local.append(le16: 0)           // stored
        local.append(le16: time)
        local.append(le16: date)
        local.append(le32: crc)
        local.append(le32: UInt32(xml.count))
        local.append(le32: UInt32(xml.count))
        local.append(le16: UInt16(name.count))
        local.append(le16: 0)
        local.append(name)
        local.append(xml)

        var central = Data()
        central.append(le32: centralSignature)
        central.append(le16: 0x0314)    // made by: version 20, Unix
        central.append(le16: 20)
        central.append(le16: 0x0800)
        central.append(le16: 0)
        central.append(le16: time)
        central.append(le16: date)
        central.append(le32: crc)
        central.append(le32: UInt32(xml.count))
        central.append(le32: UInt32(xml.count))
        central.append(le16: UInt16(name.count))
        central.append(le16: 0)         // extra
        central.append(le16: 0)         // comment
        central.append(le16: 0)         // disk
        central.append(le16: 0)         // internal attributes
        central.append(le32: 0o100644 << 16) // external attributes: a regular file, rw-r--r--
        central.append(le32: UInt32(localOffset))
        central.append(name)

        let newDirectoryOffset = localOffset + UInt64(local.count)
        let newDirectorySize = UInt64(kept.count + central.count)
        guard newDirectoryOffset + newDirectorySize < 0xFFFF_FFFF else { throw Failure.tooLarge }

        var endRecord = Data()
        endRecord.append(le32: endSignature)
        endRecord.append(le16: 0)
        endRecord.append(le16: 0)
        endRecord.append(le16: UInt16(keptCount + 1))
        endRecord.append(le16: UInt16(keptCount + 1))
        endRecord.append(le32: UInt32(newDirectorySize))
        endRecord.append(le32: UInt32(newDirectoryOffset))
        endRecord.append(le16: UInt16(comment.count))
        endRecord.append(comment)

        try handle.truncate(atOffset: localOffset)
        try handle.seek(toOffset: localOffset)
        try handle.write(contentsOf: local + kept + central + endRecord)
        try handle.synchronize()
    }

    private static func dosDateTime(_ date: Date) -> (time: UInt16, date: UInt16) {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .current
        let c = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        let year = max(1980, c.year ?? 1980)
        let time = UInt16(((c.hour ?? 0) << 11) | ((c.minute ?? 0) << 5) | ((c.second ?? 0) / 2))
        let day = UInt16(((year - 1980) << 9) | ((c.month ?? 1) << 5) | (c.day ?? 1))
        return (time, day)
    }
}

/// The CRC-32 ZIP uses (IEEE 802.3, reflected).
enum CRC32 {
    private static let table: [UInt32] = (0..<256).map { n -> UInt32 in
        var c = UInt32(n)
        for _ in 0..<8 { c = (c & 1) != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1 }
        return c
    }

    static func checksum(_ data: Data) -> UInt32 {
        var crc: UInt32 = 0xFFFF_FFFF
        for byte in data { crc = table[Int((crc ^ UInt32(byte)) & 0xFF)] ^ (crc >> 8) }
        return crc ^ 0xFFFF_FFFF
    }
}

private extension Data {
    func uint16(at offset: Int) -> UInt16 {
        let i = startIndex + offset
        return UInt16(self[i]) | UInt16(self[i + 1]) << 8
    }

    func uint32(at offset: Int) -> UInt32 {
        let i = startIndex + offset
        return UInt32(self[i]) | UInt32(self[i + 1]) << 8 | UInt32(self[i + 2]) << 16 | UInt32(self[i + 3]) << 24
    }

    mutating func append(le16 value: UInt16) {
        append(UInt8(value & 0xFF))
        append(UInt8(value >> 8))
    }

    mutating func append(le32 value: UInt32) {
        for shift in stride(from: 0, to: 32, by: 8) { append(UInt8((value >> UInt32(shift)) & 0xFF)) }
    }
}
