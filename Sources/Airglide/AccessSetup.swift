import AppKit
import SwiftUI

struct AccessSetup: View {
    static let completedKey = "finishedAccessSetup"
    static let automaticKey = "automaticDesktopActions"

    static func needsSetup(defaults: UserDefaults = .standard) -> Bool {
        !defaults.bool(forKey: completedKey)
    }

    let close: () -> Void
    @AppStorage(AccessSetup.automaticKey) private var automatic = false
    @StateObject private var coordinator = PermissionsCoordinator()
    @State private var showWalkthrough = false

    init(close: @escaping () -> Void) {
        self.close = close
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            header
            readinessBanner
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    sectionHeader("Desktop visibility and control",
                                  subtitle: "Granted separately in macOS Privacy & Security.")
                    permissionRow(.screenRecording)
                    permissionRow(.accessibility)
                    Divider()
                    sectionHeader("Voice input (optional)",
                                  subtitle: "Skip voice to use typed prompts immediately.")
                    permissionRow(.microphone)
                    permissionRow(.speechRecognition)
                }
                .disabled(coordinator.setupAll)
            }
            .frame(maxHeight: 330)

            if coordinator.setupAll && coordinator.waitingForSettings {
                HStack(spacing: 10) {
                    Text("Enable Airglide in System Settings, then return here.")
                        .font(.callout)
                    Spacer()
                    Button("Reveal App") { coordinator.revealAppInFinder() }
                    Button("Next") { coordinator.advanceFromSettingsWait() }
                }
                .padding(10)
                .background(.quaternary.opacity(0.6), in: RoundedRectangle(cornerRadius: 8))
            }

            if !coordinator.statusMessage.isEmpty {
                Text(coordinator.statusMessage)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            if coordinator.snapshot.needsRelaunchHint {
                HStack(spacing: 10) {
                    Image(systemName: "arrow.clockwise.circle")
                        .foregroundStyle(.orange)
                    Text("Screen Recording changes on macOS may require relaunching Airglide to take effect.")
                        .font(.callout)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Button("Relaunch") { coordinator.relaunchApp() }
                }
                .padding(10)
                .background(Color.orange.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
            }

            Divider()
            VStack(alignment: .leading, spacing: 5) {
                Toggle("Run desktop actions without asking each time", isOn: $automatic)
                Text("Applies to every model with desktop actions enabled. It can open apps, click, scroll and type in your active window. Use Stop to cancel.")
                    .foregroundStyle(.secondary).font(.callout).fixedSize(horizontal: false, vertical: true)
            }

            DisclosureGroup("Quick walkthrough & shortcuts", isExpanded: $showWalkthrough) {
                VStack(alignment: .leading, spacing: 6) {
                    Text("• Press ⌥⌘G from any app to show or fold the compact mark; press ⌘D to toggle the mic.")
                    Text("• Start with a typed prompt (for example, \"Open TextEdit\" or \"Design a prop plane\"), switch to voice for follow-ups, or use Stop anytime.")
                    Text("• Choose \"Play Offline Preview\" in the menu bar to watch the silent visual walkthrough without an API key or microphone.")
                }
                .font(.callout)
                .foregroundStyle(.secondary)
                .padding(.top, 4)
            }

            Divider()
            HStack {
                Text("Revisit from Airglide → Permissions.").foregroundStyle(.secondary)
                Spacer()
                Button("Refresh") { coordinator.refresh() }
                if !coordinator.snapshot.allGranted {
                    Button("Skip for now") { finish() }
                }
                Button("Continue") { finish() }
                    .keyboardShortcut(.defaultAction)
                    .controlSize(.large)
            }
        }
        .padding(24)
        .frame(width: 640)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            coordinator.refresh()
        }
        .onDisappear {
            coordinator.cancelSetupAll()
        }
    }

    private var header: some View {
        HStack(spacing: 14) {
            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .frame(width: 56, height: 56)
            VStack(alignment: .leading, spacing: 4) {
                Text("Set up Airglide").font(.title.bold())
                Text("Grant only what you need now, or skip and continue with typed commands.")
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if !coordinator.setupAll && !coordinator.snapshot.allGranted {
                Button("Set up all") { coordinator.startSetupAll() }
                    .buttonStyle(.borderedProminent)
            } else if coordinator.setupAll {
                Button("Stop setup") { coordinator.cancelSetupAll() }
            }
        }
    }

    private var readinessBanner: some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: coordinator.snapshot.allGranted ? "checkmark.shield.fill" : "info.circle")
                .foregroundStyle(coordinator.snapshot.allGranted ? Color.green : Color.accentColor)
                .padding(.top, 2)
            Text(coordinator.snapshot.readinessSummary)
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
        }
        .padding(10)
        .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 8))
    }

    private func sectionHeader(_ title: String, subtitle: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(.subheadline.weight(.semibold))
            Text(subtitle).font(.caption).foregroundStyle(.secondary)
        }
    }

    private func permissionRow(_ kind: PermissionKind) -> some View {
        let status = coordinator.snapshot.status(for: kind)
        return VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 14) {
                Image(systemName: kind.icon).font(.title2).frame(width: 30)
                VStack(alignment: .leading, spacing: 3) {
                    Text(kind.title).font(.headline)
                    Text(kind.detail)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
                switch status.grant {
                case .granted:
                    Label("Enabled", systemImage: "checkmark.circle.fill")
                        .foregroundStyle(.green)
                case .notDetermined:
                    Button("Enable") {
                        Task { await coordinator.request(kind) }
                    }
                    .accessibilityLabel("Enable \(kind.title)")
                case .needsSettings, .denied:
                    HStack(spacing: 6) {
                        if status.canRevealApp {
                            Button("Reveal App") { coordinator.revealAppInFinder() }
                                .help("Show Airglide.app in Finder to drag into System Settings")
                        }
                        Button("Open Settings") { coordinator.openSettings(for: kind) }
                    }
                case .restricted:
                    Label("Restricted", systemImage: "lock.fill")
                        .foregroundStyle(.secondary)
                }
            }
            if let hint = status.recoveryHint {
                Text(hint)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .padding(.leading, 44)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func finish() {
        coordinator.cancelSetupAll()
        UserDefaults.standard.set(true, forKey: Self.completedKey)
        close()
    }
}
