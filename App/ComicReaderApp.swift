import SwiftUI

@main
struct ComicReaderApp: App {
    @State private var model: AppModel
    @Environment(\.scenePhase) private var scenePhase
    @State private var wasInBackground = false

    init() {
        // First, so the activity log covers everything after it and the last session's end is
        // looked at before anything else can go wrong.
        CrashReports.shared.start()
        _model = State(initialValue: AppModel())
        ThemeStore.configureAppearance()
    }

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(model)
                // The theme's text and accent, and black-and-white switches instead of green (#55).
                .appStyle()
                // The theme goes on the window, so sheets, alerts and menus have it too.
                // After this update: changing the window's traits while SwiftUI is building the
                // views makes it build them again at once, and again, until the stack runs out.
                .onAppear { DispatchQueue.main.async { ThemeStore.shared.apply() } }
                .task { await model.start() }
                .onChange(of: scenePhase, initial: true) { _, phase in
                    CrashReports.shared.phaseChanged(to: "\(phase)")
                }
                .onChange(of: scenePhase) { _, phase in
                    model.setSyncActive(phase != .background)
                    if phase == .active {
                        // A new window (Split View, a second scene) takes the theme too.
                        ThemeStore.shared.apply()
                        // Only after the app was really away (it comes back through inactive).
                        // Pulling down Control Center or the notifications, or a system alert,
                        // makes it inactive for a moment, and a rescan reads the whole library
                        // folder and its records.
                        if wasInBackground { model.rescanSoon() }
                        wasInBackground = false
                    } else {
                        if phase == .background { wasInBackground = true }
                        LibraryPosition.flush()
                        // The page on disk before iOS can end the app (#66).
                        model.flushProgress()
                    }
                }
        }
    }
}
