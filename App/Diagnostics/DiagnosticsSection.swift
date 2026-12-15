import SwiftUI

/// Settings › Diagnostics: the crash reports saved so far, and sharing them with the activity log.
struct DiagnosticsSection: View {
    @State private var reports: [URL] = []
    @State private var shareItems: [URL] = []
    @State private var confirmClear = false

    var body: some View {
        Section {
            LabeledContent("Saved Reports", value: "\(reports.count)")
                .accessibilityIdentifier("settings-diagnostics-count")
            ShareLink(items: shareItems) {
                Text("Share Reports and Activity Log")
            }
            .disabled(shareItems.isEmpty)
            if !reports.isEmpty {
                Button("Delete Reports", role: .destructive) { confirmClear = true }
                    .confirmationDialog("Delete the saved reports on all your devices?", isPresented: $confirmClear, titleVisibility: .visible) {
                        Button("Delete Reports", role: .destructive) {
                            Task {
                                await Task.detached { CrashReports.removeAllReports() }.value
                                await load()
                            }
                        }
                    }
            }
        } header: {
            Text("Diagnostics")
        } footer: {
            Text("When Comic Reader closes unexpectedly, it saves what it was doing just before, and Apple's crash report when it arrives (usually on the next launch). They're kept in iCloud Drive › Comic Reader › Diagnostics. They hold file names from your library, but nothing is sent anywhere unless you share it.")
        }
        .task { await load() }
    }

    private func load() async {
        let (found, log) = await Task.detached { (CrashReports.savedReports(), CrashReports.currentLogCopy()) }.value
        reports = found
        shareItems = found + (log.map { [$0] } ?? [])
    }
}
