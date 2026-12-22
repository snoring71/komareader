import SwiftUI

struct SettingsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @AppStorage(SettingsKeys.coverShape) private var coverShape: CoverShape = .comic
    @AppStorage(SettingsKeys.coverShadow) private var coverShadow: Double = CoverStyle.defaultShadowStrength
    @AppStorage(SettingsKeys.coverShadowDirection) private var shadowDirection: CoverShadowDirection = .around
    @AppStorage(SettingsKeys.roundedCorners) private var roundedCorners = true
    @AppStorage(CoverIntro.settingKey) private var showCoverIntro = true
    @AppStorage(ShelfFlight.settingKey) private var openFromShelf = true
    @AppStorage(PageTurnFeedback.soundKey) private var pageTurnSound = false
    @AppStorage(PageTurnFeedback.hapticKey) private var pageTurnHaptic = false
    @AppStorage(PageLoupe.enabledKey) private var magnifier = true
    @AppStorage(PageLoupe.zoomKey) private var magnifierZoom = 2.5

    @AppStorage(AppModel.nextVolumesKey) private var nextVolumes = 1
    @AppStorage(AppModel.removeFinishedKey) private var removeFinished = false

    var body: some View {
        @Bindable var policy = model.coverPolicy
        NavigationStack {
            ThemedForm {
                Section {
                    NavigationLink {
                        ThemeSettingsView()
                    } label: {
                        LabeledContent("Theme", value: ThemeStore.shared.choice.summary)
                    }
                    .accessibilityIdentifier("settings-theme")
                } header: {
                    Text("Appearance")
                }

                Section {
                    Toggle("Make Covers for Books in iCloud", isOn: $policy.makeCoversForCloudBooks)
                        .accessibilityIdentifier("settings-cloud-covers")
                    Toggle("Use Wi-Fi Only", isOn: $policy.wifiOnly)
                        .disabled(!policy.makeCoversForCloudBooks)
                    LabeledContent("Status") {
                        Text(policy.pauseReason ?? "Running")
                            .foregroundStyle(policy.pauseReason == nil ? Color.inkSecondary : Color.orange)
                    }
                } header: {
                    Text("Covers")
                } footer: {
                    Text("To make a cover for a book that is only in iCloud, Comic Reader downloads it once, saves the cover to iCloud Drive for your other devices, and removes the download again. It fetches one book at a time and pauses in Low Data Mode, in Low Power Mode and when the battery is low.")
                }

                Section {
                    Picker("Cover Shape", selection: $coverShape) {
                        ForEach(CoverShape.allCases) { Text($0.title).tag($0) }
                    }
                    .accessibilityIdentifier("settings-cover-shape")
                    Toggle("Rounded Corners", isOn: $roundedCorners)
                        .accessibilityIdentifier("settings-rounded-corners")
                    LabeledContent("Cover Shadow") {
                        HStack(spacing: 12) {
                            Slider(value: $coverShadow, in: 0...1, step: 0.05)
                                .frame(maxWidth: 260)
                                .accessibilityIdentifier("settings-cover-shadow")
                            Text(coverShadow < 0.001 ? "Off" : "\(Int((coverShadow * 100).rounded()))%")
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                                .frame(width: 44, alignment: .trailing)
                        }
                    }
                    Picker("Shadow Direction", selection: $shadowDirection) {
                        ForEach(CoverShadowDirection.allCases) { Text($0.title).tag($0) }
                    }
                    .disabled(coverShadow < 0.001)
                    .accessibilityIdentifier("settings-shadow-direction")
                } header: {
                    Text("Library Appearance")
                } footer: {
                    Text("Covers are trimmed to this shape in the library. Manga B6 is a little wider than Comic 2:3 and fits most manga and digital comics better.")
                }

                Section {
                    NavigationLink("Book Defaults") { ReaderDefaultsView() }
                        .accessibilityIdentifier("settings-book-defaults")
                    // For every book alike, so here rather than among the Book Defaults (#93).
                    Toggle("Show Cover First", isOn: $showCoverIntro)
                        .accessibilityIdentifier("settings-show-cover-first")
                    // The cover grows into the reader and goes back to its place (#127).
                    Toggle("Open from the Shelf", isOn: $openFromShelf)
                        .accessibilityIdentifier("settings-open-from-shelf")
                    // A soft paper sound and a tap on each turn (#128).
                    Toggle("Page Turn Sound", isOn: $pageTurnSound)
                        .accessibilityIdentifier("settings-page-sound")
                        .onChange(of: pageTurnSound) { _, on in if on { PageTurnFeedback.shared.playSound() } }
                    if PageTurnFeedback.supportsHaptics {
                        Toggle("Page Turn Haptics", isOn: $pageTurnHaptic)
                    }
                    // Touch and hold a page for a loupe (#166).
                    Toggle("Magnifier", isOn: $magnifier)
                        .accessibilityIdentifier("settings-magnifier")
                    if magnifier {
                        Picker("Magnifier Zoom", selection: $magnifierZoom) {
                            ForEach(PageLoupe.zoomChoices, id: \.self) { zoom in
                                Text(zoom.formatted(.number.precision(.fractionLength(0...1))) + "×").tag(zoom)
                            }
                        }
                    }
                } header: {
                    Text("Reading")
                } footer: {
                    Text("Book Defaults are how books open until you change a setting while reading one. Show Cover First shows the cover when a book opens: for a moment if you've read it before, or until you turn to the first page. Open from the Shelf lifts a book's cover out of the library as it opens, and puts it back as it closes. Page Turn Sound follows the silent switch and volume. With Magnifier on, touch and hold a page to see it larger under your finger.")
                }

                syncSection

                Section("Library") {
                    // Several libraries (#148): add, switch, rename and remove.
                    NavigationLink {
                        LibrariesView()
                    } label: {
                        LabeledContent("Libraries", value: model.libraryName)
                    }
                    .accessibilityIdentifier("settings-libraries")
                    LabeledContent("Books", value: "\(model.books.filter { !$0.isMissing }.count)")
                    // How series, numbers and authors are read from file names (#77).
                    NavigationLink("File Names") { FileNamesView() }
                        .accessibilityIdentifier("settings-file-names")
                    // Sources for Look Up Online (#173).
                    NavigationLink("Online Lookup") { LookupSettingsView() }
                        .accessibilityIdentifier("settings-online-lookup")
                }

                // Next volumes (#168).
                Section {
                    Picker("Keep Next Volumes Ready", selection: $nextVolumes) {
                        Text("Off").tag(0)
                        Text("Next Volume").tag(1)
                        Text("Next 2 Volumes").tag(2)
                    }
                    .accessibilityIdentifier("settings-next-volumes")
                    Toggle("Remove Finished Volumes", isOn: $removeFinished)
                        .accessibilityIdentifier("settings-remove-finished")
                } header: {
                    Text("Downloads")
                } footer: {
                    Text("While you read a book from iCloud Drive or a server, the next volumes of its series download in the background. Remove Finished Volumes takes Read volumes of that series off this \(DeviceKind.name) as soon as you close a finished one or open the next; they stay in iCloud or on the server.")
                }

                // Backups (#167) and the settings file (#169).
                Section {
                    NavigationLink {
                        BackupView()
                    } label: {
                        LabeledContent("Backups", value: model.backups.working ?? "")
                    }
                    .accessibilityIdentifier("settings-backups")
                } footer: {
                    Text("Back up and restore your tags, marks, book data, lists and settings, and export or import your settings as a file.")
                }

                DiagnosticsSection()

                Section("About") {
                    // With the build number, which crash reports name (Settings › Diagnostics).
                    LabeledContent("Version", value: CrashReports.buildDescription)
                }
            }
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
    }

    /// iCloud Sync (#139): whether it is on, what is still moving, and Sync Now.
    @ViewBuilder private var syncSection: some View {
        let sync = model.cloudSync
        Section {
            LabeledContent("Status") {
                switch sync.status {
                case .off: Text("Off")
                case .starting: Text("Checking…")
                case .syncing: Text("Syncing")
                case .upToDate: Text("Up to Date")
                }
            }
            .accessibilityIdentifier("settings-sync-status")
            if sync.isOn {
                if sync.uploading > 0 {
                    LabeledContent("Uploading", value: "\(sync.uploading) \(sync.uploading == 1 ? "file" : "files")")
                }
                if sync.downloading > 0 {
                    LabeledContent("Downloading", value: "\(sync.downloading) \(sync.downloading == 1 ? "file" : "files")")
                }
                if let received = sync.lastReceived {
                    LabeledContent("Last Change Received") {
                        Text(received, format: .relative(presentation: .named))
                    }
                }
                if let error = sync.lastError {
                    Text(error)
                        .font(.footnote)
                        .foregroundStyle(.orange)
                }
                Button("Sync Now") { model.syncNow() }
                    .accessibilityIdentifier("settings-sync-now")
            }
        } header: {
            Text("iCloud Sync")
        } footer: {
            if let reason = sync.offReason {
                Text(reason)
            } else {
                Text("Reading progress, Read and Favorite marks, tags, ratings, lists, covers and your Book Defaults, file-name rules and library appearance are kept in iCloud Drive › Comic Reader and shared with your other devices.")
            }
        }
    }
}
