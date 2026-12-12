import SwiftUI
import UIKit

/// Upload over Wi-Fi (#152): runs the upload server while this screen is open and shows the
/// address to type into a computer's browser. Books go into the open library.
struct WiFiUploadView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var scenePhase
    @State private var server: UploadServer?
    @State private var state: UploadServer.State = .starting
    @State private var received: [String] = []
    @State private var addresses: [String] = []

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    switch state {
                    case .starting:
                        HStack { ProgressView(); Text("Starting…").foregroundStyle(.secondary) }
                    case .running(let port):
                        if addresses.isEmpty {
                            Text("Connect this \(DeviceKind.isPhone ? "iPhone" : "iPad") to Wi-Fi to upload from a computer.")
                                .foregroundStyle(.secondary)
                        }
                        ForEach(addresses, id: \.self) { address in
                            let url = port == 80 ? "http://\(address)" : "http://\(address):\(port)"
                            Text(url)
                                .font(.title2.monospaced().weight(.semibold))
                                .textSelection(.enabled)
                                .accessibilityIdentifier("wifi-upload-address")
                        }
                    case .failed(let message):
                        Text("Could not start: \(message)").foregroundStyle(.red)
                    }
                } header: {
                    Text("Open in a Browser")
                } footer: {
                    Text("On a computer on the same Wi-Fi, type this address into a browser and drop books onto the page. They go into \(model.libraryName). Keep this screen open until they finish; the screen stays on meanwhile.")
                }

                if !received.isEmpty {
                    Section("Received") {
                        ForEach(received.reversed(), id: \.self) { path in
                            Label(path, systemImage: "checkmark.circle")
                        }
                    }
                }
            }
            .navigationTitle("Upload over Wi-Fi")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
        .onAppear(perform: start)
        .onDisappear(perform: stop)
        .onChange(of: scenePhase) { _, phase in
            // Only while the app is in front.
            if phase == .active { start() } else if phase == .background { stop() }
        }
    }

    private func start() {
        guard server == nil, let root = model.libraryURL else { return }
        guard model.currentLibrary?.source.isWritable != false else {
            state = .failed("“\(model.libraryName)” is read from a server. Open a library on this device or a Files folder to upload into it.")
            return
        }
        addresses = UploadServer.localAddresses()
        UIApplication.shared.isIdleTimerDisabled = true
        let server = UploadServer(root: root) { newState in
            Task { @MainActor in
                state = newState
                addresses = UploadServer.localAddresses()
            }
        } onReceived: { path in
            Task { @MainActor in
                received.append(path)
                model.rescanSoon(delay: .seconds(1))
            }
        }
        self.server = server
        server.start()
    }

    private func stop() {
        server?.stop()
        server = nil
        state = .starting
        UIApplication.shared.isIdleTimerDisabled = false
    }
}
