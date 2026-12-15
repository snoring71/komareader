import ComicCore
import Foundation
import MetricKit
import UIKit

/// Collects what's needed to find crashes that happen now and then with no clear steps:
///
/// - the activity log (`ActivityLog`): what the app was doing, with its memory use;
/// - whether the last session ended while the app was on screen (a crash, a hang the system
///   stopped, or running out of memory), which iOS doesn't tell the app;
/// - Apple's own crash and hang reports, which MetricKit hands over on the next launch, with
///   the call stacks of every thread.
///
/// Reports are saved to iCloud Drive › Comic Reader › Diagnostics (or the app's Documents
/// when iCloud is off), where they reach the Mac without anyone sending them. Settings ›
/// Diagnostics also shares them.
final class CrashReports: NSObject, MXMetricManagerSubscriber, @unchecked Sendable {
    static let shared = CrashReports()

    /// Where the running log and the session state live (on the device only).
    static let localFolder = URL.applicationSupportDirectory.appendingPathComponent("Diagnostics", isDirectory: true)
    private static var logFile: URL { localFolder.appendingPathComponent("activity.log") }
    private static var previousLogFile: URL { localFolder.appendingPathComponent("activity-previous.log") }
    private static var sessionFile: URL { localFolder.appendingPathComponent("session.json") }

    /// What the app was last doing, written as it changes, so the next launch can tell how
    /// this one ended.
    struct Session: Codable {
        var started: Date
        var build: String
        var phase: String
        var phaseChanged: Date
    }

    private let queue = DispatchQueue(label: "CrashReports", qos: .utility)
    private var session: Session?
    private var exportedPreviousLog = false

    static var buildDescription: String {
        let info = Bundle.main.infoDictionary ?? [:]
        let version = info["CFBundleShortVersionString"] as? String ?? "?"
        let build = info["CFBundleVersion"] as? String ?? "?"
        return "\(version) (\(build))"
    }

    /// Call once, first thing at launch.
    func start() {
        let fm = FileManager.default
        try? fm.createDirectory(at: Self.localFolder, withIntermediateDirectories: true)
        let previous = (try? Data(contentsOf: Self.sessionFile)).flatMap { try? JSONDecoder().decode(Session.self, from: $0) }
        // The last session's log stays beside the new one.
        try? fm.removeItem(at: Self.previousLogFile)
        try? fm.moveItem(at: Self.logFile, to: Self.previousLogFile)
        ActivityLog.start(file: Self.logFile)
        CrashSignals.install()
        NSSetUncaughtExceptionHandler { exception in
            ActivityLog.note("UNCAUGHT EXCEPTION \(exception.name.rawValue): \(exception.reason ?? "")\n"
                + exception.callStackSymbols.joined(separator: "\n"))
            ActivityLog.flush()
        }

        let device = UIDevice.current
        ActivityLog.note("LAUNCH \(Self.buildDescription) on \(Self.modelIdentifier) \(device.systemName) \(device.systemVersion)")
        if let previous {
            ActivityLog.note("previous session: started \(previous.started), build \(previous.build), last \(previous.phase) at \(previous.phaseChanged)")
        }
        session = Session(started: Date(), build: Self.buildDescription, phase: "launching", phaseChanged: Date())
        saveSession()

        // Ended while on screen, with no say from the app: a crash, a hang the system stopped,
        // or too much memory. (Swiping the app away and iOS freeing memory both happen in the
        // background.)
        if let previous, previous.phase != "background" {
            // In the app switcher the app is inactive, so swiping it away from there looks the same.
            let how = previous.phase == "inactive" ? "while inactive (or swiped away in the app switcher)" : "while \(previous.phase)"
            ActivityLog.note("previous session ended unexpectedly \(how)")
            exportPreviousLog(reason: "ended unexpectedly \(how)", previous: previous)
        }

        MXMetricManager.shared.add(self)
        NotificationCenter.default.addObserver(forName: UIApplication.didReceiveMemoryWarningNotification, object: nil, queue: nil) { _ in
            ActivityLog.note("MEMORY WARNING")
        }
    }

    /// Records the app's state ("active", "inactive", "background").
    func phaseChanged(to phase: String) {
        ActivityLog.note("phase \(phase)")
        queue.async { [self] in
            session?.phase = phase
            session?.phaseChanged = Date()
            saveSessionNow()
        }
    }

    private func saveSession() { queue.async { [self] in saveSessionNow() } }

    private func saveSessionNow() {
        guard let session, let data = try? JSONEncoder().encode(session) else { return }
        try? data.write(to: Self.sessionFile, options: .atomic)
    }

    // MARK: MetricKit

    func didReceive(_ payloads: [MXDiagnosticPayload]) {
        for payload in payloads {
            let crashes = payload.crashDiagnostics?.count ?? 0
            let hangs = payload.hangDiagnostics?.count ?? 0
            let others = (payload.cpuExceptionDiagnostics?.count ?? 0) + (payload.diskWriteExceptionDiagnostics?.count ?? 0)
            ActivityLog.note("MetricKit report: \(crashes) crash, \(hangs) hang, \(others) other")
            let kind = crashes > 0 ? "crash" : hangs > 0 ? "hang" : "diagnostic"
            let data = payload.jsonRepresentation()
            queue.async { [self] in
                write(data, name: "\(Self.stamp(payload.timeStampEnd)) \(kind) report.json")
                if crashes > 0 { exportPreviousLogNow(reason: "Apple crash report arrived", previous: nil) }
            }
        }
    }

    // MARK: Saving reports

    private func exportPreviousLog(reason: String, previous: Session?) {
        queue.async { [self] in exportPreviousLogNow(reason: reason, previous: previous) }
    }

    private func exportPreviousLogNow(reason: String, previous: Session?) {
        guard !exportedPreviousLog, let log = try? Data(contentsOf: Self.previousLogFile) else { return }
        exportedPreviousLog = true
        var header = "Comic Reader activity log: \(reason)\n"
        if let previous {
            header += "Session started \(previous.started), build \(previous.build), last \(previous.phase) at \(previous.phaseChanged)\n"
        }
        header += "Device \(Self.modelIdentifier), saved by build \(Self.buildDescription)\n\n"
        let stamp = Self.stamp(previous?.phaseChanged ?? Date())
        write(Data(header.utf8) + log, name: "\(stamp) activity log.txt")
    }

    /// Saves a report where it syncs to the other devices (iCloud Drive › Comic Reader ›
    /// Diagnostics), or in the app's Documents without iCloud.
    private func write(_ data: Data, name: String) {
        let folder = Self.reportsFolder()
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        var url = folder.appendingPathComponent(name)
        // Two reports with the same time keep both.
        var n = 2
        while FileManager.default.fileExists(atPath: url.path) {
            url = folder.appendingPathComponent("\((name as NSString).deletingPathExtension) \(n).\((name as NSString).pathExtension)")
            n += 1
        }
        try? data.write(to: url, options: .atomic)
        ActivityLog.note("saved \(name)")
        Self.pruneReports(in: folder)
    }

    /// Off the main thread: the first iCloud lookup can be slow.
    static func reportsFolder() -> URL {
        let root = FileManager.default.url(forUbiquityContainerIdentifier: nil)?.appendingPathComponent("Documents", isDirectory: true)
            ?? URL.documentsDirectory
        return root.appendingPathComponent("Diagnostics", isDirectory: true)
    }

    /// The saved reports, newest first.
    static func savedReports() -> [URL] {
        let folder = reportsFolder()
        let urls = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
        return urls.filter { !$0.lastPathComponent.hasPrefix(".") }
            .sorted { $0.lastPathComponent > $1.lastPathComponent }
    }

    /// Keeps the newest 60 reports.
    private static func pruneReports(in folder: URL) {
        for url in savedReports().dropFirst(60) { try? FileManager.default.removeItem(at: url) }
    }

    static func removeAllReports() {
        for url in savedReports() { try? FileManager.default.removeItem(at: url) }
    }

    /// A copy of the running log to share (Settings › Diagnostics).
    static func currentLogCopy() -> URL? {
        ActivityLog.flush()
        let copy = FileManager.default.temporaryDirectory.appendingPathComponent("Comic Reader activity log.txt")
        try? FileManager.default.removeItem(at: copy)
        guard var data = try? Data(contentsOf: logFile) else { return nil }
        if let previous = try? Data(contentsOf: previousLogFile) {
            data = previous + Data("\n---- this session ----\n".utf8) + data
        }
        try? data.write(to: copy)
        return copy
    }

    private static func stamp(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH.mm.ss"
        return formatter.string(from: date)
    }

    /// "iPad14,3" and the like.
    static let modelIdentifier: String = {
        var info = utsname()
        uname(&info)
        return withUnsafeBytes(of: &info.machine) { String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self) }
    }()
}

/// Writes one last line to the activity log when the app crashes, then lets the crash go on
/// as before (Apple's crash report is unaffected). Only `write(2)` is used: nothing else is
/// safe inside a signal handler.
enum CrashSignals {
    /// The line for each signal number, made before any crash: a handler can't build strings.
    private nonisolated(unsafe) static let messages = UnsafeMutablePointer<UnsafeMutablePointer<CChar>?>.allocate(capacity: 64)
    private static let signals: [(Int32, String)] = [
        (SIGABRT, "SIGABRT (abort)"), (SIGSEGV, "SIGSEGV (bad memory access)"),
        (SIGBUS, "SIGBUS (bad memory access)"), (SIGILL, "SIGILL"),
        (SIGTRAP, "SIGTRAP (Swift runtime error)"), (SIGFPE, "SIGFPE"),
    ]

    static func install() {
        messages.initialize(repeating: nil, count: 64)
        for (signal, name) in signals {
            messages[Int(signal)] = strdup("CRASHED: \(name)\n")
            Darwin.signal(signal, handler)
        }
    }

    private static let handler: @convention(c) (Int32) -> Void = { signal in
        let fd = ActivityLog.crashDescriptor
        if fd >= 0, signal >= 0, signal < 64, let message = CrashSignals.messages[Int(signal)] {
            _ = write(fd, message, strlen(message))
        }
        Darwin.signal(signal, SIG_DFL)
        raise(signal)
    }
}
