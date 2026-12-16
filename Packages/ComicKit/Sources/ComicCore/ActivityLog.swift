import Foundation
#if canImport(Darwin)
import Darwin
#endif

/// A short running log of what the app was doing (opened a book, turned a page, made a cover),
/// kept on the device so that after a crash the last lines show what led up to it. Each line
/// carries the time and the app's memory use, since iOS ends an app that uses too much memory
/// without a crash report.
///
/// Lines are appended to a file as they come, through one serial queue, so they are on disk
/// even when the app ends a moment later. The app starts it with `start(file:)`; until then
/// `note` does nothing, so packages can call it freely (tests included).
public enum ActivityLog {
    /// Writes one line. The message is only built when the log is running.
    public static func note(_ message: @autoclosure () -> String) {
        guard let writer = ActivityLogWriter.shared else { return }
        writer.append(message(), date: Date(), memory: memoryFootprint())
    }

    /// Starts writing to `file` (appending), keeping it under about `limit` bytes: when it
    /// grows past that, the older half is dropped.
    public static func start(file: URL, limit: Int = 1_500_000) {
        ActivityLogWriter.shared = ActivityLogWriter(file: file, limit: limit)
    }

    /// The open file, for a crash handler to write a last line with `write(2)` (a plain
    /// value, as nothing else is safe to touch in a signal handler).
    public nonisolated(unsafe) static var crashDescriptor: Int32 = -1

    /// Waits for the lines written so far to reach the file.
    public static func flush() { ActivityLogWriter.shared?.flush() }

    /// The app's memory use as iOS counts it against its limit, in bytes.
    public static func memoryFootprint() -> UInt64 {
        #if canImport(Darwin)
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
        let result = withUnsafeMutablePointer(to: &info) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return result == KERN_SUCCESS ? info.phys_footprint : 0
        #else
        return 0
        #endif
    }
}

final class ActivityLogWriter: @unchecked Sendable {
    nonisolated(unsafe) static var shared: ActivityLogWriter?

    let file: URL
    let limit: Int
    private(set) var descriptor: Int32 = -1
    private let queue = DispatchQueue(label: "ActivityLog", qos: .utility)
    private var size = 0
    private let formatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "HH:mm:ss.SSS"
        return formatter
    }()

    init(file: URL, limit: Int) {
        self.file = file
        self.limit = limit
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        reopen()
    }

    private func reopen() {
        if descriptor >= 0 { close(descriptor) }
        descriptor = open(file.path, O_WRONLY | O_CREAT | O_APPEND, 0o644)
        ActivityLog.crashDescriptor = descriptor
        size = (try? FileManager.default.attributesOfItem(atPath: file.path)[.size] as? Int) ?? 0
    }

    func append(_ message: String, date: Date, memory: UInt64) {
        let thread = Thread.isMainThread ? "main" : "bg"
        queue.async { [self] in
            let line = "\(formatter.string(from: date)) \(memory / 1_048_576)MB \(thread) \(message)\n"
            let data = Array(line.utf8)
            guard descriptor >= 0 else { return }
            _ = data.withUnsafeBytes { write(descriptor, $0.baseAddress, $0.count) }
            size += data.count
            if size > limit { trim() }
        }
    }

    func flush() {
        queue.sync {}
    }

    /// Keeps the newer half of the file.
    private func trim() {
        guard let data = try? Data(contentsOf: file) else { return }
        var tail = data.suffix(limit / 2)
        if let newline = tail.firstIndex(of: UInt8(ascii: "\n")) { tail = tail[(newline + 1)...] }
        try? Data(tail).write(to: file, options: .atomic)
        reopen()
    }
}
