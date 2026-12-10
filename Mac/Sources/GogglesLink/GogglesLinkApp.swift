import SwiftUI
import Foundation
import Combine
import CoreGraphics
import CryptoKit
import Darwin

/// Edition designation (owner, Dec 3, 2026): this build is a
/// Preview edition — "since this is a beta build lets use the
/// term preview instead" — versioned 0.9, and it says so
/// everywhere a person sees the version: the window header, the
/// footer, the About window, Copy diagnostics, and the session log
/// header. (It was called Beta earlier the same day; Preview is
/// the name that ships.) Because a Preview build sits below the
/// release channel's version, the launch update check is skipped
/// for Preview builds — see checkForUpdate().
let dayLinkEdition = "Preview"
var dayLinkDisplayVersion: String {
    "\(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?") \(dayLinkEdition)"
}

// Beta cutoff (owner, Dec 5, 2026): while DayLink is in beta, these
// builds stop working on January 1, 2027 and point the user at the
// website for the current version.
let dayLinkBetaEnd: Date = Calendar.current.date(from: DateComponents(year: 2027, month: 1, day: 1))!
// The cutoff belongs to the Preview edition only (portability
// audit, Dec 8, 2026): a build of any other edition made from
// this source must not stop working on January 1, 2027.
var dayLinkBetaExpired: Bool { dayLinkEdition == "Preview" && Date() >= dayLinkBetaEnd }

// Quiet usage analytics (owner, Dec 5, 2026): a fire-and-forget GA4
// Measurement Protocol ping on launch and on stream start, into the
// same property as the website, so Mac and Windows use shows up
// side by side. The API secret is provisioned at build time; while
// it is empty the ping is inert. No personal data — a random
// per-install id, platform, version, edition.
let gaMeasurementID = "G-WCRHWPP6Y3"
let gaApiSecret = ""

@main
struct GogglesLinkApp: App {
    @NSApplicationDelegateAdaptor(DayLinkAppDelegate.self) private var appDelegate
    @StateObject private var mgr = GogglesManager()
    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(mgr)
                // Width floor only: the window is content-sized
                // (below), and 720 is the width every state is
                // designed at.
                .frame(minWidth: 720)
        }
        // The window is not resizable (owner's call, Dec 8, 2026):
        // its size is the content's exact size — the size at which
        // every element shows with its full padding, as in his
        // reference screenshot — and the framework keeps it there
        // as the state changes. This replaces the hand-rolled fit
        // machinery (probes, gate, drag floor) whose frame
        // arithmetic landed a titlebar short and clipped the
        // header and the footer in the exact-fit states.
        .windowResizability(.contentSize)
        .defaultSize(width: 720, height: 704)
    }
}

/// Quit-time cleanup: if the app is closed mid-stream, the stream process
/// stops with the app instead of being left running behind our back.
final class DayLinkAppDelegate: NSObject, NSApplicationDelegate {
    func applicationWillTerminate(_ notification: Notification) {
        GogglesManager.active?.shutdownForQuit()
    }

    /// Closing the window quits the app (owner report, Dec 3, 2026:
    /// closing the window left DayLink alive in the Dock, helpers and
    /// all). DayLink is a single-window app; there is no windowless
    /// mode worth staying alive for.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
}

// MARK: - Design tokens (GUI redesign, SPEC.md §2)
//
// The main window's colors, from the getdaylink.com stylesheets
// (site.css :root; buy.css, home.css) — the spec's source of
// truth. Exactly two accent families: the logo's yellow and the
// logo's blue. The two status colors are the site's own
// --good/--bad, functional signals only. The one NEW value is
// dlSurfaceDisabled: the site is a light theme and has no dark
// neutrals, so the disabled fill is defined here and flagged in
// the spec (§2.4). Derivations are a site color at a stated
// opacity — no new hues.
let dlGold = Color(red: 0.910, green: 0.639, blue: 0.239)         // #E8A33D
let dlGoldDeep = Color(red: 0.820, green: 0.561, blue: 0.141)     // #D18F24
let dlGoldTint = Color(red: 0.984, green: 0.941, blue: 0.863)     // #FBF0DC
let dlBlue = Color(red: 0.173, green: 0.373, blue: 0.639)         // #2C5FA3
let dlNavy = Color(red: 0.000, green: 0.204, blue: 0.361)         // #00345C
let dlNavySoft = Color(red: 0.863, green: 0.910, blue: 0.949)     // #DCE8F2
let dlNavyLabel = Color(red: 0.725, green: 0.812, blue: 0.894)    // #B9CFE4
let dlGood = Color(red: 0.118, green: 0.490, blue: 0.275)         // #1E7D46
let dlBad = Color(red: 0.702, green: 0.220, blue: 0.180)          // #B3382E
let dlConsoleWell = Color(red: 0.043, green: 0.082, blue: 0.149)  // #0B1526
let dlSurfaceDisabled = Color(red: 0.047, green: 0.047, blue: 0.055) // #0C0C0E (NEW)
let dlHairline = dlNavySoft.opacity(0.14)
let dlTextSecondary = dlNavyLabel.opacity(0.70)
let dlTextFaint = dlNavyLabel.opacity(0.45)
let dlMicroLabel = dlNavyLabel.opacity(0.55)

enum LinkStatus: String {
    case disconnected = "Disconnected"
    case connecting = "Connecting"
    case needReplug = "Replug USB"
    case starting = "Starting stream"
    case streaming = "Streaming"
    case rebooting = "Rebooting"
    case error = "Needs attention"

    // Status dot colors (SPEC.md §2.5): the site's own good/bad
    // for the two terminal signals, brand gold for every
    // in-progress state (replacing the system orange — gold is
    // the brand's progress color and already carries the setup
    // bar), and the faint text token when idle.
    var color: Color {
        switch self {
        case .streaming: return dlGood
        case .connecting, .needReplug, .starting, .rebooting: return dlGold
        case .error: return dlBad
        case .disconnected: return dlTextFaint
        }
    }
}

// MARK: - Session log file

/// Troubleshooting log on disk, kept to support best practice: one file per
/// app session in ~/Library/Logs/DayLink (the standard macOS log home),
/// lines written as they happen so a crash loses nothing, every line
/// timestamped, a context header at the top, and the folder pruned to the
/// newest 20 sessions so it never grows without bound. When something goes
/// wrong, the whole story is in one file the user can send over.
final class SessionLogFile {
    let fileURL: URL
    let folderURL: URL
    /// Short ID for this app session (§12): quoted in the log header and
    /// in exported diagnostics, so a support exchange can name exactly
    /// which session a file belongs to. Streaming sessions are numbered
    /// separately (the Connect generation).
    let sessionID = String(UUID().uuidString.prefix(8)).lowercased()
    private var handle: FileHandle?
    var isWritable: Bool { handle != nil }
    private(set) var writeFailed = false
    private let queue = DispatchQueue(label: "org.brockbrown.daylink.logfile")
    private let stamp: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return f
    }()

    init() {
        let fm = FileManager.default
        let library = fm.urls(for: .libraryDirectory, in: .userDomainMask)[0]
        folderURL = library.appendingPathComponent("Logs/DayLink", isDirectory: true)
        try? fm.createDirectory(at: folderURL, withIntermediateDirectories: true)
        let nameFmt = DateFormatter()
        nameFmt.locale = Locale(identifier: "en_US_POSIX")
        nameFmt.dateFormat = "yyyy-MM-dd-HHmmss"
        fileURL = folderURL.appendingPathComponent("DayLink-\(nameFmt.string(from: Date())).log")
        _ = fm.createFile(atPath: fileURL.path, contents: nil)
        handle = try? FileHandle(forWritingTo: fileURL)
        writeRaw("DayLink session log")
        writeRaw("Session ID: \(sessionID)")
        writeRaw("Started: \(stamp.string(from: Date()))")
        let info = Bundle.main.infoDictionary
        writeRaw("App: DayLink \(dayLinkDisplayVersion) (\(info?["CFBundleVersion"] as? String ?? "?"))")
        writeRaw("Streaming core: DayLink StreamCore")
        if ProcessInfo.processInfo.arguments.contains("-virtualGoggles") {
            // Virtual Goggles sessions are labeled in the header
            // itself, so a virtual log can never be filed as a
            // hardware verification (VIRTUAL-GOGGLES-SPEC.md).
            writeRaw("Mode: virtual")
        }
        writeRaw("macOS: \(ProcessInfo.processInfo.operatingSystemVersionString)")
        var uts = utsname()
        uname(&uts)
        let machine = Mirror(reflecting: uts.machine).children.reduce("") { acc, child in
            guard let v = child.value as? Int8, v != 0 else { return acc }
            return acc + String(UnicodeScalar(UInt8(v)))
        }
        writeRaw("Machine: \(machine)")
        writeRaw("---")
        prune()
    }

    /// Writes one stamped line and returns the stamp it used, so
    /// the console can render its time-of-day prefix from the
    /// very timestamp that landed in the file (SPEC.md §5). The
    /// file format itself is unchanged.
    @discardableResult
    func write(_ line: String) -> String {
        let s = stamp.string(from: Date())
        writeRaw("[\(s)] \(line)")
        return s
    }

    private func writeRaw(_ line: String) {
        queue.async { [weak self] in
            guard let self, let data = (line + "\n").data(using: .utf8) else { return }
            // A logging failure must not pass silently (§12): flag it
            // once and note it on stderr, where a developer run sees it.
            do {
                try self.handle?.write(contentsOf: data)
                try self.handle?.synchronize()
            } catch {
                if !self.writeFailed {
                    self.writeFailed = true
                    FileHandle.standardError.write("DayLink: session log write failed: \(error.localizedDescription)\n".data(using: .utf8)!)
                }
            }
        }
    }

    private func prune() {
        let fm = FileManager.default
        func modDate(_ u: URL) -> Date {
            (try? u.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
        }
        guard let items = try? fm.contentsOfDirectory(at: folderURL, includingPropertiesForKeys: [.contentModificationDateKey]) else { return }
        let logs = items.filter { $0.pathExtension == "log" }.sorted { modDate($0) > modDate($1) }
        for old in logs.dropFirst(20) { try? fm.removeItem(at: old) }
    }
}

final class GogglesManager: ObservableObject {
    @Published var status: LinkStatus = .disconnected
    @Published var detail = "Goggles not connected. Plug in, power on, tap Connect."
    // Connect setup presentation (Dec 8, 2026): while a Connect is in
    // its setup phases, the status card shows the logo and a progress
    // bar stepped by the real phases (setupPhase below), because the
    // pause at Connect cannot be covered in the goggles — the bridge
    // can only display through the display service the install itself
    // installs, so nothing shows there until setup is done (owner
    // field report, Dec 8, 2026: the logo was never seen during the
    // install, worn or not). setStatus clears inConnectSetup on any
    // terminal status, so switches and reconnects never show it.
    @Published var connectProgress = 0.0
    @Published var connectPhase = ""
    @Published var inConnectSetup = false

    private func setupPhase(_ text: String, _ progress: Double) {
        onMain {
            self.inConnectSetup = true
            self.connectPhase = text
            self.connectProgress = max(self.connectProgress, progress)
        }
    }

    // MARK: - Setup disconnect watch (Dec 8, 2026)
    //
    // The owner's field report: shut the goggles off or unplug
    // them mid-setup and the loading screen never noticed — a
    // setup step waited on a device that was no longer there and
    // the card sat until the app was quit. The connect flow's
    // steps each have their own timeouts and checks, but nothing
    // watched presence across the whole setup. This watchdog
    // does: while a connect attempt is in setup, it polls adb
    // every 2 seconds once the goggles have been confirmed
    // present for this attempt. Six seconds of continuous
    // absence declares the disconnect (long enough to ride out
    // the goggles' own USB blink while the mods start); a
    // 120-second cap from confirmation backstops a wedged step.
    // Declaring cancels the attempt cooperatively, stops any
    // stream that already launched, lands the app in its normal
    // disconnected state, and raises the interrupted-setup
    // notice. While the notice is up, a replug watch flips it to
    // "your goggles are back" when they reappear — setup itself
    // never auto-resumes; it finishes on the owner's Connect tap
    // (his call, Dec 8, 2026: an install must not restart while
    // he is still reseating the cable).
    @Published var setupInterrupted = false
    @Published var gogglesBack = false
    private let setupWatchQueue = DispatchQueue(label: "daylink.setupwatch")
    private var setupWatchGen = 0
    private var replugGen = 0
    private var setupClockStart: Date?
    private var setupPresenceConfirmed = false
    // Synchronous declaration flag (QA, Dec 8, 2026): the
    // @Published mirror lands on the main queue a beat after a
    // declaration, and the connect flow's bails, the stream
    // termination handler, and the auto-reconnect checks must
    // see the declaration at the moment it happens, from
    // whatever queue they are on. This flag is that record; the
    // published var is only the notice's display state.
    private var setupInterruptedDeclared = false
    // True while the flow runs toolya natartos start and its
    // confirmation poll (QA, Dec 8, 2026): that window has its
    // own 15-second drop tolerance and its own deviceGone path,
    // so the watchdog's 6-second absence count pauses there.
    private var inModsInstall = false

    private func armSetupWatchdog() {
        setupClockStart = Date()
        setupPresenceConfirmed = false
        setupWatchGen += 1
        let gen = setupWatchGen
        setupWatchQueue.async { [weak self] in
            guard let self else { return }
            var absentPolls = 0
            while self.setupWatchGen == gen {
                Thread.sleep(forTimeInterval: 2)
                if self.setupWatchGen != gen || !self.inConnectSetup { return }
                // Before this attempt has confirmed the goggles,
                // absence is the flow's own business (its waiting
                // states cover the user); the watchdog only judges
                // a setup that was underway with a known device.
                guard self.setupPresenceConfirmed, !self.serial.isEmpty else { continue }
                // A user Stop or cancel ends the attempt on its
                // own terms; the watchdog never overrules it.
                if self.connectCancelled || self.userInitiatedStop { return }
                let present = self.findSerial(timeout: 5) == self.serial
                // The poll can block for seconds (QA, Dec 8,
                // 2026): everything it was judging may have
                // changed while it ran — a promotion, a Stop, a
                // newer attempt — so revalidate before acting.
                if self.setupWatchGen != gen || !self.inConnectSetup
                    || self.connectCancelled || self.userInitiatedStop { return }
                if present {
                    absentPolls = 0
                } else if !self.inModsInstall {
                    // The mods install window is exempt: it has
                    // its own 15-second drop tolerance and its
                    // own deviceGone path, which raises this same
                    // notice when it gives up.
                    absentPolls += 1
                    if absentPolls >= 3 {
                        self.declareSetupInterrupted(deviceGone: true, gen: gen)
                        return
                    }
                }
                // The flat cap is exempt during the mods install
                // window for the same reason the absence count is
                // (audit, Dec 9, 2026): the designed worst case
                // inside that window is ~110 s of legitimate work,
                // and a declaration there would kill toolya while
                // it is modifying the goggles. The window has its
                // own tolerances and its own deviceGone path; the
                // cap judges everything outside it, including a
                // setup still dragging once the window has closed.
                if !self.inModsInstall,
                   let start = self.setupClockStart,
                   Date().timeIntervalSince(start) > 120 {
                    let gone = self.findSerial(timeout: 5) != self.serial
                    if self.setupWatchGen != gen || !self.inConnectSetup { return }
                    self.declareSetupInterrupted(deviceGone: gone, gen: gen)
                    return
                }
            }
        }
    }

    // End the watchdog without a declaration (QA, Dec 8, 2026):
    // a stream that ended, a user Stop, a virtual session, and
    // app quit all disarm it, so no stale loop can judge a later
    // session.
    private func disarmSetupWatchdog() {
        setupWatchGen += 1
        replugGen += 1
        setupPresenceConfirmed = false
        setupClockStart = nil
    }

    private func declareSetupInterrupted(deviceGone: Bool, gen: Int) {
        // Generation-guarded, synchronous flags first (QA, Dec 8,
        // 2026): a declaration that lost the race to a promotion,
        // a Stop, or a newer attempt does nothing at all.
        guard gen == setupWatchGen, !setupInterruptedDeclared else { return }
        setupInterruptedDeclared = true
        // The owner's rule for this state is "wait for the tap":
        // nothing may auto-reconnect out of an interrupted setup.
        suppressAutoReconnect = true
        connectCancelled = true
        onMain {
            self.setupInterrupted = true
            self.gogglesBack = false
        }
        // Stop the attempt's real work, not just its flags: an
        // in-flight tool call ends now (the flow then reaches its
        // guarded bail immediately), and a launched stream is
        // interrupted.
        terminateActiveRunProcesses()
        if let p = activeStreamProcess, p.isRunning { p.interrupt() }
        setStatus(.disconnected, deviceGone
            ? "The goggles disconnected during setup."
            : "Setup stalled — tap Connect to try again.")
        sayError(deviceGone
            ? "The goggles disappeared during setup (powered off or unplugged). The attempt was stopped cleanly; nothing was left half-running."
            : "Setup ran past 120 seconds without finishing, so the attempt was stopped. The goggles are still connected — tap Connect to try again.")
        startReplugWatch()
    }

    // The flow's own mods-start drop path raises the same notice
    // (QA, Dec 8, 2026): it has already ended the attempt with
    // its error status, so this only presents the notice and
    // starts the replug watch — the wording and the
    // tap-to-finish behavior are identical whichever path
    // caught the disconnect.
    private func noteSetupInterrupted() {
        guard !setupInterruptedDeclared else { return }
        setupInterruptedDeclared = true
        suppressAutoReconnect = true
        onMain {
            self.setupInterrupted = true
            self.gogglesBack = false
        }
        startReplugWatch()
    }

    private func startReplugWatch() {
        replugGen += 1
        let gen = replugGen
        setupWatchQueue.async { [weak self] in
            guard let self else { return }
            var wasPresent = false
            while self.replugGen == gen {
                Thread.sleep(forTimeInterval: 2)
                if self.replugGen != gen || !self.setupInterrupted { return }
                let present = self.findSerial(timeout: 5) != nil
                // Revalidate after the blocking poll (QA, Dec 8,
                // 2026): a dismissal or a new attempt during the
                // poll retires this loop before it can flip the
                // new state's wording.
                if self.replugGen != gen || !self.setupInterrupted { return }
                if present && !wasPresent {
                    self.say("The goggles are back on USB. Setup will finish on the next Connect.")
                }
                wasPresent = present
                // The notice mirrors presence continuously: if
                // the goggles leave again, "Your goggles are
                // back" goes away with them.
                self.onMain {
                    if self.replugGen == gen, self.setupInterrupted {
                        self.gogglesBack = present
                    }
                }
            }
        }
    }

    func dismissSetupInterrupted() {
        setupInterruptedDeclared = false
        replugGen += 1
        onMain {
            self.setupInterrupted = false
            self.gogglesBack = false
        }
    }
    @Published var serial = ""
    @Published var fps = "-"
    @Published var rtt = "-"
    @Published var decode = "-"
    @Published var queueDrop = "-"
    @Published var fbWarning = false
    // The source always starts on full screen at launch (owner,
    // Dec 8, 2026); an app-window pick is per-session, never restored.
    @Published var appMode = false // false = full screen, true = one app window
    // The app pick starts EMPTY (owner, Dec 9, 2026): no app is
    // ever presented as picked until the user picks one. A name
    // remembered from a past session is restored at launch but
    // validated against the running apps (refreshDetectedApps)
    // and cleared — here and in storage — when its app is not
    // running, so the App Window tile falls back to "Choose
    // window" instead of naming an app that is not there. An
    // empty name removes the stored value, so the pick and its
    // storage can never disagree.
    @Published var appName = "" {
        didSet {
            if appName.isEmpty { UserDefaults.standard.removeObject(forKey: "dl.appName") }
            else { UserDefaults.standard.set(appName, forKey: "dl.appName") }
        }
    }
    @Published var frameRate = 100 { didSet { UserDefaults.standard.set(frameRate, forKey: "dl.frameRate") } } // 60, 100 or 120; bitrate follows automatically
    private var restoredFrameRate = false // a saved pick outranks the display-rate default in prepareOnLaunch
    @Published var firmware = "" // detected from the toolya handshake during Connect

    // DL-003: the firmware compatibility policy. Only firmware tested
    // end to end is supported: 01.00.1600 (the owner's goggles, and the
    // version the upstream Eyepiece mod records as tested). Everything
    // else is unsupported; a version that could not be identified is
    // unknown, and unknown is treated as not cleared to modify.
    static let supportedFirmware = DayLinkCore.supportedFirmware
    enum FirmwareVerdict { case supported, unsupported, unknown }
    var firmwareVerdict: FirmwareVerdict {
        switch DayLinkCore.firmwareVerdict(for: firmware) {
        case .supported: return .supported
        case .unsupported: return .unsupported
        case .unknown: return .unknown
        }
    }
    @Published var detectedSims: [String] = []
    @Published var runningApps: [String] = []
    @Published var screenRecordingGranted = false
    private var grantWatchTimer: Timer? = nil // polls once a second for the Screen Recording grant while it is missing
    private var beganUngranted = false // this run started without the grant; a mid-run grant then earns one clean restart
    @Published var displayHz = 0 // main display refresh rate; 0 = macOS did not report one
    @Published var uniqueFps = "-" // new frames per second from the encoder (the rest are repeats)
    @Published var updateAvailableVersion: String? = nil // set by the launch update check when the site offers a newer build
    @Published var betaEnded = false // set at launch once the beta cutoff (Jan 1, 2027) has passed; the view shows the ended banner and Connect stays disabled
    @Published var sessionLive = false // the goggles are in adb with the mods running: set at Connect, cleared only when a reboot back to stock is confirmed. Deliberately separate from streaming, so Disconnect & Reboot stays available after Stop.
    private var updateCheckStarted = false
    private var updateURL = URL(string: "https://daylink.brockbrown.org/buy/")!

    // Known FPV sims, matched against the names of running apps.
    private let knownSims = ["Uncrashed", "Liftoff", "Velocidrone", "DRL Simulator",
                             "FPV.SkyDive", "TRYP FPV", "FPV Kamikaze Drone"]

    // On-demand scan only (no polling): fills the one-tap source lists.
    func refreshDetectedApps() {
        let names = NSWorkspace.shared.runningApplications
            .filter { $0.activationPolicy == .regular }
            .compactMap { $0.localizedName }
        let unique = Array(Set(names)).sorted()
        onMain {
            self.runningApps = unique
            self.detectedSims = self.knownSims.filter { sim in
                unique.contains { $0.caseInsensitiveCompare(sim) == .orderedSame }
            }
            // Pick validation (owner, Dec 9, 2026): every scan
            // funnels through here — launch, tile taps, the
            // picker opening and its one-second refresh — so
            // this is where a remembered pick is checked. If
            // the picked app is not running, the pick is
            // cleared (the didSet removes dl.appName with it);
            // if it is running, the pick stands.
            if !self.appName.isEmpty,
               !unique.contains(where: { $0.caseInsensitiveCompare(self.appName) == .orderedSame }) {
                self.say("Saved app pick cleared — \(self.appName) is not running.")
                self.appName = ""
            }
        }
    }

    // Permissions and display facts, refreshed on launch and on demand.
    // Screen Recording is the one grant macOS reserves for System Settings;
    // DayLink asks for it up front, in place where it can, and deep-links to
    // the exact pane, instead of letting the first stream fail on it.
    func refreshSystemState() {
        let granted = CGPreflightScreenCaptureAccess()
        var hz = 0
        if let mode = CGDisplayCopyDisplayMode(CGMainDisplayID()) {
            hz = Int(mode.refreshRate.rounded())
        }
        onMain {
            self.screenRecordingGranted = granted
            if hz > 0 { self.displayHz = hz }
        }
    }

    // Called once when the window appears: learn the facts, and start the
    // frame-rate picker at the rate the main display can actually feed.
    func prepareOnLaunch() {
        refreshSystemState()
        if dayLinkBetaExpired {
            onMain { self.betaEnded = true }
            setStatus(.error, "This beta build has ended. Get the current version at getdaylink.com.")
            say("Beta build expired: this beta ended on January 1, 2027. Get the current version at https://getdaylink.com")
        }
        gaEvent("app_launch")
        // First-run setup (Dec 4, 2026): when the grant is missing, ask
        // once up front so DayLink's entry exists in the Screen
        // Recording pane from the first open, then watch for the user
        // flipping the toggle; when it lands, restart once into a clean
        // process, because a process that started denied keeps failing
        // capture (-3801) until it relaunches.
        if !CGPreflightScreenCaptureAccess() {
            beganUngranted = true
            if !UserDefaults.standard.bool(forKey: "dl.didAskScreenRecording") {
                UserDefaults.standard.set(true, forKey: "dl.didAskScreenRecording")
                requestScreenRecording()
                say("First-run setup: asked macOS for Screen Recording access. The toggle lives in System Settings → Privacy & Security → Screen Recording; DayLink restarts itself once the grant lands.")
            }
            startGrantWatch()
        }
        var hz = 0
        if let mode = CGDisplayCopyDisplayMode(CGMainDisplayID()) {
            hz = Int(mode.refreshRate.rounded())
        }
        // Snap only to a rate the picker actually offers (60, 100, 120). An
        // earlier build could store the raw display rate (75, 90), which no
        // picker option matches; a value outside the offered set is never a
        // real pick, so it is corrected even when it came from storage. A
        // valid saved pick still outranks the display default below.
        frameRate = DayLinkCore.coercedFrameRate(frameRate)
        if hz >= 60 && !restoredFrameRate {
            let best = DayLinkCore.defaultFrameRate(forDisplayHz: hz)
            if frameRate > best { frameRate = best }
        }
        checkForUpdate()
        // DL-006: if the goggles were left in a live session by an
        // earlier run (adb on, mods possibly running), notice at launch
        // so the recovery control (Disconnect & Reboot) is available
        // immediately instead of the app assuming a clean slate.
        work.async { [weak self] in
            guard let self, let s = self.findSerial() else { return }
            self.onMain { self.serial = s; self.sessionLive = true }
            let (code, _) = self.run(self.adbPath, ["-s", s, "shell",
                "grep -q natartos_loader /proc/$(pidof dji_glasses)/maps"], env: self.gogglesEnv(s))
            self.say("An existing goggles session was found at launch (\(code == 0 ? "mods running" : "adb on, mods not running")). Disconnect & Reboot is available in About → Troubleshooting; Connect will pick the session up.")
        }
    }

    // One quiet check per launch against the version note on the DayLink
    // site. If the site offers a newer build, a banner appears under the
    // header; if not, or the check cannot get through, the only trace is
    // one line in the session log. Nothing interrupts the user.
    func checkForUpdate() {
        if updateCheckStarted { return }
        updateCheckStarted = true
        // Preview builds skip the release-channel check (owner
        // rename, Dec 3, 2026): a Preview build is versioned 0.9,
        // below the channel's 1.0, so the check would offer the
        // current release as an "update" to a build that is
        // deliberately ahead of it in development and behind it in
        // number. Release builds run the check exactly as before.
        if dayLinkEdition == "Preview" {
            say("Update check skipped — Preview build.")
            return
        }
        let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0"
        guard let noteURL = URL(string: "https://daylink.brockbrown.org/version.json") else { return }
        var request = URLRequest(url: noteURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
        request.setValue("DayLink \(current)", forHTTPHeaderField: "User-Agent")
        URLSession.shared.dataTask(with: request) { [weak self] data, _, _ in
            guard let self else { return }
            guard let data,
                  let note = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let latest = note["version"] as? String else {
                self.say("Update check: could not reach the update server; will try again next launch.")
                return
            }
            // The note is ours, but the destination is still checked before
            // it is ever opened: https only, and only the DayLink site or
            // the Payhip store. Anything else is ignored, and logged.
            if let urlString = note["url"] as? String {
                if DayLinkCore.isUpdateURLAllowed(urlString), let url = URL(string: urlString) {
                    self.updateURL = url
                } else {
                    self.sayWarn("Update check: the update note named an unexpected address (\(urlString)); ignoring it.")
                }
            }
            if Self.isVersion(latest, newerThan: current) {
                self.onMain { self.updateAvailableVersion = latest }
                self.say("Update check: DayLink \(latest) is available (you run \(current)).")
            } else {
                self.say("Update check: DayLink is up to date (version \(current)).")
            }
        }.resume()
    }

    static func isVersion(_ candidate: String, newerThan current: String) -> Bool {
        DayLinkCore.isVersion(candidate, newerThan: current)
    }

    func openUpdatePage() { NSWorkspace.shared.open(updateURL) }

    func openWebsite() { NSWorkspace.shared.open(URL(string: "https://getdaylink.com")!) }

    // Quiet usage analytics (see gaMeasurementID above): one ping on
    // launch and one when a stream actually starts. Fire-and-forget;
    // nothing about it can block or break a session.
    private var analyticsID: String {
        if let id = UserDefaults.standard.string(forKey: "dl.analyticsId") { return id }
        let id = UUID().uuidString.replacingOccurrences(of: "-", with: "")
        UserDefaults.standard.set(id, forKey: "dl.analyticsId")
        return id
    }
    private let gaSessionID = Int(Date().timeIntervalSince1970)
    func gaEvent(_ name: String) {
        guard !gaApiSecret.isEmpty else { return }
        guard let url = URL(string: "https://www.google-analytics.com/mp/collect?measurement_id=\(gaMeasurementID)&api_secret=\(gaApiSecret)") else { return }
        var request = URLRequest(url: url, timeoutInterval: 5)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
        var params: [String: Any] = [
            "platform": "mac",
            "version": version,
            "edition": dayLinkEdition,
            "session_id": gaSessionID,
            "engagement_time_msec": 1,
        ]
        let body: [String: Any] = [
            "client_id": analyticsID,
            "events": [[
                "name": name,
                "params": params,
            ]],
        ]
        request.httpBody = try? JSONSerialization.data(withJSONObject: body)
        URLSession.shared.dataTask(with: request) { _, _, _ in }.resume()
    }

    func requestScreenRecording() {
        _ = CGRequestScreenCaptureAccess() // the system's own prompt, in place, when undecided
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in self?.refreshSystemState() }
    }

    func openScreenRecordingSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
    }

    // While the grant is missing, check once a second for the user
    // flipping the toggle in System Settings. When the flip is seen and
    // this run began ungranted, restart DayLink once so capture starts
    // clean with the new grant. Idle states only, and a run that started
    // granted never restarts.
    private func startGrantWatch() {
        grantWatchTimer?.invalidate()
        grantWatchTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            guard let self else { return }
            guard CGPreflightScreenCaptureAccess() else { return }
            self.grantWatchTimer?.invalidate()
            self.grantWatchTimer = nil
            self.refreshSystemState()
            guard self.beganUngranted,
                  self.status == .disconnected || self.status == .error else { return }
            self.say("Screen Recording grant detected — restarting DayLink so screen capture starts clean with the new grant.")
            self.relaunchSelf()
        }
    }

    private func relaunchSelf() {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/open")
        p.arguments = ["-n", Bundle.main.bundlePath]
        do {
            try p.run()
            // The new copy closes this one itself if it wins the race
            // (one DayLink at a time); this is the backstop.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { NSApp.terminate(nil) }
        } catch {
            sayWarn("Automatic restart after the Screen Recording grant failed (\(error.localizedDescription)). Quit and reopen DayLink to finish setup.")
        }
    }

    // Why the chosen rate may not help: the source display is the ceiling.
    var frameRateWarning: String? {
        if frameRate == 120 {
            return "120 fps is beyond the goggles' 100 Hz panel, so frames will drop. It stays here as an experiment."
        }
        if displayHz > 0 && frameRate > displayHz {
            return "Your main display runs at \(displayHz) Hz, so above \(displayHz) fps most frames are repeats of the same picture. The stream cannot get smoother than the display feeding it."
        }
        return nil
    }

    // 40 Mbit/s at 100 fps is the proven setting; scale linearly with frame rate.
    var bitrateMbit: Int { DayLinkCore.bitrateMbit(forFps: frameRate) }
    @Published var logLines: [String] = []
    /// Display-only time-of-day stamps ("HH:mm:ss"), one per
    /// logLines entry, kept in lockstep by say() — the console
    /// renders them as row prefixes (SPEC.md §5). The session log
    /// file keeps its own full format; nothing here feeds it.
    @Published var logTimes: [String] = []
    /// Bumps on every logged line. The log view auto-scrolls on this,
    /// not on logLines.count — the count stops changing once the
    /// 400-line cap starts trimming, which froze scrolling (§12).
    @Published var logTick = 0

    /// Every line that reaches the log card is also written to this file.
    let sessionLog = SessionLogFile()
    var logFileName: String { sessionLog.fileURL.lastPathComponent }
    var logFolderURL: URL { sessionLog.folderURL }

    // One-glance support summary for the Copy diagnostics button: the facts
    // a troubleshooting exchange always ends up asking for.
    func diagnosticsText() -> String {
        let info = Bundle.main.infoDictionary
        let version = info?["CFBundleShortVersionString"] as? String ?? "?"
        let build = info?["CFBundleVersion"] as? String ?? "?"
        let raw = """
        DayLink \(version) \(dayLinkEdition) (\(build)) · macOS \(ProcessInfo.processInfo.operatingSystemVersionString)
        Mode: \(virtualMode ? "virtual — SIMULATED device steps; this is not a hardware session" : "hardware")
        Goggles firmware: \(firmware.isEmpty ? "not detected yet" : firmware) · StreamCore: \(engineBundled ? "built into the app" : "developer folder")
        Settings: source \(appMode ? "app window (\(appName))" : "full screen"), \(frameRate) fps, \(bitrateMbit) Mbit/s, display \(displayHz) Hz, Screen Recording \(screenRecordingGranted ? "granted" : "not granted")
        Last stats: shown \(fps), unique \(uniqueFps), round trip \(rtt), decode \(decode), queue \(queueDrop)
        Update: \(updateAvailableVersion.map { "DayLink \($0) available" } ?? "none seen at last check")
        Session: app \(sessionLog.sessionID) · stream #\(sessionGeneration)
        Session log: \(sessionLog.fileURL.path)
        """
        return redactedForExport(raw)
    }

    // §12: diagnostics leave this Mac (clipboard, then email), so the
    // export masks what should not travel — the goggles' full serial
    // and the user's home path. The session log file on disk keeps the
    // full detail for local troubleshooting.
    func redactedForExport(_ text: String) -> String {
        DayLinkCore.redact(text, home: home, serial: serial)
    }

    private var streamProcess: Process?
    // Auto-reconnect (Dec 2, 2026): an unexpected stream end — a cable
    // pull, a goggles hiccup — reconnects on its own, up to 2 tries,
    // reusing the settings of the Connect that started the session.
    // Stops the user asked for (Stop, quit, Disconnect & Reboot) and
    // the no-frames watchdog set their flags first and never trigger
    // it.
    private var lastConnectSettings: (appMode: Bool, appName: String, frameRate: Int)?
    private var userInitiatedStop = false
    private var suppressAutoReconnect = false
    private var autoReconnectsLeft = 0
    private var captureDenied = false // the running stream reported a macOS capture denial (-3801): a grant state, not a dropped connection — never auto-reconnect it (UPD-03)
    private var noWindow = false // the running stream's capture tool reported no capturable window for the picked app (a minimized app's windows are invisible to capture): a user-action state, not a dropped connection — never auto-reconnect it (Dec 8, 2026)
    @Published var windowNotice: String? = nil // the picked app's name while DayLink waits for a capturable window of it: drives the standout notice card in the status section (owner asked for it to stand out, Dec 8, 2026)
    @Published var windowNoticeBlocked = false // true once the window wait gave up: the notice switches to its bring-it-forward-then-Connect wording
    private var nextLaunchSwitching = false // set by applySourcePick's restart: the next stream launch plays the switching card while capture starts
    // Virtual Goggles (Dec 3, 2026): a troubleshooting and test mode
    // that replaces the goggles with a protocol-faithful bridge on
    // this Mac (scripts/virtual_bridge.py). Connect steps 5-12 are
    // simulated and logged as simulated; steps 13-20 run for real
    // against the virtual bridge. Never the default path: entered
    // deliberately from the About window's Troubleshooting section
    // or the -virtualGoggles launch argument. A virtual session is
    // labeled in its log and never counts as a hardware check.
    @Published var virtualMode = false
    @Published var virtualFirmware = "01.00.1600"
    @Published var virtualModsFail = false
    @Published var virtualStatsSimulated = false
    private var virtualBridgeProcess: Process?
    private var virtualBridgeOurs = false
    private var busy = false

    // DL-006: every Connect bumps the session generation. Stream
    // callbacks carry the generation they were created under and are
    // ignored once a newer session exists, so a dying stream can never
    // overwrite the state of the stream that replaced it.
    private var sessionGeneration = 0
    // Set by Stop while a connection attempt is still in flight, so the
    // attempt can end itself at its next checkpoint.
    private var connectCancelled = false
    private let work = DispatchQueue(label: "goggleslink.work")

    /// The live manager, so the app delegate can stop the stream at quit.
    static weak var active: GogglesManager?

    init() {
        GogglesManager.active = self
        // Restore last session's settings (source, sim name, frame rate).
        let defaults = UserDefaults.standard
        if defaults.object(forKey: "dl.frameRate") != nil {
            frameRate = defaults.integer(forKey: "dl.frameRate")
            restoredFrameRate = true
        }
        if let savedName = defaults.string(forKey: "dl.appName"), !savedName.isEmpty { appName = savedName }
        // Resolve the two facts the first layout depends on NOW,
        // synchronously (Dec 8, 2026): the checklist collapses to
        // its one-line Ready form only once the Screen Recording
        // grant is known, and the window is content-sized from
        // that first layout \u2014 when these waited for
        // prepareOnLaunch (onAppear, after the first layout), the
        // window opened at the full checklist's height and stayed
        // there until the owner dragged it down to size.
        // refreshSystemState re-reads both on every return to the
        // app, exactly as before.
        screenRecordingGranted = CGPreflightScreenCaptureAccess()
        if let mode = CGDisplayCopyDisplayMode(CGMainDisplayID()) {
            let hz = Int(mode.refreshRate.rounded())
            if hz > 0 { displayHz = hz }
        }
        say("DayLink started — session log: \(sessionLog.fileURL.path)")
        if ProcessInfo.processInfo.arguments.contains("-virtualGoggles") {
            virtualMode = true
            say("Mode: virtual — Virtual Goggles enabled by the -virtualGoggles launch argument. No hardware will be contacted.")
        }
        // One DayLink at a time (Dec 2, 2026): builds leave a copy in
        // the project folder and a copy on the Desktop, and opening
        // both left a second DayLink running that had to be quit
        // separately. A new launch closes any other running copy of
        // DayLink and continues alone.
        if let bid = Bundle.main.bundleIdentifier {
            for other in NSWorkspace.shared.runningApplications
            where other.bundleIdentifier == bid && other.processIdentifier != ProcessInfo.processInfo.processIdentifier {
                say("Another DayLink copy was already running (from \(other.bundleURL?.path ?? "another location")) — closing it so only this copy runs.")
                other.terminate()
            }
        }
        let problems = streamCoreProblems()
        let coreState = problems.isEmpty
            ? (engineBundled ? "built into the app, all components present and verified" : "developer folder, all components present")
            : "problems found — \(problems.joined(separator: "; "))"
        say("DayLink StreamCore: \(coreState).")
        logStartupCheck()
        if !sessionLog.isWritable { sayWarn("The session log file could not be opened, so this session is not being saved to disk.") }
    }

    // The log opens with the state of this Mac, checked fresh at launch:
    // what is enabled, what is installed, what is missing. When a session
    // goes wrong, the answer is usually already on these lines.
    private func logStartupCheck() {
        say("Startup check — this Mac:")
        say("  Screen Recording: \(CGPreflightScreenCaptureAccess() ? "granted" : "NOT granted")")
        var hz = 0
        if let mode = CGDisplayCopyDisplayMode(CGMainDisplayID()) { hz = Int(mode.refreshRate.rounded()) }
        say("  Main display: \(hz > 0 ? "\(hz) Hz" : "not reported by macOS")")
        let fm = FileManager.default
        let parts: [(String, String)] = [
            ("toolya (goggles setup)", engine + "/bin/toolya"),
            ("sckcap (capture)", engine + "/bin/sckcap"),
            ("sckenc (encoder)", engine + "/bin/sckenc"),
            ("ffmpeg (video encoder)", engine + "/bin/ffmpeg"),
            ("eyepiece.py (bridge)", engine + "/scripts/eyepiece.py"),
            ("adb (goggles link)", adbPath),
        ]
        for (name, path) in parts {
            guard fm.fileExists(atPath: path) else { say("  StreamCore · \(name): MISSING"); continue }
            if path.hasSuffix(".py") { say("  StreamCore · \(name): installed") }
            else { say("  StreamCore · \(name): installed\(machOArchOK(path) ? " · arm64" : " · NOT an arm64 binary")") }
        }
        let problems = streamCoreProblems()
        say("  StreamCore integrity: \(problems.isEmpty ? "all checks passed (presence, executable, architecture, pinned hashes)" : problems.joined(separator: "; "))")
        say("  Python (the bridge runs on it): \(fm.isExecutableFile(atPath: pythonPath) ? (pythonPath.hasPrefix(engine) ? "bundled in the app" : "system (developer run)") : "MISSING")")
        say("  Goggles: checked at Connect — firmware and connection state are logged there.")
    }

    private var home: String { FileManager.default.homeDirectoryForCurrentUser.path }
    private var devEngine: String { home + "/vibe-apps/dji-goggles3-pc-display" }

    // The engine (toolya, sckcap, sckenc, eyepiece.py, natartos dist, adb) is
    // bundled inside the app at build time when it can be, so a customer
    // install needs no Homebrew, no Terminal and no downloads. The developer
    // engine folder is the fallback so source builds keep working.
    private var bundledEngine: String? {
        guard let res = Bundle.main.resourcePath else { return nil }
        let dir = res + "/engine"
        return FileManager.default.fileExists(atPath: dir + "/bin/toolya") ? dir : nil
    }
    private var engine: String { bundledEngine ?? devEngine }
    var engineBundled: Bool { bundledEngine != nil }
    var engineReady: Bool { streamCoreProblems().isEmpty }

    // DL-002, strengthened for 1.1: readiness is not file existence. Every
    // required binary must be present, executable and an arm64 Mach-O;
    // the bridge script must be present; the natartos payload must be
    // there; and when the bundle carries the pinned StreamCore manifest,
    // the vendored scripts must match its SHA-256 hashes. The returned
    // list names every problem so the log and the Connect gate can say
    // exactly what is wrong instead of a bare "not ready".
    private func streamCoreProblems() -> [String] {
        let fm = FileManager.default
        var problems: [String] = []
        for rel in ["bin/toolya", "bin/sckcap", "bin/sckenc", "bin/sckwin", "bin/ffmpeg"] {
            let p = engine + "/" + rel
            if !fm.isExecutableFile(atPath: p) { problems.append("\(rel) missing or not executable") }
            else if !machOArchOK(p) { problems.append("\(rel) is not an arm64 binary") }
        }
        // adb is checked at its resolved path: bundled in the app for
        // customers, the SDK or Homebrew copy for developer runs.
        if !fm.isExecutableFile(atPath: adbPath) { problems.append("adb missing or not executable") }
        else if !machOArchOK(adbPath) { problems.append("adb is not an arm64 binary") }
        if !fm.fileExists(atPath: engine + "/scripts/eyepiece.py") { problems.append("scripts/eyepiece.py missing") }
        // When the bundled engine is in use, the bundled Python is
        // the only acceptable interpreter (audit, Dec 9, 2026): the
        // resolved pythonPath silently falls back to the
        // /usr/bin/python3 stub when the bundled copy is damaged,
        // and the stub passes an executable test, which used to let
        // a broken bundle report itself ready. Test the bundled
        // path itself here. The stub fallback remains only for
        // developer runs, whose engine folder carries no Python.
        if engineBundled {
            let bundledPython = engine + "/python/bin/python3"
            if !fm.isExecutableFile(atPath: bundledPython) { problems.append("bundled python3 missing or not executable") }
            else if !machOArchOK(bundledPython) { problems.append("bundled python3 is not an arm64 binary") }
        } else if !fm.isExecutableFile(atPath: pythonPath) { problems.append("python3 missing or not executable") }
        if !fm.fileExists(atPath: engine + "/dist") { problems.append("natartos dist payload missing") }
        let manifestPath = engine + "/MANIFEST.json"
        if let data = fm.contents(atPath: manifestPath),
           let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let vendored = root["vendored"] as? [[String: Any]] {
            for v in vendored {
                guard let rel = v["path"] as? String, let want = v["sha256"] as? String else { continue }
                guard let d = fm.contents(atPath: engine + "/" + rel) else { problems.append("\(rel) missing"); continue }
                let got = SHA256.hash(data: d).map { String(format: "%02x", $0) }.joined()
                if got != want { problems.append("\(rel) does not match the pinned manifest hash") }
            }
        }
        return problems
    }

    // True when the file at path is a Mach-O the M-series Mac can run:
    // a fat binary (the OS picks the arm64 slice) or a thin arm64 binary.
    // Reads only the 8-byte header.
    private func machOArchOK(_ path: String) -> Bool {
        guard let fh = FileHandle(forReadingAtPath: path) else { return false }
        defer { try? fh.close() }
        guard let data = try? fh.read(upToCount: 8), data.count == 8 else { return false }
        let b = [UInt8](data)
        if b[0] == 0xca && b[1] == 0xfe && b[2] == 0xba && b[3] == 0xbe { return true }
        if b[0] == 0xcf && b[1] == 0xfa && b[2] == 0xed && b[3] == 0xfe {
            let cpu = UInt32(b[4]) | UInt32(b[5]) << 8 | UInt32(b[6]) << 16 | UInt32(b[7]) << 24
            return cpu == 0x0100_000C
        }
        return false
    }
    private var toolya: String { engine + "/bin/toolya" }

    private var adbPath: String {
        let candidates = [
            engine + "/bin/adb",
            "/opt/homebrew/bin/adb",
            home + "/Library/Android/sdk/platform-tools/adb",
            "/usr/local/bin/adb",
        ]
        for c in candidates where FileManager.default.isExecutableFile(atPath: c) { return c }
        return candidates[0]
    }

    // The bridge's interpreter (Dec 8, 2026): the bundled portable
    // Python when the bundled engine is in use -- a customer Mac's
    // /usr/bin/python3 is only a stub until the Xcode tools are
    // installed, so the app carries its own. The system path
    // remains as the developer fallback (the developer engine
    // folder carries no Python).
    private var pythonPath: String {
        let bundled = engine + "/python/bin/python3"
        if FileManager.default.isExecutableFile(atPath: bundled) { return bundled }
        return "/usr/bin/python3"
    }

    private var baseEnv: [String: String] {
        var env = ProcessInfo.processInfo.environment
        let adbDir = (adbPath as NSString).deletingLastPathComponent
        env["PATH"] = "\(adbDir):/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin"
        // The bundled Python must never write __pycache__ bytecode
        // inside the app bundle: files added after signing break
        // the code seal (found Dec 8, 2026, when a tested copy
        // could no longer pass notarization -- "a sealed resource
        // is missing or invalid", every added file a .pyc under
        // engine/python). With this set, a running copy stays
        // exactly as signed.
        env["PYTHONDONTWRITEBYTECODE"] = "1"
        return env
    }

    private func onMain(_ f: @escaping () -> Void) { DispatchQueue.main.async(execute: f) }

    func say(_ s: String) {
        let line = s.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !line.isEmpty else { return }
        let stamp = sessionLog.write(line)
        // The console's time prefix is the HH:mm:ss slice of the
        // stamp the file just wrote ("yyyy-MM-dd HH:mm:ss.SSS"),
        // so screen and file can never disagree (SPEC.md §5).
        let time = String(stamp.dropFirst(11).prefix(8))
        onMain {
            self.logLines.append(line)
            self.logTimes.append(time)
            if self.logLines.count > 400 {
                self.logLines.removeFirst(self.logLines.count - 400)
                self.logTimes.removeFirst(self.logTimes.count - 400)
            }
            self.logTick += 1
        }
    }

    /// Console Clear (SPEC.md §5): empties the console view only —
    /// the session log file is untouched. The clear itself goes
    /// through say(), so the file records it and the console is
    /// never silently empty.
    func clearConsole() {
        onMain {
            self.logLines.removeAll()
            self.logTimes.removeAll()
        }
        say("Console cleared — the session log file still holds the full session.")
    }

    /// The console's held lines with their time prefixes, for the
    /// console's Copy button (SPEC.md §5) — distinct from
    /// diagnosticsText(), which keeps its shipped meaning (the
    /// diagnostics bundle).
    func consoleText() -> String {
        zip(logTimes, logLines).map { "\($0) \($1)" }.joined(separator: "\n")
    }

    // Severity helpers (§12): the prefix reaches both the on-screen log
    // and the session file, so a support reader can scan by level.
    func sayWarn(_ s: String) { say("WARNING: \(s)") }
    func sayError(_ s: String) { say("ERROR: \(s)") }

    private func setStatus(_ s: LinkStatus, _ d: String) {
        onMain {
            self.status = s; self.detail = d
            switch s {
            case .streaming, .error, .disconnected, .rebooting, .needReplug:
                self.inConnectSetup = false
            case .connecting, .starting:
                break
            }
        }
    }

    // Quit-time cleanup registry: run() is synchronous and runs on the
    // work queue, so a tool call can be in flight when the app quits.
    // The live child is registered here so shutdownForQuit can end it
    // instead of leaving an orphaned tool behind (owner, Dec 5, 2026:
    // quitting the app must end everything the app started).
    private var activeRunProcesses: [ObjectIdentifier: Process] = [:]
    private let activeRunLock = NSLock()

    private func registerRunProcess(_ p: Process) {
        activeRunLock.lock(); activeRunProcesses[ObjectIdentifier(p)] = p; activeRunLock.unlock()
    }

    private func unregisterRunProcess(_ p: Process) {
        activeRunLock.lock()
        activeRunProcesses.removeValue(forKey: ObjectIdentifier(p))
        activeRunLock.unlock()
    }

    // End every in-flight tool call now (QA, Dec 8, 2026). The
    // registry is a set, not a slot: the connect flow and the
    // setup/replug watchdogs run tools concurrently, and a slot
    // let one caller's registration displace another's, so quit
    // cleanup and the setup declaration could miss the process
    // actually in flight.
    private func terminateActiveRunProcesses() {
        activeRunLock.lock()
        let ps = Array(activeRunProcesses.values)
        activeRunLock.unlock()
        for p in ps where p.isRunning { p.terminate() }
    }

    // Run a command to completion, return (exit code, combined output).
    // DL-005: every call carries a deadline. A process that outlives it
    // is terminated, then killed if it still lingers, and the call
    // returns -2 with a note in the output — a hung tool can no longer
    // wedge the connection flow forever. Output is capped so a chatty
    // process cannot grow memory without bound.
    private func run(_ exe: String, _ args: [String], env extra: [String: String] = [:], cwd: String? = nil, timeout: TimeInterval = 30) -> (Int32, String) {
        final class Flag { var value = false }
        let timedOut = Flag()
        let p = Process()
        p.executableURL = URL(fileURLWithPath: exe)
        p.arguments = args
        var env = baseEnv
        for (k, v) in extra { env[k] = v }
        p.environment = env
        if let cwd { p.currentDirectoryURL = URL(fileURLWithPath: cwd) }
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        do { try p.run() } catch { return (-1, "could not run \(exe): \(error.localizedDescription)") }
        registerRunProcess(p)
        let watchdog = DispatchWorkItem {
            guard p.isRunning else { return }
            timedOut.value = true
            p.terminate()
            Thread.sleep(forTimeInterval: 2)
            if p.isRunning { kill(p.processIdentifier, SIGKILL) }
        }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: watchdog)
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        unregisterRunProcess(p)
        watchdog.cancel()
        var out = String(data: data, encoding: .utf8) ?? ""
        if out.count > 200_000 { out = String(out.prefix(200_000)) + "\n[output truncated at 200 KB]" }
        if timedOut.value {
            return (-2, out + "\n[DayLink timed out after \(Int(timeout))s and stopped \(exe).]")
        }
        return (p.terminationStatus, out)
    }

    private func findSerial(timeout: TimeInterval = 30) -> String? {
        let (_, out) = run(adbPath, ["devices", "-l"], timeout: timeout)
        for line in out.split(separator: "\n") where line.contains("e3t_zv902") {
            return String(line.split(separator: " ").first ?? "")
        }
        return nil
    }

    private func gogglesEnv(_ s: String) -> [String: String] {
        ["NATARTOS_ADB_HOST": "127.0.0.1:5037", "NATARTOS_ADB_SERIAL": s, "EYEPIECE_SERIAL": s]
    }

    // Virtual Goggles connect: steps 5-12 of the sequence are
    // simulated — each one logged as SIMULATED — and steps 13-20
    // (stream launch, bridge, hello, encoder, splash, handover,
    // readiness) run for real against the virtual bridge.
    private func connectVirtual(appMode: Bool, appName: String, frameRate: Int, auto: Bool) {
        connectCancelled = false
        // A virtual session is not a hardware setup (QA, Dec 8,
        // 2026): disarm the setup watchdog and clear any hardware
        // interrupted notice, so no stale state can judge it.
        disarmSetupWatchdog()
        dismissSetupInterrupted()
        if !auto {
            userInitiatedStop = false
            suppressAutoReconnect = false
            autoReconnectsLeft = 2
        }
        lastConnectSettings = (appMode, appName, frameRate)
        sessionGeneration += 1
        let gen = sessionGeneration
        busy = true
        onMain { self.virtualStatsSimulated = false }
        work.async { [weak self] in
            guard let self else { return }
            defer { self.busy = false }
            self.setStatus(.connecting, "Virtual Goggles: simulating the device steps...")
            self.say("VIRTUAL GOGGLES SESSION — no hardware connected. Steps 5-12 are simulated; steps 13-20 run for real against the virtual bridge.")
            self.say("SIMULATED step 5: goggles found (simulated device, serial VIRTUAL-01).")
            self.say("SIMULATED steps 6-8: toolya handshake, adb and root enable, and the adb wait are skipped — there is no device.")
            let fw = self.virtualFirmware.trimmingCharacters(in: .whitespaces)
            self.onMain { self.firmware = fw; self.serial = "VIRTUAL-01"; self.sessionLive = true }
            // The firmware gate runs for real, against the simulated
            // value from the Troubleshooting panel.
            switch DayLinkCore.firmwareVerdict(for: fw) {
            case .unsupported:
                self.setStatus(.error, "DayLink \(dayLinkDisplayVersion) supports Goggles 3 firmware 01.00.1600 only; these goggles report \(fw). This is a hard stop, not a warning: connecting anyway risks the goggles, so DayLink will not start the stream. Nothing was changed on the goggles.")
                self.sayError("Firmware gate (simulated value): firmware \(fw) is not supported. Stopping before any mod step.")
                return
            case .unknown:
                self.setStatus(.error, "DayLink could not identify the goggles firmware, and the streaming mods are not running — with no mods there is no firmware readout to check. Connect once so the mods start, or check the goggles' firmware in the DJI app; DayLink connects once the firmware can be confirmed as 01.00.1600.")
                self.sayError("Firmware gate (simulated value): firmware unknown. Stopping before any mod step.")
                return
            case .supported:
                self.say("Firmware \(fw) (simulated): supported — the gate ran against the simulated value.")
            }
            if self.connectCancelled {
                self.setStatus(.disconnected, "Connect cancelled.")
                self.say("Connect cancelled during the simulated device steps.")
                return
            }
            if self.virtualModsFail {
                // One-shot injection: the retry proceeds normally.
                self.onMain { self.virtualModsFail = false }
                self.setStatus(.error, "SIMULATED: the mods did not confirm — the SELinux step failed (injected failure). This was a test injection and it has been cleared; tap Connect to retry.")
                self.sayError("SIMULATED steps 10-12: mods start failed (injected). The app's retry behavior is what this tests; the injection is one-shot and is now off.")
                return
            }
            self.say("SIMULATED steps 10-12: mods check, start, and readiness confirmation simulated as running.")
            self.say("SIMULATED: early splash skipped in virtual mode — the stream's own splash (steps 18-19) still runs against the virtual bridge.")
            self.startVirtualBridgeIfNeeded()
            self.startStream(serial: "VIRTUAL-01", appMode: appMode, appName: appName, frameRate: frameRate, gen: gen)
        }
    }

    private func startVirtualBridgeIfNeeded() {
        if let p = virtualBridgeProcess, p.isRunning { return }
        // A bridge may already be listening — started by hand for a
        // failure-injection test. Use it, and leave it alone.
        if virtualBridgeAnswering() {
            say("Virtual bridge already listening on port 42420 — using it as found (it may be carrying test flags).")
            virtualBridgeOurs = false
            return
        }
        let script = engine + "/scripts/virtual_bridge.py"
        guard FileManager.default.fileExists(atPath: script) else {
            sayError("Virtual bridge script missing at \(script) — virtual mode cannot start the stream.")
            return
        }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: pythonPath)
        p.arguments = ["-I", "-u", "scripts/virtual_bridge.py"]
        p.currentDirectoryURL = URL(fileURLWithPath: engine)
        p.environment = baseEnv
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        pipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
            guard let self else { return }
            let data = handle.availableData
            guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
            for line in text.split(separator: "\n") where !line.isEmpty {
                self.say(String(line))
            }
        }
        p.terminationHandler = { [weak self] _ in
            guard let self else { return }
            self.onMain { if self.virtualBridgeProcess === p { self.virtualBridgeProcess = nil } }
        }
        do {
            try p.run()
            virtualBridgeProcess = p
            virtualBridgeOurs = true
            say("Virtual bridge started (SIMULATED endpoint on this Mac).")
        } catch {
            sayError("Virtual bridge could not start: \(error.localizedDescription)")
        }
    }

    private func virtualBridgeAnswering() -> Bool {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return false }
        defer { close(fd) }
        var addr = sockaddr_in()
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = in_port_t(42420).bigEndian
        addr.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))
        let rc = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.connect(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        return rc == 0
    }

    private func stopVirtualBridgeIfOurs() {
        guard virtualBridgeOurs, let p = virtualBridgeProcess else { return }
        if p.isRunning { p.terminate() }
        virtualBridgeProcess = nil
        virtualBridgeOurs = false
    }

    func setVirtualMode(_ on: Bool) {
        onMain {
            self.virtualMode = on
            if on {
                self.say("Mode: virtual — Virtual Goggles ON. Device steps will be simulated and labeled; no hardware will be contacted.")
            } else {
                self.say("Mode: hardware — Virtual Goggles OFF.")
                self.stopVirtualBridgeIfOurs()
            }
        }
    }

    func connect(appMode: Bool, appName: String, frameRate: Int, auto: Bool = false) {
        guard !busy else { return }
        guard !dayLinkBetaExpired else {
            setStatus(.error, "This beta build has ended. Get the current version at getdaylink.com.")
            sayError("Connect blocked: this beta build ended on January 1, 2027.")
            return
        }
        // Prerequisites are enforced here, not only shown in the checklist:
        // a stream without Screen Recording, or with StreamCore components
        // missing, can only fail later and stranger, so it never starts.
        let grantedNow = CGPreflightScreenCaptureAccess()
        onMain { self.screenRecordingGranted = grantedNow }
        guard engineReady else {
            setStatus(.error, "DayLink StreamCore components are missing, so streaming cannot start. Reinstall DayLink, then tap Connect again.")
            sayError("Connect blocked: StreamCore components missing.")
            return
        }
        guard grantedNow else {
            setStatus(.error, "Screen Recording is not granted to DayLink yet. Use the checklist at the top of the window — Ask macOS, or open the Settings pane — then tap Connect again.")
            sayError("Connect blocked: Screen Recording not granted.")
            return
        }
        if virtualMode {
            connectVirtual(appMode: appMode, appName: appName, frameRate: frameRate, auto: auto)
            return
        }
        // A real session takes the port back from any virtual bridge
        // we started, so its adb forward can bind.
        stopVirtualBridgeIfOurs()
        connectCancelled = false
        if !auto {
            // A manual Connect re-arms auto-reconnect and clears the
            // stop flags; an auto-reconnect spends from the budget
            // the manual Connect set.
            userInitiatedStop = false
            suppressAutoReconnect = false
            autoReconnectsLeft = 2
        }
        lastConnectSettings = (appMode, appName, frameRate)
        sessionGeneration += 1
        let gen = sessionGeneration
        busy = true
        // A fresh attempt clears any interrupted-setup notice and
        // arms the setup watchdog (Dec 8, 2026).
        dismissSetupInterrupted()
        armSetupWatchdog()
        // A fresh attempt judges the goggles in front of it
        // (audit, Dec 9, 2026): clear any earlier firmware reading
        // so a different unit attached since can never inherit the
        // previous unit's verdict at the DL-003 gate. The toolya
        // handshake below re-reads it; a warm-path attempt that
        // cannot read it is judged unknown, which the gate handles.
        onMain { self.firmware = "" }
        work.async { [weak self] in
            guard let self else { return }
            defer { self.busy = false }
            self.onMain { self.fbWarning = false }
            self.setStatus(.connecting, "Checking whether the goggles are in adb mode...")
            self.onMain { self.connectProgress = 0 }
            self.setupPhase("Looking for your goggles…", 0.05)
            self.say("Connect tapped.")
            self.say("Session settings: source \(appMode ? "app window (\(appName))" : "full screen"), \(frameRate) fps, \(self.bitrateMbit) Mbit/s, display \(self.displayHz) Hz, Screen Recording \(self.screenRecordingGranted ? "granted" : "NOT granted").")

            var s = self.findSerial()
            if s == nil {
                self.say("Goggles not in adb. Enabling adb/root with toolya...")
                let (_, out) = self.run(self.toolya, ["adb", "--yes", "--no-telemetry"], timeout: 180)
                for l in out.split(separator: "\n") { self.say(String(l)) }
                // Prefer a version printed on a line that names
                // the firmware (audit, Dec 9, 2026): the bare first
                // version-shaped string in toolya's whole output
                // could be any component's version, and the DL-003
                // gate is only as good as this reading. The
                // unanchored fallback stays for outputs with no
                // labeled line, and says so in the log.
                var fw: String? = nil
                var anchored = false
                for line in out.split(separator: "\n") {
                    guard line.lowercased().contains("firmware"),
                          let r = line.range(of: #"\d{2}\.\d{2}\.\d{4}"#, options: .regularExpression) else { continue }
                    fw = String(line[r]); anchored = true; break
                }
                if fw == nil, let r = out.range(of: #"\d{2}\.\d{2}\.\d{4}"#, options: .regularExpression) {
                    fw = String(out[r])
                }
                if let fw {
                    self.onMain { self.firmware = fw }
                    self.say("Goggles firmware: \(fw)\(anchored ? "" : " (first version found in toolya's output; no firmware-labeled line)")")
                }
                if out.lowercased().contains("silent") {
                    self.setStatus(.error, "The goggles stayed silent. Power them OFF, keep the cable plugged in, power them ON, put them on so they stay awake, then tap Connect again.")
                    return
                }
                // UPD-07 (field, Dec 2 and Dec 3, 2026): toolya can
                // report "ADB is already enabled" while the goggles
                // never list in adb on this Mac — a stale adb server
                // is holding the dead endpoint from an earlier
                // session. Bounce the server once before settling
                // into the wait; nothing else is using adb yet.
                if s == nil && out.contains("already enabled") {
                    self.say("toolya reports ADB already enabled, but the goggles are not listing — restarting the adb server once to clear any stale state.")
                    _ = self.run(self.adbPath, ["kill-server"], timeout: 10)
                    _ = self.run(self.adbPath, ["start-server"], timeout: 10)
                    if let found = self.findSerial() { s = found }
                }
                // Auto-wait (Dec 2, 2026): no fixed deadline. The
                // goggles may simply be off or unplugged; DayLink
                // waits — saying so in the log every 30 s — until
                // they appear or the user taps Stop. (The old
                // behavior gave up after 2 minutes and needed a
                // manual Connect.)
                if s == nil {
                    self.setStatus(.needReplug, "Waiting for the goggles. Plug in the USB cable, power them on, and put them on so they stay awake — DayLink will continue on its own when they appear. Tap Stop to give up waiting.")
                    var waited = 0
                    while s == nil && !self.connectCancelled {
                        if let found = self.findSerial() { s = found; break }
                        Thread.sleep(forTimeInterval: 1)
                        waited += 1
                        if waited % 30 == 0 {
                            self.say("Still waiting for the goggles after \(waited) seconds — DayLink will continue on its own when they appear.")
                            self.setupPhase("Still looking for the goggles…", 0.05)
                        }
                    }
                }
                if self.connectCancelled {
                    if !self.setupInterruptedDeclared {
                        self.setStatus(.disconnected, "Connection cancelled.")
                        self.say("Connect cancelled by the user.")
                    }
                    return
                }
            }
            // Leaving the auto-wait (Dec 8, 2026): the flow set
            // .needReplug while it waited, and nothing restored
            // .connecting when the goggles appeared — so the
            // waiting message stayed on screen for the rest of
            // the setup and the setup card (which requires
            // .connecting/.starting) never appeared, even though
            // the install was proceeding. The owner's field
            // report: "the loading logo didn't really appear —
            // this message remained there most of the time."
            if self.status == .needReplug, s != nil {
                self.setStatus(.connecting, "Found your goggles — continuing setup.")
            }
            guard let serial = s, !serial.isEmpty else {
                self.setStatus(.error, "Goggles did not show up in adb mode. Check the data cable and that the goggles are on and awake, then tap Connect again.")
                return
            }
            // Re-arm here (QA, Dec 8, 2026): the needReplug wait
            // clears the setup presentation, which retires the
            // loop armed at Connect — this restarts the watch for
            // the confirmed phase, the window it exists to judge.
            self.armSetupWatchdog()
            self.onMain {
                self.serial = serial
                self.sessionLive = true
                self.setupPresenceConfirmed = true
                self.setupClockStart = Date()
            }
            self.say("Goggles in adb: \(serial)")

            // Are the natartos mods already injected into the goggles UI process?
            let (code, _) = self.run(self.adbPath, ["-s", serial, "shell",
                "grep -q natartos_loader /proc/$(pidof dji_glasses)/maps"], env: self.gogglesEnv(serial))
            let modsRunning = code == 0

            // DL-003 firmware policy, enforced at the last responsible
            // moment: after the firmware is known (the toolya handshake
            // above is what identifies it) and before the mods are
            // started. Starting the mods is the device-modifying step;
            // nothing before this point installs or changes anything
            // that survives a reboot. An unsupported version is blocked
            // outright. An unidentified version is blocked too when the
            // mods are not running yet — but when a previous session
            // already started them, streaming changes nothing further
            // on the device, so it may proceed and says so in the log.
            switch self.firmwareVerdict {
            case .unsupported:
                self.setStatus(.error, "These goggles run firmware \(self.firmware), which DayLink has not tested. DayLink supports firmware \(Self.supportedFirmware.sorted().joined(separator: ", ")) and will not start the mods on an untested version. Nothing was changed on the goggles.")
                self.sayError("Connect blocked by the firmware policy: \(self.firmware) is not a supported version.")
                return
            case .unknown where !modsRunning:
                self.setStatus(.error, "DayLink could not identify the goggles' firmware, and the mods are not running yet. To keep the goggles safe, DayLink will not start the mods on an unidentified version. Power the goggles off and back on, then tap Connect again — a fresh connection identifies the firmware first.")
                self.sayError("Connect blocked by the firmware policy: firmware unidentified and the mods are not running.")
                return
            case .unknown:
                self.say("Firmware not identified this session; the mods are already running from an earlier session, so streaming may proceed. No new device changes will be made.")
            case .supported:
                self.say("Firmware \(self.firmware): supported.")
            }

            if self.connectCancelled {
                if !self.setupInterruptedDeclared {
                    self.setStatus(.disconnected, "Connection cancelled.")
                    self.say("Connect cancelled by the user.")
                }
                return
            }

            self.setupPhase("Preparing the goggles…", 0.2)

            if !modsRunning {
                self.say("Starting natartos mods (goggles screen will blink)...")
                self.setupPhase("Setting up DayLink on the goggles…", 0.35)
                self.inModsInstall = true
                let (_, out) = self.run(self.toolya, ["natartos", "start"], env: self.gogglesEnv(serial), timeout: 60)
                for l in out.split(separator: "\n") { self.say(String(l)) }
                // Tier 1 (Dec 2, 2026): the fixed 6-second sleep this
                // replaces — inherited from the original launcher —
                // checked nothing when it ended. Poll instead: the
                // stream starts as soon as the loader is actually
                // mapped and the goggles answer adb (two consecutive
                // passes, ~15 s ceiling), and a device that dropped
                // off USB during the mods start is caught here rather
                // than racing the bridge launch.
                // Fresh-start extension (Dec 8, 2026): when the
                // start output shows the SELinux step ran (the
                // goggles had been off; SELinux not already
                // permissive), toolya's run ends early when the
                // goggles drop USB for that step, while the
                // goggles-side sequence — stop dji_glasses,
                // inject, a 12-second startup wait — still needs
                // ~20 s before this poll can pass. The flat ~15 s
                // window expired just before it landed in both of
                // the owner's Dec 8 evening sessions (17:49 and
                // 17:53, first connects after his power-cycle
                // test), so the app warned and launched on faith.
                // That path gets ~50 s; the warm path keeps ~15 s.
                let freshStart = !out.contains("already Permissive")
                let pollSeconds = freshStart ? 50 : 15
                let pollRounds = freshStart ? 75 : 30
                var modsReady = false
                var deviceGone = false
                var passes = 0
                for _ in 0..<pollRounds {
                    if self.connectCancelled { break }
                    let (c, _) = self.run(self.adbPath, ["-s", serial, "shell",
                        "grep -q natartos_loader /proc/$(pidof dji_glasses)/maps"], env: self.gogglesEnv(serial))
                    let stillThere = self.findSerial() == serial
                    if c == 0 && stillThere {
                        passes += 1
                        if passes >= 2 { modsReady = true; break }
                    } else {
                        passes = 0
                        deviceGone = !stillThere
                    }
                    Thread.sleep(forTimeInterval: 0.5)
                }
                self.inModsInstall = false
                if !self.connectCancelled {
                    if modsReady {
                        self.say("Mods confirmed running and the goggles are answering.")
                        self.setupPhase("Finishing setup…", 0.75)
                    } else if deviceGone {
                        self.setStatus(.error, "The goggles dropped off USB while the mods were starting. Check the cable, wake the goggles, then tap Connect again.")
                        self.sayError("The goggles dropped off USB during the mods start — the stream was not launched.")
                        self.noteSetupInterrupted()
                        return
                    } else {
                        self.say("WARNING: the mods did not confirm within \(pollSeconds) seconds; continuing — the stream's own readiness check will judge.")
                    }
                }
            } else {
                self.say("Mods already running.")
                self.setupPhase("Goggles already set up.", 0.8)
            }

            if self.connectCancelled {
                if !self.setupInterruptedDeclared {
                    self.setStatus(.disconnected, "Connection cancelled.")
                    self.say("Connect cancelled by the user.")
                }
                return
            }

            self.setupPhase("Starting the stream…", 0.9)
            self.startStream(serial: serial, appMode: appMode, appName: appName, frameRate: frameRate, gen: gen)
        }
    }

    // DL-007: the detail text shown once streaming is verified by
    // actual LIVE frames, and the deadline that turns a silent live
    // phase into a reported failure instead of an endless "starting".
    // Reconstruction fix (Dec 6, 2026): the 20-second watchdog is NOT
    // armed at stream-process launch. The fork's own machinery
    // (bridge settle, the splash's 5-second minimum hold, the handover
    // and the startup ack gate) deliberately spends much of that
    // budget before live frames can possibly be confirmed, so a
    // launch-armed clock raced delays the same build introduced —
    // and killed a working session on Dec 2 (session #4). The
    // watchdog arms only when live frames become possible: when the
    // sender logs the takeover line ("splash: live stream taking
    // over on a fresh connection"), detected in handleStreamLine.
    private var streamingDetail = ""
    private var streamWatchdog: DispatchWorkItem?
    private var noFramesWatchdogArmed = false
    // The current stream process and its source, recorded
    // synchronously at launch (streamProcess itself is assigned on
    // the main queue) so the takeover handler can arm the watchdog
    // against exactly this session's process and source.
    private var activeStreamProcess: Process?
    private var activeStreamSource: (appMode: Bool, appName: String) = (false, "")
    // §11: raw stream output is reassembled here before decoding, so a
    // line (or a UTF-8 character) split across two pipe reads is not
    // mangled or lost.
    private var streamLineBuffer = Data()

    // Log the picked app's largest window at stream start
    // (Dec 8, 2026). The capture itself is the sender's job:
    // bin/sckwin grabs the window itself, and its own log line
    // names the window it took. This lookup exists so the app's
    // session log records the pick — and warns early when the
    // picked app has no window on the main display. (An earlier
    // build resolved a --crop rect here and the sender cropped
    // the display frame to it; a resized rectangle of the
    // desktop is not the window, and the owner rejected it.
    // The crop code is gone; the sender's --crop flag remains
    // for manual use only.)
    private func noteAppWindow(appName name: String) {
        guard !name.isEmpty else { return }
        let display = CGDisplayBounds(CGMainDisplayID())
        guard display.width > 0, display.height > 0,
              let list = CGWindowListCopyWindowInfo([.excludeDesktopElements],
                                                    kCGNullWindowID) as? [[String: Any]] else { return }
        var best: CGRect? = nil
        var bestArea: CGFloat = 0
        for w in list {
            guard let owner = w[kCGWindowOwnerName as String] as? String,
                  owner.caseInsensitiveCompare(name) == .orderedSame,
                  (w[kCGWindowLayer as String] as? Int) == 0,
                  let bd = w[kCGWindowBounds as String] as? [String: Any],
                  let bx = bd["X"] as? CGFloat, let by = bd["Y"] as? CGFloat,
                  let bw = bd["Width"] as? CGFloat, let bh = bd["Height"] as? CGFloat
            else { continue }
            let clipped = CGRect(x: bx, y: by, width: bw, height: bh).intersection(display)
            guard !clipped.isNull, clipped.width >= 16, clipped.height >= 16 else { continue }
            let area = clipped.width * clipped.height
            if area > bestArea { bestArea = area; best = clipped }
        }
        guard let rect = best else {
            say("App window: no window of \(name) found on the main display.")
            return
        }
        say("App window: \(name) window \(Int(rect.width))x\(Int(rect.height)) pt at \(Int(rect.minX)),\(Int(rect.minY)) — the capture tool grabs this window itself.")
    }

    private func startStream(serial: String, appMode: Bool, appName: String, frameRate: Int, gen: Int) {
        // Never launch for an attempt that has been cancelled,
        // interrupted, or superseded (QA, Dec 8, 2026): the setup
        // watchdog can declare after the flow's last cancellation
        // check, and this is the final gate before the sender
        // starts.
        guard gen == sessionGeneration, !connectCancelled, !setupInterruptedDeclared else {
            say("Stream launch skipped — the attempt was cancelled or interrupted before the sender started.")
            return
        }
        let mbit = frameRate * 2 / 5
        var args = ["-I", "-u", "scripts/eyepiece.py", "--start-bridge", "--bridge-opts=-b",
                    "--fps", String(frameRate), "--mbit", String(mbit)]
        // Dec 8, 2026 determination: on Brock's Mac the sckenc capture
        // path starves (no frames after the first, in DayLink and in
        // pristine upstream alike), while the sckcap + ffmpeg x264 path
        // streams at full rate on the same machine, display and goggles.
        // The live stream therefore uses --x264. (Dec 8, 2026, later:
        // the sender now runs its splash phase on the x264 path too —
        // the logo while capture spins up, the switching card on a
        // --switching launch — and prints the takeover line at the
        // handover, so the DL-007 watchdog arms on this path again.
        // (The retired splash-only launch never got --x264: it ran
        // no encoder at all.)
        args += ["--x264"]
        if nextLaunchSwitching {
            args += ["--switching"]
            nextLaunchSwitching = false
        }
        if virtualMode { args += ["--virtual"] }
        if appMode {
            let name = appName.trimmingCharacters(in: .whitespaces)
            if !name.isEmpty { args += ["--app", name] }
            // Window mode (Dec 8, 2026): the app only names the
            // app — the sender's bin/sckwin grabs that app's
            // window itself (see noteAppWindow).
            noteAppWindow(appName: name)
        }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: pythonPath)
        p.arguments = args
        p.currentDirectoryURL = URL(fileURLWithPath: engine)
        var env = baseEnv
        for (k, v) in gogglesEnv(serial) { env[k] = v }
        env["SCKENC_STATS"] = "1" // encoder prints new-vs-repeat frame counts; parsed below
        p.environment = env
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        streamLineBuffer = Data()
        captureDenied = false
        noWindow = false
        windowNotice = nil
        windowNoticeBlocked = false
        pipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
            guard let self else { return }
            guard gen == self.sessionGeneration else { return } // stale stream from an older session
            let data = handle.availableData
            guard !data.isEmpty else { return }
            // Reassemble at the byte level: split on \n in the raw data
            // and decode only complete lines, so a UTF-8 character cut
            // in half by the pipe is put back together first (§11).
            self.streamLineBuffer.append(data)
            while let nl = self.streamLineBuffer.firstIndex(of: 0x0A) {
                let lineData = self.streamLineBuffer.subdata(in: 0..<nl)
                self.streamLineBuffer.removeSubrange(0...nl)
                if let line = String(data: lineData, encoding: .utf8) { self.handleStreamLine(line) }
            }
            // A pathological line with no newline must not grow the
            // buffer without bound; flush it as-is.
            if self.streamLineBuffer.count > 65_536 {
                if let line = String(data: self.streamLineBuffer, encoding: .utf8) { self.handleStreamLine(line) }
                self.streamLineBuffer = Data()
            }
        }
        p.terminationHandler = { [weak self] _ in
            guard let self else { return }
            self.onMain {
                // Only the current stream's ending may touch the UI. A
                // stale process ending after a newer session started
                // must not clear the new session's state (DL-006).
                guard self.streamProcess === p else { return }
                self.streamWatchdog?.cancel()
                self.streamWatchdog = nil
                self.noFramesWatchdogArmed = false
                if self.activeStreamProcess === p { self.activeStreamProcess = nil }
                self.streamProcess = nil
                // A stream that ends before promotion ends the
                // setup with it (QA, Dec 8, 2026): clear the setup
                // presentation and disarm the setup watchdog, or
                // it keeps judging a session that is already over.
                self.inConnectSetup = false
                self.disarmSetupWatchdog()
                let wasActive = self.status == .streaming || self.status == .starting
                if wasActive && !self.setupInterruptedDeclared {
                    self.status = .disconnected
                    self.detail = "Stream stopped."
                    self.fps = "-"; self.rtt = "-"; self.decode = "-"; self.queueDrop = "-"; self.uniqueFps = "-"
                    if !self.noWindow {
                        self.windowNotice = nil
                        self.windowNoticeBlocked = false
                    }
                }
                self.say("Stream process ended.")
                self.allowSleep()
                if wasActive && self.captureDenied {
                    self.captureDenied = false
                    self.suppressAutoReconnect = true
                    self.status = .error
                    self.detail = "macOS refused the capture even though the checklist showed Screen Recording on, so DayLink did not keep retrying. Quit DayLink, check its switch in System Settings → Privacy & Security → Screen Recording, then reopen DayLink and tap Connect."
                    self.sayError("Capture denied by macOS (-3801): a Screen Recording grant state, not a dropped connection — auto-reconnect skipped.")
                }
                if wasActive && self.noWindow {
                    self.noWindow = false
                    self.windowNoticeBlocked = true // the notice card stays up in its blocked wording (the wasActive reset above cleared it; this branch runs after and re-presents it)
                    if self.windowNotice == nil { self.windowNotice = "the picked app" }
                    self.suppressAutoReconnect = true
                    self.status = .error
                    self.detail = "The picked app has no window DayLink can capture — if it is minimized, un-minimize it (or click its Dock icon), then tap Connect. DayLink did not keep retrying."
                    self.sayError("No capturable window for the picked app (minimized or hidden windows are invisible to capture) — auto-reconnect skipped.")
                }
                // Auto-reconnect (Dec 2, 2026): a stream that ended
                // on its own — cable pulled, goggles hiccup — gets
                // up to 2 automatic retries with the session's own
                // settings. User stops, quits, reboots and the
                // no-frames watchdog all set their flags first and
                // never land here.
                if wasActive && !self.userInitiatedStop && !self.suppressAutoReconnect && !self.setupInterruptedDeclared,
                   self.autoReconnectsLeft > 0, let settings = self.lastConnectSettings {
                    self.autoReconnectsLeft -= 1
                    let attempt = 2 - self.autoReconnectsLeft
                    self.status = .connecting
                    self.detail = "The connection dropped, so DayLink is reconnecting on its own (attempt \(attempt) of 2). Tap Stop to give up."
                    self.say("Stream ended unexpectedly — auto-reconnect attempt \(attempt) of 2 in 3 seconds.")
                    DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in
                        guard let self, !self.userInitiatedStop, !self.suppressAutoReconnect, !self.setupInterruptedDeclared, !self.connectCancelled, self.streamProcess == nil else { return }
                        self.connect(appMode: settings.appMode, appName: settings.appName, frameRate: settings.frameRate, auto: true)
                    }
                }
            }
        }
        do {
            try p.run()
            // Recorded synchronously (not in the onMain below) so the
            // takeover line, whenever it arrives, arms the DL-007
            // watchdog against this exact process and source.
            activeStreamProcess = p
            activeStreamSource = (appMode, appName)
            // Post-launch recheck (QA, Dec 8, 2026): if the
            // attempt was cancelled, interrupted, or superseded
            // while the sender was starting, stop it now rather
            // than letting it stream into a dead attempt.
            if gen != sessionGeneration || connectCancelled || setupInterruptedDeclared {
                say("Stream launched into a cancelled or interrupted attempt — stopping it immediately.")
                p.interrupt()
                return
            }
            noFramesWatchdogArmed = false
            streamWatchdog?.cancel()
            streamWatchdog = nil
            onMain {
                self.streamProcess = p
                self.streamingDetail = appMode ? "Streaming one app window to the goggles." : "Streaming the full screen to the goggles."
            }
            // DL-007: a launched process is not a stream. The status is
            // Starting until a stats line proves LIVE frames — live
            // AUs sent (sent > 0) AND frames shown (shown > 0);
            // parseStats promotes it. Shown alone counts the splash
            // logo and must never promote (Dec 6, 2026 trap).
            // The no-frames watchdog is deliberately NOT armed here:
            // it arms at the live takeover (see armNoFramesWatchdog),
            // the first moment live frames are possible.
            setStatus(.starting, appMode
                ? "Starting the stream — DayLink brings \(appName) to the front itself once live video is confirmed, so no click is needed. Keep the game running; most games pause when they are closed or minimized, and a paused game sends no frames."
                : "Starting the stream — waiting for the first live frames from the goggles...")
            say("Stream process launched (streaming session #\(gen)). Streaming is reported only once live frames are confirmed (sent AUs flowing and frames shown — the splash logo alone never counts).")
            preventSleep()
        } catch {
            setStatus(.error, "Could not start the stream: \(error.localizedDescription)")
        }
    }

    // DL-007 watchdog, reconstruction form (Dec 6, 2026): armed ONLY
    // when the sender reports the live takeover — the line
    // "splash: live stream taking over on a fresh connection", which
    // eyepiece.py prints from its handover, the first moment live
    // frames can flow. From arming, 20 seconds without a live stats
    // line (promotion) stops the session with the named DL-007 error
    // and suppresses auto-reconnect for that session. Before the
    // takeover there is no FRAMES deadline: the splash phase's own
    // delays (settle, 5-second hold, ack gate) are the build's, and
    // frame flow is judged by the sender's own failure lines, not
    // by a clock racing them. The one pre-takeover clock is the
    // setup watchdog's (divergence 31): it judges device PRESENCE
    // (gone 6 s, or setup past 120 s), never frame flow, and the
    // two watchdogs hand off at the takeover line.
    private func armNoFramesWatchdog() {
        guard !noFramesWatchdogArmed, let p = activeStreamProcess else { return }
        noFramesWatchdogArmed = true
        let appMode = activeStreamSource.appMode
        let appName = activeStreamSource.appName
        let watchdog = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.onMain {
                guard self.status == .starting, self.streamProcess === p else { return }
                self.status = .error
                self.detail = appMode
                    ? "Live video took over in the goggles, but no live frames were confirmed within 20 seconds, so the session was stopped (DL-007). If \(appName) closed, minimized or paused itself, that's the likely cause. Tap Connect to try again."
                    : "Live video took over in the goggles, but no live frames were confirmed within 20 seconds, so the session was stopped (DL-007). The engine's own words are in the log below. Check the cable, then tap Connect again."
                self.sayError("DL-007: no live frames within 20 seconds of the live takeover — stopping the session.")
                self.suppressAutoReconnect = true
                p.interrupt()
            }
        }
        streamWatchdog = watchdog
        DispatchQueue.global().asyncAfter(deadline: .now() + 20, execute: watchdog)
        say("DL-007 watchdog armed at the live takeover: live frames are now possible, so 20 seconds without a live stats line stops the session.")
    }

    // Focus on Connect (Dec 6, 2026): once a stream is LIVE
    // (promotion), bring the picked app to the front so the user no
    // longer has to click into the sim by hand — an unfocused game
    // pauses and sends no frames, which was a standing cause of
    // capture starvation (UPD-04). Full-screen source: no-op.
    private func activateStreamedAppIfNeeded() {
        guard let active = lastConnectSettings, active.appMode else { return }
        let name = active.appName.trimmingCharacters(in: .whitespaces)
        guard !name.isEmpty else { return }
        guard let app = NSWorkspace.shared.runningApplications.first(where: {
            $0.localizedName?.caseInsensitiveCompare(name) == .orderedSame
        }) else {
            say("Stream is live, but \(name) was not found among the running apps, so DayLink could not bring it to the front.")
            return
        }
        _ = app.activate()
        say("Stream is live — brought \(name) to the front so it has focus; no click into it needed.")
    }

    // One complete line of engine output. Only the objc duplicate-class
    // noise is dropped; everything else — warnings included — reaches
    // the log, because a warning is often the diagnosis (§11).
    private func handleStreamLine(_ line: String) {
        if line.isEmpty || line.hasPrefix("objc[") { return }
        // The bridge forwards the goggles' display-driver debug
        // output (DUSS lines) into the stream. It is voluminous —
        // a two-minute session log passed 50 KB, most of it driver
        // lines (field, Dec 4, 2026, log 150910) — and it is not
        // DayLink signal, so it stays out of the on-screen log and
        // the session log. The full record remains in the bridge's
        // own log on the goggles.
        if line.contains("DUSS") || line.contains("DISPSRVW")
            || line.contains("vsi_dec_picture") || line.contains("recycle_fb vop") { return }
        // Virtual bridge honesty marker: when the virtual endpoint
        // reports consume-only mode, its stats are synthesized, and
        // the app marks them simulated wherever they are shown.
        if virtualMode && line.contains("SIMULATED") && line.contains("consume-only") {
            onMain { self.virtualStatsSimulated = true }
        }
        // UPD-03 remainder (field, Dec 3, 2026): a capture denial
        // (-3801) is a Screen Recording grant state, not a dropped
        // connection. Remember it; the termination handler names
        // it and keeps auto-reconnect out of it.
        if line.contains("-3801") { onMain { self.captureDenied = true } }
        // Window capture (Dec 8, 2026): sckwin reports a picked app
        // with no capturable window — a minimized app's windows are
        // invisible to capture. The waiting line raises the standout
        // notice card in the status section (owner: the message has
        // to stand out, Dec 8, 2026); the final failure line is
        // remembered so the termination handler flips the card to
        // its blocked wording and keeps auto-reconnect out of it
        // (mirrors -3801 above).
        if line.contains("sckwin: no window for") {
            let waitedName = line.components(separatedBy: "no window for '").last?.components(separatedBy: "'").first
            if line.contains("yet, waiting") {
                onMain {
                    if let waitedName { self.windowNotice = waitedName }
                    self.windowNoticeBlocked = false
                }
            } else {
                onMain {
                    if let waitedName { self.windowNotice = waitedName }
                    self.noWindow = true
                }
            }
        }
        // A found window that produces no frames (minimized or
        // hidden — sckwin's 2-second check, Dec 8, 2026) raises the
        // same notice; the "no window for" lines above only cover
        // windows that were never found.
        if line.contains("sckwin: no frames from the window yet") {
            onMain {
                if self.windowNotice == nil { self.windowNotice = self.lastConnectSettings?.appName ?? "the picked app" }
                self.windowNoticeBlocked = false
            }
        }
        if line.contains("screen changes") { parseEncoderStats(line); return }
        say(line)
        // DL-007 watchdog trigger (Dec 6, 2026): the sender's
        // takeover line is the first moment live frames can flow,
        // so it — not the process launch — starts the 20-second
        // no-live-frames deadline.
        if line.contains("splash: live stream taking over on a fresh connection") {
            armNoFramesWatchdog()
            // The setup card's job ends at the takeover (Dec 8,
            // 2026): live frames flow to the goggles from this
            // line, and the status block — "Starting stream" until
            // the stats proof promotes it — is the truthful surface
            // for the last seconds. Waiting for the stats proof to
            // clear the card left the loading screen up ~6 s over
            // a picture the user could already see (session
            // 171228: takeover 17:13:15, promotion 17:13:21).
            onMain { self.inConnectSetup = false }
        }
        parseStats(line)
    }

    private func parseEncoderStats(_ line: String) {
        // sckenc: screen changes 42/s | capture 60/s repeat 40/s skipped 0/s | encoded 100/s ...
        // "capture" is the rate of NEW frames; anything above it in the stream is repeats.
        if let r = line.range(of: #"capture \d+/s"#, options: .regularExpression) {
            let v = String(line[r].dropFirst(8))
            onMain { self.uniqueFps = v }
        }
    }

    private func parseStats(_ line: String) {
        if line.contains("framebuffer unavailable") {
            onMain {
                self.fbWarning = true
                self.detail = "The bridge reports the goggles framebuffer is unavailable (fb_shared missing), so video cannot show yet. Try Disconnect & Reboot (About → Troubleshooting), then Connect again."
            }
            return
        }
        // eyepiece.py: sent 301 AU | shown 299 (100 fps) | ... rtt 12/20 ms ... decode 3.1 ms | q 0 drop 0
        if let r = line.range(of: #"\(\d+ fps\)"#, options: .regularExpression) {
            let inside = line[r].dropFirst().dropLast()
            let v = inside.split(separator: " ").first.map(String.init) ?? "-"
            onMain {
                self.fps = v
                // DL-007, reconstruction form (Dec 6, 2026): LIVE
                // frames are flowing — only now is it Streaming. The
                // stats line must prove live video: sent > 0 (the
                // sender's live-AU counter, which the splash never
                // increments) together with shown > 0. The old
                // shown-only rule promoted splash-only sessions —
                // "sent 0 AU | shown ~152" is the logo, not a stream
                // (the Dec 6 measurement trap; UPD-02's shown-0 case
                // is subsumed: shown 0 still never promotes).
                if self.status == .starting,
                   DayLinkCore.isLiveStreamStats(inStatsLine: line) {
                    self.streamWatchdog?.cancel()
                    self.status = .streaming
                    self.inConnectSetup = false
                    self.windowNotice = nil
                    self.windowNoticeBlocked = false
                    self.dismissSetupInterrupted()
                    self.detail = self.streamingDetail
                    self.say("First live frames confirmed from the goggles — live AUs are flowing and frames are being shown. Streaming.")
                    self.gaEvent("stream_start")
                    self.activateStreamedAppIfNeeded()
                }
            }
        }
        if let r = line.range(of: #"rtt \d+/\d+ ms"#, options: .regularExpression) {
            onMain { self.rtt = String(line[r].dropFirst(4)) }
        }
        if let r = line.range(of: #"decode [0-9.]+ ms"#, options: .regularExpression) {
            onMain { self.decode = String(line[r].dropFirst(7)) }
        }
        if let r = line.range(of: #"q \d+ drop \d+"#, options: .regularExpression) {
            onMain { self.queueDrop = String(line[r]) }
        }
    }

    private var activityToken: NSObjectProtocol?

    // A display or system sleep mid-flight kills the stream; hold both off
    // while streaming through Foundation's activity API, and release the
    // moment the stream process ends, however it ends. (The IOKit power
    // assertions this replaced are not exposed to Swift by this SDK.)
    private func preventSleep() {
        guard activityToken == nil else { return }
        activityToken = ProcessInfo.processInfo.beginActivity(
            options: [.idleDisplaySleepDisabled, .idleSystemSleepDisabled],
            reason: "DayLink is streaming to the goggles")
        say("Keeping the Mac awake while streaming.")
    }

    private func allowSleep() {
        guard let token = activityToken else { return }
        ProcessInfo.processInfo.endActivity(token)
        activityToken = nil
    }

    func stopStream() {
        userInitiatedStop = true
        disarmSetupWatchdog()
        // Stop during a connection attempt cancels the attempt at its
        // next checkpoint instead of doing nothing (DL-006).
        if busy, streamProcess == nil {
            connectCancelled = true
            say("Stop tapped while connecting — cancelling the connection attempt.")
            return
        }
        guard let p = streamProcess, p.isRunning else { return }
        say("Stop tapped. Stopping the stream (mods and adb stay on).")
        p.interrupt() // SIGINT: eyepiece.py finally-block kills the encoder and the bridge
    }

    // Source switching while connected (approved Dec 6, 2026): the
    // source tiles and the app picker stay live while a stream is
    // starting or streaming. A pick is committed here, from both the
    // Full Screen tile and the app picker's rows:
    //   - Not streaming: it is the ordinary selection change the
    //     tiles have always made.
    //   - Streaming/starting with the SAME source as the running
    //     session (compared against lastConnectSettings, the
    //     session's truth — not the published selection): a no-op,
    //     the stream is left running untouched.
    //   - Streaming/starting with a DIFFERENT source: only the
    //     stream process restarts, with the new source and the
    //     session's other settings unchanged. It reuses stopStream's
    //     semantics — the SIGINT below is the same stop, so the mods
    //     and adb stay up — and then the ordinary connect path,
    //     which re-checks the (already running) mods and launches
    //     the new stream. Auto-reconnect is suppressed for the old
    //     process first, so its ending can never race the restart.
    func applySourcePick(appMode newMode: Bool, appName newName: String) {
        let live = status == .streaming || status == .starting
        appMode = newMode
        if newMode { appName = newName }
        guard live, let active = lastConnectSettings else { return }
        let same = active.appMode == newMode
            && (!newMode || active.appName.trimmingCharacters(in: .whitespaces)
                .caseInsensitiveCompare(newName.trimmingCharacters(in: .whitespaces)) == .orderedSame)
        if same {
            say("Source pick matches the source already streaming — the stream was left running.")
            return
        }
        say("Source changed while \(status == .streaming ? "streaming" : "starting") — restarting only the stream with the new source. The mods and adb stay on.")
        userInitiatedStop = true
        suppressAutoReconnect = true
        nextLaunchSwitching = true
        streamWatchdog?.cancel()
        // streamProcess is assigned on the main queue and can lag a
        // just-launched process; activeStreamProcess is the
        // synchronous record, so interrupt whichever is at hand.
        if let p = streamProcess ?? activeStreamProcess, p.isRunning { p.interrupt() }
        let settings = (appMode: newMode, appName: newName, frameRate: frameRate)
        // A beat for the old sender to release the bridge before the
        // new launch; if it is still exiting after that, one more.
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in
            guard let self else { return }
            if let p = self.streamProcess, p.isRunning {
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in
                    self?.connect(appMode: settings.appMode, appName: settings.appName, frameRate: settings.frameRate)
                }
                return
            }
            self.connect(appMode: settings.appMode, appName: settings.appName, frameRate: settings.frameRate)
        }
    }

    // Every descendant of a process, itself included, from one sysctl
    // snapshot of the process table. The snapshot must be taken BEFORE
    // the leader is signalled: once it dies, its children are
    // reparented to launchd and the family can no longer be traced.
    private func processTree(of root: pid_t) -> [pid_t] {
        var mib: [Int32] = [CTL_KERN, KERN_PROC, KERN_PROC_ALL, 0]
        var size = 0
        guard sysctl(&mib, u_int(mib.count), nil, &size, nil, 0) == 0, size > 0 else { return [root] }
        var procs = [kinfo_proc](repeating: kinfo_proc(), count: size / MemoryLayout<kinfo_proc>.stride)
        guard sysctl(&mib, u_int(mib.count), &procs, &size, nil, 0) == 0 else { return [root] }
        var children: [pid_t: [pid_t]] = [:]
        for kp in procs.prefix(min(procs.count, size / MemoryLayout<kinfo_proc>.stride)) {
            let pid = kp.kp_proc.p_pid
            if pid > 0 { children[kp.kp_eproc.e_ppid, default: []].append(pid) }
        }
        var tree: [pid_t] = []
        var stack: [pid_t] = [root]
        while let cur = stack.popLast() {
            tree.append(cur)
            stack.append(contentsOf: children[cur] ?? [])
        }
        return tree
    }

    // End a spawned process and everything it spawned. The polite
    // signal goes first (the stream sender's SIGINT path sends the
    // bridge its QUIT and stops the encoder), then a bounded wait,
    // SIGTERM, and finally SIGKILL for the whole family captured in
    // the snapshot — grandchildren like the encoder (sckenc, a child
    // of the sender) cannot outlive the app. Foundation's Process
    // offers no process-group control and macOS ships no setsid(1),
    // so the family snapshot is how the group kill is done here.
    private func endProcessTree(_ p: Process?, firstSignal: Int32, grace: TimeInterval) {
        guard let p = p, p.processIdentifier > 0 else { return }
        let pid = p.processIdentifier
        let tree = processTree(of: pid)
        if p.isRunning { kill(pid, firstSignal) }
        let firstDeadline = Date().addingTimeInterval(grace)
        while p.isRunning && Date() < firstDeadline { Thread.sleep(forTimeInterval: 0.05) }
        if p.isRunning {
            p.terminate()
            let termDeadline = Date().addingTimeInterval(0.5)
            while p.isRunning && Date() < termDeadline { Thread.sleep(forTimeInterval: 0.05) }
        }
        for member in tree { kill(member, SIGKILL) }
    }

    // Called once as the app quits (window close or Cmd+Q): everything
    // the app started ends with it — the stream sender and its
    // encoder, the early splash, the virtual bridge, any tool call
    // still in flight, and the adb server the app's checks and Connect
    // started (owner, Dec 5, 2026: "whatever to close or to end when
    // we exit the app"). The Stop button is different and unchanged:
    // it ends the stream only, and the mods and adb stay on. Every
    // step here is bounded, so quitting can never hang on a stuck
    // helper, and applicationWillTerminate always returns.
    func shutdownForQuit() {
        userInitiatedStop = true
        connectCancelled = true
        disarmSetupWatchdog()
        dismissSetupInterrupted()
        grantWatchTimer?.invalidate()
        grantWatchTimer = nil
        streamWatchdog?.cancel()
        say("DayLink is quitting — stopping everything it started.")
        // Stream sender first: SIGINT lets it close the bridge and
        // stop the encoder politely; the tree kill behind it makes
        // sure the encoder cannot outlive us if it ignores the ask.
        if let p = streamProcess ?? activeStreamProcess {
            streamProcess = nil
            endProcessTree(p, firstSignal: SIGINT, grace: 2)
        }
        let bridge = virtualBridgeOurs ? virtualBridgeProcess : nil
        virtualBridgeProcess = nil
        virtualBridgeOurs = false
        if let bridge {
            endProcessTree(bridge, firstSignal: SIGTERM, grace: 1)
        }
        // A tool call (toolya/adb during Connect or the launch checks)
        // can still be in flight on the work queue; end it too.
        activeRunLock.lock()
        let inFlight = Array(activeRunProcesses.values)
        activeRunLock.unlock()
        for p in inFlight where p.isRunning {
            endProcessTree(p, firstSignal: SIGTERM, grace: 1)
        }
        // Last, the adb server: the app's own adb started it, so the
        // app stops it on the way out. Run directly — not through
        // run(), which is itself being torn down — with a hard cap.
        if FileManager.default.isExecutableFile(atPath: adbPath) {
            let adb = Process()
            adb.executableURL = URL(fileURLWithPath: adbPath)
            adb.arguments = ["kill-server"]
            adb.environment = baseEnv
            adb.standardOutput = FileHandle.nullDevice
            adb.standardError = FileHandle.nullDevice
            if (try? adb.run()) != nil {
                let deadline = Date().addingTimeInterval(2)
                while adb.isRunning && Date() < deadline { Thread.sleep(forTimeInterval: 0.05) }
                if adb.isRunning { kill(adb.processIdentifier, SIGKILL) }
                say("adb server stopped.")
            }
        }
    }

    func disconnectAndReboot() {
        guard !busy else { return }
        busy = true
        work.async { [weak self] in
            guard let self else { return }
            defer { self.busy = false }
            self.userInitiatedStop = true
            self.dismissSetupInterrupted()
            // The reboot ends this unit's session (audit, Dec 9,
            // 2026): its firmware reading must not carry over to
            // whatever connects next.
            self.onMain { self.firmware = "" }
            let s = self.serial.isEmpty ? (self.findSerial() ?? "") : self.serial
            if let p = self.streamProcess, p.isRunning {
                self.say("Disconnect tapped. Stopping the stream first...")
                p.interrupt()
                Thread.sleep(forTimeInterval: 2)
            }
            guard !s.isEmpty else {
                self.setStatus(.disconnected, "Goggles are not in adb, so the Mac cannot reboot them. Power them off and on by hand if you want a full reset.")
                return
            }
            self.setStatus(.rebooting, "Rebooting the goggles back to stock...")
            self.say("Sending adb reboot to \(s)...")
            // DL-009: verification is about THIS device and about what
            // actually happened. The command's own result is recorded;
            // disappearance is checked for this serial specifically; and
            // "adb stopped answering" is reported as its own outcome —
            // the reboot may well have happened, but DayLink could not
            // watch it finish, and says so instead of guessing.
            let (rcode, rout) = self.run(self.adbPath, ["-s", s, "reboot"])
            if rcode != 0 { self.say("adb reboot returned exit \(rcode): \(rout)") }
            var vanished = false
            var adbSilent = false
            for _ in 0..<30 {
                let (_, out) = self.run(self.adbPath, ["devices", "-l"])
                if !out.contains("List of devices") { adbSilent = true; break }
                let present = out.split(separator: "\n").contains { $0.split(separator: " ").first == Substring(s) }
                if !present { vanished = true; break }
                Thread.sleep(forTimeInterval: 1)
            }
            if vanished {
                self.onMain { self.serial = ""; self.fbWarning = false; self.sessionLive = false }
                self.setStatus(.disconnected, "Disconnected. The goggles left adb after the reboot: adb, root and the running mods are off until the next Connect. The mod files stay installed on the goggles until the uninstaller removes them.")
                self.say("Goggles rebooted and left adb. Session closed.")
            } else if adbSilent {
                self.setStatus(.error, "The reboot command was sent, but adb stopped answering, so DayLink cannot verify the goggles finished rebooting. If the goggles show their normal view, the reboot happened. The session is left marked active because its state is unverified.")
                self.sayWarn("Reboot sent; adb went silent during verification — outcome unverified.")
            } else {
                self.setStatus(.error, "The reboot command was sent, but the goggles still show in adb. Unplug the cable and power the goggles off and on, and they will be back to stock.")
                self.say("Reboot sent, but the goggles are still in adb after 30 seconds.")
            }
        }
    }
}

/// Keeps the app window fully on screen (owner report, Dec 3,
/// 2026: the window could open with its top off the screen). If the
/// window extends past the visible frame of the screen it sits on,
/// it is shrunk and moved to fit. Fitting the window's height
/// exactly to its content is the scene's job (the window is
/// content-sized and not resizable — see the scene in
/// GogglesLinkApp).
private final class WindowFitView: NSView {
    static weak var active: WindowFitView?
    private var lastContentSize: CGSize = .zero
    private var backstop: Timer?

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        backstop?.invalidate()
        backstop = nil
        guard window != nil else { return }
        // Redesign (SPEC.md §7): the main window runs dark and
        // transparent, so the dark vibrancy behind the content
        // (DarkVibrancy in ContentView) can show through and the
        // panels read as glass over the desktop. Only this
        // window is touched — the picker and About sheets are
        // separate windows and keep their approved light design
        // (Dec 8, 2026).
        if let window {
            window.appearance = NSAppearance(named: .darkAqua)
            window.isOpaque = false
            window.backgroundColor = .clear
        }
        WindowFitView.active = self
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [weak self] in self?.fit() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.8) { [weak self] in self?.fit() }
        // Backstop: re-apply the last measured content size once
        // a second. It no-ops while the window already matches,
        // so it costs nothing; it exists so a size the framework
        // asserted on its own can never strand the window at the
        // wrong height again.
        backstop = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.applyContentSize(log: false)
        }
    }

    // The root stack measures itself (a GeometryReader background
    // in ContentView) and reports its true size here whenever it
    // changes. That report is the one measurement that cannot
    // lie: the stack sits in the window at its ideal size
    // whatever the window's size is, so its measured size is
    // exactly the size the window should be. (The timer this
    // replaces compared the window against the hosting view's
    // fitting size, which simply follows the window itself, so
    // it never saw a difference: the window grew for tall states
    // and never contracted back, leaving the stack centered in
    // the slack -- measured Dec 8, 2026 at ~116 pt top and
    // bottom against 16 pt sides in the streaming state.)
    func contentSizeChanged(_ size: CGSize) {
        lastContentSize = size
        applyContentSize(log: true)
    }

    private var lastAppliedTarget: CGSize = .zero

    private func applyContentSize(log: Bool) {
        guard let window = window, !window.styleMask.contains(.fullScreen), !window.isMiniaturized,
              lastContentSize.height > 0, let host = window.contentView else { return }
        // The stack lives in the window's SAFE AREA, not its full
        // content area: the title bar takes its height out of the
        // content area before the stack is laid out. The window's
        // content must therefore be the measured stack PLUS the
        // safe-area insets -- setting it to the measured size
        // alone left the window exactly one title bar short, and
        // the stack overflowed its area evenly at both ends
        // (owner's screenshot, Dec 8, 2026: content pressed
        // against the top and bottom edges, padding gone). The
        // framework's own sizing accounts for the insets; this
        // now matches its accounting exactly.
        let insets = host.safeAreaInsets
        let target = CGSize(width: lastContentSize.width + insets.left + insets.right,
                            height: lastContentSize.height + insets.top + insets.bottom)
        let current = host.frame.size
        if abs(target.height - current.height) < 1 && abs(target.width - current.width) < 1 { return }
        var f = window.frame
        // Keep the top-left corner where it is: the window grows
        // downward and contracts back up from its top edge.
        let newHeight = f.height + (target.height - current.height)
        let newWidth = f.width + (target.width - current.width)
        f.origin.y -= (newHeight - f.height)
        f.size = NSSize(width: newWidth, height: newHeight)
        if let visible = (window.screen ?? NSScreen.main)?.visibleFrame {
            if f.maxY > visible.maxY { f.origin.y = visible.maxY - f.height }
            if f.minY < visible.minY { f.origin.y = visible.minY }
            if f.maxX > visible.maxX { f.origin.x = visible.maxX - f.width }
            if f.minX < visible.minX { f.origin.x = visible.minX }
        }
        window.setFrame(f, display: true)
        // Log a size once, when it is first applied; a repeat of
        // the same target (the backstop re-applying, or the
        // framework and this fitter trading the same correction)
        // stays silent, so the log shows state changes, not the
        // fight -- the first version of this fitter logged every
        // application and flooded the session log at layout
        // frequency (field log, Dec 8, 2026, session 190031).
        if log && target != lastAppliedTarget {
            GogglesManager.active?.say("Window adjusted: content \(Int(lastContentSize.width))x\(Int(lastContentSize.height)), window content set to \(Int(target.width))x\(Int(target.height)).")
        }
        lastAppliedTarget = target
    }

    private func fit() {
        guard let window = window, let screen = window.screen ?? NSScreen.main else { return }
        // The window is not user-resizable (owner's call, Dec 8,
        // 2026): the scene declares it content-sized, and this
        // pass -- which runs just after the window appears --
        // removes the flag again in case the framework restored
        // it, so no drag can resize the window at all.
        if window.styleMask.contains(.resizable) { window.styleMask.remove(.resizable) }
        let visible = screen.visibleFrame
        var f = window.frame
        if f.height > visible.height { f.size.height = visible.height }
        if f.width > visible.width { f.size.width = visible.width }
        if f.maxY > visible.maxY { f.origin.y = visible.maxY - f.height }
        if f.minY < visible.minY { f.origin.y = visible.minY }
        if f.maxX > visible.maxX { f.origin.x = visible.maxX - f.width }
        if f.minX < visible.minX { f.origin.x = visible.minX }
        if f != window.frame { window.setFrame(f, display: true) }
        applyContentSize(log: true)
    }
}
private struct WindowFit: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView { WindowFitView() }
    func updateNSView(_ nsView: NSView, context: Context) {}
}

/// Platform dark vibrancy behind the main window's content
/// (SPEC.md §7): an NSVisualEffectView in behind-window mode
/// with a dark appearance, so the window's panels read as glass
/// over the desktop, as the approved mockup shows. The window
/// itself is made transparent in WindowFitView. Main window
/// only — the sheets keep their light design.
private struct DarkVibrancy: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let v = NSVisualEffectView()
        v.material = .underWindowBackground
        v.blendingMode = .behindWindow
        v.state = .active
        v.appearance = NSAppearance(named: .darkAqua)
        return v
    }
    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {}
}

/// The Connect gradient (SPEC.md §2.2): brand blue at the top
/// to navy at the bottom; pressed darkens a step toward navy;
/// disabled falls to the disabled surface with a faint label.
/// Used by the Connect button and by the Preview-ended
/// banner's "Get the current version" button.
private struct ConnectButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        ConnectButtonBody(configuration: configuration)
    }

    private struct ConnectButtonBody: View {
        let configuration: ButtonStyleConfiguration
        @Environment(\.isEnabled) private var isEnabled

        var body: some View {
            configuration.label
                .foregroundColor(isEnabled ? .white : dlTextFaint)
                .background(
                    RoundedRectangle(cornerRadius: 8)
                        .fill(isEnabled
                              ? LinearGradient(colors: [dlBlue, dlNavy], startPoint: .top, endPoint: .bottom)
                              : LinearGradient(colors: [dlSurfaceDisabled, dlSurfaceDisabled], startPoint: .top, endPoint: .bottom))
                        .opacity(configuration.isPressed ? 0.82 : 1)
                )
        }
    }
}

struct ContentView: View {
    @EnvironmentObject var mgr: GogglesManager

    // Main-window materials (GUI redesign, SPEC.md §2/§7): the
    // shared dl* tokens at the top of the file. `accent` keeps
    // its name because the (light, unchanged) sheets use it for
    // their brand-blue actions — the value is now the exact site
    // blue. `panel` is the Mac card fill: white at 5% over the
    // window's dark vibrancy (retuned from the shipped 7%, per
    // spec §7). The setup progress bar's gold (Brock, Dec 8: the
    // blue bar could hardly be seen on the loading screen) is
    // the same dlGold token.
    private let accent = dlBlue
    private let gold = dlGold
    private let panel = Color.white.opacity(0.05)
    private let panelStroke = dlHairline
    private let textSecondary = dlTextSecondary
    private let textFaint = dlTextFaint
    private let microLabel = dlMicroLabel
    // Sheet design tokens (owner-approved redesign, Dec 8, 2026):
    // the picker and About sheets are light by the owner's word —
    // flat pale sheet, white cards, deep navy text, the same brand
    // blue for actions and links darkened for contrast on white.
    private let sheetBG = Color(red: 0.933, green: 0.953, blue: 0.976)        // #EEF3F9
    private let sheetCard = Color.white                                       // #FFFFFF
    private let sheetCardBorder = Color(red: 0.835, green: 0.878, blue: 0.925) // #D5E0EC
    private let sheetText = Color(red: 0.039, green: 0.165, blue: 0.278)      // #0A2A47
    private let sheetText2 = Color(red: 0.290, green: 0.376, blue: 0.463)     // #4A6076
    private let sheetText3 = Color(red: 0.478, green: 0.565, blue: 0.651)     // #7A90A6
    private let linkBlue = Color(red: 0.118, green: 0.310, blue: 0.549)       // #1E4F8C
    private let warningBrown = Color(red: 0.604, green: 0.357, blue: 0.0)     // #9A5B00
    private let dangerRed = Color(red: 0.843, green: 0.0, blue: 0.082)        // #D70015
    @State private var showAbout = false
    @State private var showAppPicker = false
    // The picker's pending selection (Dec 8, 2026 redesign): a row
    // tap sets this; only OK commits it through applySourcePick.
    @State private var pendingPick: String? = nil
    @Environment(\.scenePhase) private var scenePhase

    // DayOneJourneys logo from the app bundle if it has been added as a
    // resource; otherwise the app icon stands in.
    private var brandLogo: NSImage? {
        for ext in ["png", "jpg", "jpeg"] {
            if let path = Bundle.main.path(forResource: "DayOneJourneysLogo", ofType: ext),
               let img = NSImage(contentsOfFile: path) { return img }
        }
        return nil
    }

    private var statusSymbol: String {
        switch mgr.status {
        case .streaming: return "play.circle.fill"
        case .starting: return "hourglass"
        case .connecting: return "arrow.triangle.2.circlepath"
        case .needReplug: return "cable.connector"
        case .rebooting: return "power"
        case .error: return "exclamationmark.triangle.fill"
        case .disconnected: return "cable.connector.slash"
        }
    }

    var body: some View {
        ZStack {
            // Redesign (SPEC.md §1/§7): the shipped navy gradient
            // is retired — no blue gradient background, no cyan
            // anywhere. The window sits on platform dark vibrancy
            // over black, so the cards read as translucent glass
            // over the desktop.
            DarkVibrancy()
                .ignoresSafeArea()
            // The window resizes freely (owner request, Dec 2,
            // 2026), and at its default size the whole layout fits
            // without scrolling (owner request, Dec 3, 2026): the
            // cards are tightened, the top section's checklist
            // collapses to a one-line Ready line when everything it
            // checks is green, and the session log is a fixed-height
            // strip at the bottom — only the log's own text scrolls,
            // inside it.
            VStack(alignment: .leading, spacing: 10) {
                // Visual top padding (Dec 8, 2026): the header's
                // drawn content sits ~4 pt below its layout top
                // (the logo image is centered in the taller text
                // stack and carries a whisper of transparent
                // margin; the headline has its own top leading),
                // so the eye saw ~20 pt above the logo against
                // an exact 16 on the sides. A -4 top inset pulls
                // the drawn content up to a true visual 16.
                header.padding(.top, -4)
                if let v = mgr.updateAvailableVersion { updateBanner(v) }
                if mgr.betaEnded { betaEndedBanner }
                if mgr.virtualMode { virtualBanner }
                topSection
                if mgr.fbWarning { warningBanner }
                sourceSection
                statsRow
                logCard
                // Visual footer padding (Dec 8, 2026, owner:
                // "make the padding below that match the
                // padding on the sides"): +4 above so the gap
                // before the line reads 16 like the sides
                // (10 stack spacing + 4 + the text's own top
                // leading), and -3 below to cancel the caption's
                // bottom leading, so the gap under the text to
                // the window's edge is a visual 16, not 16 plus
                // the font's internal whitespace.
                footer.padding(.top, 4).padding(.bottom, -3)
            }
            .padding(16)
            // The stack measures itself and reports its true size
            // to the window fitter (see WindowFitView): the window
            // is set to exactly that size whenever the content
            // grows or shrinks, in either direction, so the
            // padding is the same 16 on every side in every state.
            .background(GeometryReader { geo in
                Color.clear
                    .onAppear { WindowFitView.active?.contentSizeChanged(geo.size) }
                    .onChange(of: geo.size) { _, size in
                        WindowFitView.active?.contentSizeChanged(size)
                    }
            })
        }
        .foregroundColor(.white)
        .preferredColorScheme(.dark)
        .background(WindowFit())
        .onAppear {
            mgr.prepareOnLaunch()
        }
        // Returning from System Settings (where the user just granted
        // Screen Recording) refreshes the permission state, so the
        // checklist and the Connect gate reflect it without a restart.
        .onChange(of: scenePhase) { _, phase in
            if phase == .active {
                mgr.refreshSystemState()
            }
        }
        .sheet(isPresented: $showAbout) { aboutSheet }
        .sheet(isPresented: $showAppPicker) { appPickerSheet }
    }

    // One combined top section (owner requests, Dec 3, 2026): status
    // plus a single flat getting-ready group, with no subheadings.
    // It used to be three cards (status, checklist, goggles identity)
    // that repeated each other, then two headed groups inside one
    // card — the owner called the remaining split redundant too, so
    // the "Before you connect" heading and the goggles identity
    // block are gone:
    //   statusBlock — where things stand, in one headline. (The old
    //     numbered steps row is gone: the headline already says to
    //     plug in, power on, and tap Connect.)
    //   checklistBlock — one flat, unlabeled group of rows: Screen
    //     Recording, the accessory prompt, the streaming core, the
    //     firmware verdict when it is known and supported, the
    //     display rate, and — while disconnected — the cable and
    //     charge advice, with Recheck at the end. It keeps the old
    //     setup card's visibility contract — shown when disconnected,
    //     and also when a Connect was blocked on Screen Recording
    //     (status .error), because the error text points at it (1.1
    //     permission-recovery fix). When everything it checks is
    //     green, the section is just the status block plus a
    //     one-line Ready line.
    // There is no identity row: the goggles' model name lives in
    // the header, About, and diagnostics; an unknown firmware is
    // trivia; and an unsupported one is an error the status
    // headline already carries.
    private var topSection: some View {
        VStack(alignment: .leading, spacing: 10) {
            // Gated on the setup statuses as well as the flag:
            // promotion to .streaming sets the status directly (the
            // stats-line handler), and the setup presentation must
            // never outlive the setup states by any path (field
            // report, Dec 8, 2026: the loading screen stayed up
            // over a healthy stream).
            if mgr.inConnectSetup && (mgr.status == .connecting || mgr.status == .starting) {
                connectSetupView
            } else {
                statusBlock
            }
            if let noticeApp = mgr.windowNotice {
                windowNoticeCard(app: noticeApp, blocked: mgr.windowNoticeBlocked)
            }
            if mgr.setupInterrupted {
                setupInterruptedCard
            }
            if mgr.status == .disconnected || (mgr.status == .error && !mgr.screenRecordingGranted) {
                Divider().background(dlHairline)
                checklistBlock
            }
        }
        .padding(12)
        .background(panel).cornerRadius(16)
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(panelStroke))
    }

    private var statusBlock: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: statusSymbol)
                .font(.system(size: 26))
                .foregroundColor(mgr.status.color)
                .frame(width: 34)
            VStack(alignment: .leading, spacing: 3) {
                // The detail is the headline when it is a short
                // single headline ("Streaming", "Not connected");
                // when a status carries instructions or a whole
                // paragraph instead (the waiting message, "Goggles
                // not connected. Plug in, power on, tap Connect.",
                // an error's explanation), it renders at the size
                // everything else in this area uses, so it does
                // not shout over the card (owner's calls, Dec 8,
                // 2026). Multi-sentence is the tell: a second
                // sentence means it is body text, not a headline.
                Text(mgr.detail)
                    .font(mgr.detail.count > 60 || mgr.detail.contains(". ")
                          ? .system(size: 13)
                          : .system(size: 15, weight: .medium))
                    .fixedSize(horizontal: false, vertical: true)
                if !mgr.serial.isEmpty {
                    Text("Goggles serial \(mgr.serial) · 1920×1080 · \(mgr.frameRate) fps · \(mgr.bitrateMbit) Mbit/s")
                        .font(.caption)
                        .foregroundColor(textSecondary)
                }
            }
            Spacer()
        }
    }

    // The Connect setup presentation (Dec 8, 2026): logo, headline,
    // a progress bar stepped by the real setup phases, the current
    // phase as the caption, and the one instruction that matters
    // during setup. Shown only while a Connect is in its setup
    // phases (mgr.inConnectSetup); the status block returns the
    // moment the stream starts or setup ends another way.
    private var connectSetupView: some View {
        VStack(spacing: 10) {
            if let logo = brandLogo {
                Image(nsImage: logo)
                    .resizable().scaledToFit()
                    .frame(height: 56)
            }
            Text("Setting up your goggles")
                .font(.headline)
            ProgressView(value: mgr.connectProgress)
                .progressViewStyle(.linear)
                .tint(gold)
            Text(mgr.connectPhase)
                .font(.subheadline)
                .foregroundColor(textSecondary)
                .fixedSize(horizontal: false, vertical: true)
            Text("Keep the goggles plugged in and powered on.")
                .font(.caption)
                .foregroundColor(textFaint)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 4)
    }

    // The window-wait notice (Dec 8, 2026): when the picked app has
    // no capturable window (minimized or hidden), the goggles can
    // only show black, so the one thing that moves the user is a
    // message here that stands out (owner's words). Same card shape
    // as everything else in the window, gold-tinted on purpose
    // (brand gold since the redesign; system amber before it).
    // Waiting wording while the capture tool is still looking (it
    // picks the window up on its own); blocked wording once the
    // wait gave up and a fresh Connect is needed.
    private func windowNoticeCard(app: String, blocked: Bool) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 18))
                .foregroundColor(gold)
                .frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text("Bring \(app) window forward")
                    .font(.system(size: 15, weight: .semibold))
                    .fixedSize(horizontal: false, vertical: true)
                Text(blocked
                     ? "\(app) is minimized or hidden, so DayLink found no window to capture. Un-minimize it or click its Dock icon, then tap Connect."
                     : "\(app) is minimized or hidden, so there is nothing to capture yet. Un-minimize it or click its Dock icon — DayLink picks it up on its own.")
                    .font(.system(size: 13))
                    .foregroundColor(textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer()
        }
        .padding(10)
        // Redesign (SPEC.md §6): the notice keeps its stand-out
        // role, now in brand gold instead of system orange/amber.
        .background(gold.opacity(0.15))
        .cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(gold.opacity(0.55)))
    }

    // The interrupted-setup notice (Dec 8, 2026): the goggles
    // vanished mid-setup and the watchdog stopped the attempt.
    // Same card family as the window notice. The wording flips
    // when the replug watch sees the goggles again; setup never
    // auto-resumes — the owner taps Connect (his call).
    private var setupInterruptedCard: some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 18))
                .foregroundColor(gold)
                .frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text(mgr.gogglesBack ? "Your goggles are back" : "Goggles disconnected during setup")
                    .font(.system(size: 15, weight: .semibold))
                    .fixedSize(horizontal: false, vertical: true)
                Text(mgr.gogglesBack
                     ? "Press Connect to finish setting up — it picks up where it left off."
                     : "DayLink lost the goggles while setup was running. Plug them back in and turn them on — nothing is harmed, and setup picks up where it left off when you press Connect.")
                    .font(.system(size: 13))
                    .foregroundColor(textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer()
            Button("Dismiss") { mgr.dismissSetupInterrupted() }
                .font(.system(size: 12))
                .buttonStyle(.borderless)
                .foregroundColor(textSecondary)
        }
        .padding(10)
        // Redesign (SPEC.md §6): surface/hairline tokens, with
        // the gold warning glyph as the attention signal.
        .background(panel)
        .cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(panelStroke))
    }

    // Permissions and facts, up front: the install-time asks happen
    // here, before Connect, not as surprises inside System Settings
    // mid-stream. When everything the checklist checks is green, it
    // collapses to a one-line Ready line so the window stays short
    // (owner request, Dec 3, 2026); the full checklist returns the
    // moment anything needs attention.
    @ViewBuilder
    private var checklistBlock: some View {
        if mgr.screenRecordingGranted && mgr.engineReady {
            readyLine
        } else {
            checklistFull
        }
    }

    private var readyLine: some View {
        HStack(spacing: 10) {
            Image(systemName: "checkmark.circle.fill").foregroundColor(dlGood)
            Text(mgr.engineBundled
                 ? "Ready — Screen Recording allowed, streaming core built in"
                 : "Ready — Screen Recording allowed, streaming core from the developer folder")
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
            Button("Recheck") { mgr.refreshSystemState() }
                .buttonStyle(.borderless)
                .foregroundColor(textSecondary)
                .font(.caption)
        }
    }

    private var checklistFull: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .top, spacing: 10) {
                Image(systemName: mgr.screenRecordingGranted ? "checkmark.circle.fill" : "exclamationmark.circle.fill")
                    .foregroundColor(mgr.screenRecordingGranted ? dlGood : gold)
                    .frame(width: 18)
                VStack(alignment: .leading, spacing: 4) {
                    Text("Screen Recording").font(.callout.weight(.medium))
                    Text(mgr.screenRecordingGranted
                         ? "Allowed. DayLink can capture your screen."
                         : "DayLink needs this to capture your screen. macOS only lets you grant it in Settings, so it is asked for here instead of failing mid-stream. Grant it, come back, and tap Connect.")
                        .font(.caption).foregroundColor(textSecondary)
                        .fixedSize(horizontal: false, vertical: true)
                    if !mgr.screenRecordingGranted {
                        HStack(spacing: 10) {
                            Button("Ask macOS") { mgr.requestScreenRecording() }
                                .buttonStyle(.bordered).controlSize(.small).tint(accent)
                            Button("Open the exact Settings pane") { mgr.openScreenRecordingSettings() }
                                .buttonStyle(.bordered).controlSize(.small)
                        }
                    }
                }
                Spacer()
            }
            Divider().background(dlHairline)
            guideRow("lock.shield", "macOS may ask to allow the goggles as an accessory when you plug them in. Click Allow. It asks once per cable.")
            guideRow("shippingbox", mgr.engineReady
                     ? (mgr.engineBundled
                        ? "Everything DayLink needs is built in. Nothing to download."
                        : "StreamCore is running from the developer folder on this Mac.")
                     : "Something DayLink needs is missing. Reinstall DayLink. If it persists, send us the session log below.")
            // The firmware verdict earns a row only when it carries
            // information: known and supported is a quiet green fact
            // among the checks. An unknown firmware is trivia, and an
            // unsupported one is an error the status headline already
            // carries — neither gets a row (owner redundancy call,
            // Dec 3, 2026; there is no identity block anymore).
            if !mgr.firmware.isEmpty && mgr.firmwareVerdict == .supported {
                guideRow("checkmark.circle", "Firmware \(mgr.firmware) · tested & supported")
            }
            if mgr.displayHz > 0 {
                guideRow("display", "Main display: \(mgr.displayHz) Hz. Frame rates above that mostly repeat frames, so the picker below starts at that rate.")
            }
            // The goggles-handling advice is before-you-connect
            // guidance, so it lives in this same flat group (it used
            // to sit under a separate goggles identity block). It is
            // disconnected-only, as before: in the error state the
            // Screen Recording fix owns the user's attention, and the
            // rows return the moment the app is back to disconnected.
            if mgr.status == .disconnected {
                guideRow("cable.connector", "Use a USB data cable, not a charge-only one. Plug it in before you power the goggles on. Powering on first can leave the USB port in the wrong mode, and the goggles never show up.")
                guideRow("battery.75percent", "Charge the goggles first, and wear them so they stay awake.")
            }
            // Recheck closes the group (the "Before you connect"
            // header row that used to carry it is gone — the whole
            // card is the before-you-connect card).
            HStack {
                Spacer()
                Button("Recheck") { mgr.refreshSystemState() }
                    .buttonStyle(.borderless)
                    .foregroundColor(textSecondary)
                    .font(.caption)
            }
        }
    }



    private var header: some View {
        HStack(alignment: .center, spacing: 14) {
            if let logo = brandLogo {
                Image(nsImage: logo)
                    .resizable().scaledToFit()
                    .frame(height: 40)
                    .cornerRadius(8)
            } else {
                Image(nsImage: NSApplication.shared.applicationIconImage)
                    .resizable().scaledToFit()
                    .frame(width: 44, height: 44)
                    .cornerRadius(10)
            }
            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 8) {
                    Text("DAYLINK")
                        .font(.system(size: 24, weight: .heavy, design: .rounded))
                        .tracking(1.2)
                    Text(dayLinkEdition.uppercased())
                        .font(.system(size: 11, weight: .bold, design: .rounded))
                        .padding(.horizontal, 7).padding(.vertical, 3)
                        .background(gold).cornerRadius(6)
                        .foregroundColor(dlNavy)
                }
                Text("DayOneJourneys · Mac screen to DJI Goggles 3")
                    .font(.subheadline)
                    .foregroundColor(textSecondary)
            }
            Spacer()
            HStack(spacing: 8) {
                Circle().fill(mgr.status.color).frame(width: 10, height: 10)
                Text(mgr.status.rawValue).font(.headline)
            }
            .padding(.horizontal, 14).padding(.vertical, 8)
            .background(panel).cornerRadius(20)
            .overlay(RoundedRectangle(cornerRadius: 20).stroke(panelStroke))
            Button { showAbout = true } label: {
                Image(systemName: "info.circle")
                    .font(.system(size: 18))
                    .foregroundColor(textSecondary)
            }
            .buttonStyle(.borderless)
            .help("About DayLink")
        }
    }

    // About sheet, opened from the small info button at the top right of
    // the header: what DayLink is, and the open source acknowledgments.
    // toolya's NOTICE file requires its attribution line to be preserved
    // (AGPL section 7(b)); it is the link text on the toolya row.
    // About sheet (owner-approved redesign, Dec 8, 2026): the
    // same words, order and controls as before, restructured to
    // the card standard — Acknowledgments and Troubleshooting are
    // matching cards with their titles inside, the sheet-level
    // dividers are gone, the license footnotes live inside the
    // Acknowledgments card, and Disconnect & Reboot lives inside
    // the Troubleshooting card under one hairline. Done is the
    // filled primary button, matching the picker's OK. Light
    // sheet per the approved mockups; even 16 pt padding.
    private var aboutSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 12) {
                if let logo = brandLogo {
                    Image(nsImage: logo).resizable().scaledToFit().frame(height: 44).cornerRadius(8)
                }
                VStack(alignment: .leading, spacing: 1) {
                    Text("DayLink").font(.system(size: 20, weight: .heavy, design: .rounded)).tracking(0.8)
                    Text("Version \(dayLinkDisplayVersion) · A DayOneJourneys project")
                        .font(.caption).foregroundColor(sheetText2)
                }
                Spacer()
                Button("Done") { showAbout = false }
                    .buttonStyle(.borderedProminent).tint(accent)
            }
            Text("Weather grounds the flight. It does not have to ground you.")
                .font(.callout).italic()
            Text("Preview edition — still in testing, not a commercial release.")
                .font(.callout).foregroundColor(warningBrown)
            sheetCard(title: "Open Source Acknowledgments") {
                Text("DayLink's streaming solution comes from dji-goggles3-pc-display by suhocki — his Mac sender is the foundation DayLink builds on directly — together with the goggles-side projects below. We are grateful to their developers.")
                    .font(.callout).foregroundColor(sheetText2)
                    .fixedSize(horizontal: false, vertical: true)
                aboutRow(name: "dji-goggles3-pc-display", credit: "Created by suhocki · MIT",
                         linkTitle: "Project", url: "https://github.com/suhocki/dji-goggles3-pc-display")
                aboutRow(name: "natartos", credit: "© grom-labs · AGPL-3.0",
                         linkTitle: "Source", url: "https://github.com/grom-labs/natartos")
                aboutRow(name: "Eyepiece bridge", credit: "© zuim · AGPL-3.0",
                         linkTitle: "Source", url: "https://github.com/grom-labs/natartos")
                aboutRow(name: "toolya", credit: "© grom-labs · AGPL-3.0",
                         linkTitle: "toolya — https://toolya.dev", url: "https://toolya.dev")
                aboutRow(name: "adb — Android Debug Bridge", credit: "© Google LLC · Android Open Source Project",
                         linkTitle: "Android tools", url: "https://developer.android.com/tools/adb")
                Text("Full license texts ship inside the app; the StreamCore source is available as described in the app's source availability note.")
                    .font(.caption).foregroundColor(sheetText3)
                    .fixedSize(horizontal: false, vertical: true)
                Text("DayLink is an independent product and is not affiliated with or endorsed by DJI.")
                    .font(.caption).foregroundColor(sheetText3)
                    .fixedSize(horizontal: false, vertical: true)
            }
            sheetCard(title: "Troubleshooting") {
                Text("Virtual Goggles runs DayLink's full stream pipeline against a simulated bridge on this Mac — for testing and troubleshooting without the goggles. The device steps are simulated, every virtual session is labeled in its log, and it never counts as a hardware check.")
                    .font(.callout).foregroundColor(sheetText2)
                    .fixedSize(horizontal: false, vertical: true)
                Toggle("Virtual Goggles mode", isOn: Binding(get: { mgr.virtualMode }, set: { mgr.setVirtualMode($0) }))
                    .tint(accent)
                if mgr.virtualMode {
                    HStack(spacing: 10) {
                        Text("Simulated firmware").font(.callout)
                        TextField("01.00.1600", text: $mgr.virtualFirmware)
                            .frame(width: 110)
                            .font(.system(.callout, design: .monospaced))
                    }
                    Toggle("Simulate a mods failure on the next Connect (one-shot)", isOn: $mgr.virtualModsFail)
                        .tint(accent)
                        .font(.callout)
                }
                Divider().background(sheetCardBorder)
                Text("Disconnect & Reboot stops the stream and reboots the goggles back to stock (mods off). The next Connect turns adb and the mods back on.")
                    .font(.callout).foregroundColor(sheetText2)
                    .fixedSize(horizontal: false, vertical: true)
                Button(role: .destructive) { mgr.disconnectAndReboot() } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "power")
                        Text("Disconnect & Reboot the goggles")
                    }
                }
                .buttonStyle(.bordered)
                .tint(dangerRed)
                .disabled(!mgr.sessionLive || mgr.status == .connecting || mgr.status == .rebooting || mgr.status == .needReplug)
            }
        }
        .padding(16)
        .frame(width: 520)
        .background(sheetBG)
        .foregroundColor(sheetText)
        .preferredColorScheme(.light)
    }

    // One section card for the sheets (the Dec 3 card standard):
    // white fill, card-border hairline, 14 pt corners, the title
    // inside, an even 16 pt of padding on all four sides.
    private func sheetCard<Content: View>(title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(.headline)
            content()
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(sheetCard)
        .cornerRadius(14)
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(sheetCardBorder, lineWidth: 1))
    }

    private func aboutRow(name: String, credit: String, linkTitle: String, url: String) -> some View {
        HStack(alignment: .top, spacing: 10) {
            VStack(alignment: .leading, spacing: 1) {
                Text(name).font(.callout.weight(.semibold))
                Text(credit).font(.caption).foregroundColor(sheetText3)
            }
            Spacer()
            if let u = URL(string: url) {
                Link(linkTitle, destination: u)
                    .font(.callout)
                    .foregroundColor(linkBlue)
            }
        }
    }

    // Shown only when the launch update check found a newer build.
    // Unmissable while it is on (spec labeling rule): a virtual
    // session must never be mistaken for a hardware session.
    private var virtualBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundColor(gold)
            Text("VIRTUAL GOGGLES — no hardware connected. Device steps are simulated, and a virtual session never counts as a hardware check.")
                .font(.callout.weight(.semibold))
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
        }
        .padding(12)
        // Redesign (SPEC.md §6): the Preview-ended banner
        // treatment — card surface, gold icon and border.
        .background(panel).cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(gold.opacity(0.5)))
    }

    private func updateBanner(_ version: String) -> some View {
        HStack(spacing: 10) {
            Image(systemName: "arrow.up.circle.fill").foregroundColor(accent)
            Text("DayLink \(version) is available.")
                .font(.callout)
            Spacer()
            Button("Get the update") { mgr.openUpdatePage() }
                .buttonStyle(.borderedProminent)
                .tint(accent)
                .controlSize(.small)
        }
        .padding(12)
        .background(panel).cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(panelStroke))
    }

    private var betaEndedBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundColor(gold)
            Text("This beta build ended on January 1, 2027.")
                .font(.callout)
            Spacer()
            Button { mgr.openWebsite() } label: {
                Text("Get the current version")
                    .padding(.horizontal, 10).padding(.vertical, 4)
            }
            .buttonStyle(ConnectButtonStyle())
            .controlSize(.small)
        }
        .padding(12)
        // Redesign (SPEC.md §6): card surface, gold icon and
        // border, and the action in the Connect gradient —
        // replacing the shipped system-orange banner.
        .background(panel).cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(gold.opacity(0.5)))
    }

    private var warningBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundColor(gold)
            Text("The goggles have no display surface yet (fb_shared missing). Disconnect & Reboot (About → Troubleshooting), then Connect again, usually clears it.")
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
        }
        .padding(12)
        .background(panel).cornerRadius(12)
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(panelStroke))
    }

    private func guideRow(_ icon: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: icon).foregroundColor(microLabel).frame(width: 18)
            Text(text).font(.caption).foregroundColor(textSecondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
        }
    }

    // The source card (owner, Dec 3, 2026: "make the interface
    // look nice"). This section used to float directly on the
    // window gradient while the top section and the session log
    // sat in cards, so the middle of the window read unfinished.
    // It now carries the same card treatment as the top section —
    // the shared panel fill, border and corner radius — with its
    // title inside the card, like "Session log". Internal gaps
    // run on one even rhythm, and the App row aligns to the
    // card's content edge with everything else (it used to carry
    // its own extra inset from its days outside a card). The two
    // text lines that sat in the App row are gone the same day,
    // on the owner's word: the standing note "Largest matching
    // window is used." and the orange "isn't running" warning —
    // the manager still detects a picked app that is not running;
    // the card simply no longer lectures about it.
    private var sourceSection: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("What to send")
                .font(.headline)
            HStack(spacing: 12) {
                SourceCard(title: "Full Screen",
                           subtitle: "Mirror the whole display",
                           systemImage: "display",
                           selected: !mgr.appMode) {
                    // A committed pick: while streaming, a different
                    // source restarts only the stream (Dec 6, 2026).
                    mgr.applySourcePick(appMode: false, appName: mgr.appName)
                }
                SourceCard(title: "App Window",
                           subtitle: appWindowSubtitle,
                           systemImage: "macwindow",
                           selected: mgr.appMode) {
                    if mgr.status == .streaming || mgr.status == .starting {
                        // Mid-stream the tile only opens the picker:
                        // the published source is not flipped until a
                        // pick is committed in the sheet (which is
                        // what restarts the stream), so cancelling
                        // the sheet leaves the running source — and
                        // its selection — exactly as it was.
                        mgr.refreshDetectedApps()
                        showAppPicker = true
                    } else {
                        mgr.appMode = true
                        mgr.refreshDetectedApps()
                        showAppPicker = true
                    }
                }
            }
            // Connect, Stop and the frame-rate picker sit on ONE
            // row at the bottom of this card (owner, Dec 3, 2026:
            // "this should all be neatly on one row" — an earlier
            // two-column arrangement stacked them). The frame-rate
            // block keeps ONE label — it used to carry the section
            // header and the picker's own label, so "Frame rate"
            // appeared twice — and the two standing notes that sat
            // under the picker (the automatic bitrate line and the
            // VSync advice) are gone: the bitrate is in the session
            // log at stream start, and standing advice is not a
            // control. The state-driven frame-rate warning stays —
            // it appears only when the picked rate cannot help.
            connectRow
        }
        .padding(12)
        .background(panel).cornerRadius(16)
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(panelStroke))
        // Keep the running-app list fresh so the App Window
        // tile's subtitle (the live pick) is right at launch.
        .onAppear { mgr.refreshDetectedApps() }
    }

    // The bottom row of the source card: Connect, Stop, then the
    // frame-rate label and picker, all on one line. The buttons
    // keep the exact actions, styles, sizes and disabled
    // conditions they had in the removed action card; the picker
    // keeps its binding and its streaming-disable. Under the row:
    // the state-driven frame-rate warning when the picked rate
    // cannot help, then the one-line caption.
    private var connectRow: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 12) {
                Button {
                    // App Window mode with no live pick asks first,
                    // in the picker sheet, instead of connecting to
                    // a window that is not there.
                    if mgr.appMode && !appPickValid {
                        mgr.refreshDetectedApps()
                        showAppPicker = true
                    } else {
                        mgr.connect(appMode: mgr.appMode, appName: mgr.appName, frameRate: mgr.frameRate)
                    }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "play.fill")
                        Text("Connect").font(.headline)
                    }
                    .frame(width: 170, height: 30)
                }
                // Redesign (SPEC.md §2.2): the Connect gradient —
                // brand blue at the top to navy at the bottom.
                .buttonStyle(ConnectButtonStyle())
                .disabled(mgr.status == .streaming || mgr.status == .starting || mgr.status == .connecting || mgr.status == .needReplug || mgr.betaEnded)

                Button { mgr.stopStream() } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "stop.fill")
                        Text("Stop")
                    }
                    .frame(width: 100, height: 30)
                }
                .buttonStyle(.bordered)
                .disabled(!(mgr.status == .streaming || mgr.status == .starting || mgr.status == .connecting || mgr.status == .needReplug))

                Spacer(minLength: 12)

                Text("Frame rate").font(.subheadline.weight(.medium))
                Picker("Frame rate", selection: $mgr.frameRate) {
                    Text("60 fps").tag(60)
                    Text("100 fps").tag(100)
                    Text("120 fps").tag(120)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .frame(maxWidth: 320)
                .disabled(mgr.status == .streaming || mgr.status == .starting)
            }
            if let warning = mgr.frameRateWarning {
                Text(warning)
                    .font(.caption).foregroundColor(gold)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Text("Stop ends the stream only.")
                .font(.caption).foregroundColor(textFaint)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var statsRow: some View {
        HStack(spacing: 12) {
            StatTile(icon: "gauge.with.dots.needle.67percent", label: "Shown", value: mgr.fps == "-" ? "-" : mgr.fps + " fps")
            StatTile(icon: "sparkles", label: "Unique", value: mgr.uniqueFps)
            StatTile(icon: "arrow.left.arrow.right", label: "Round trip", value: mgr.rtt == "-" ? "-" : mgr.rtt + (mgr.virtualMode && mgr.virtualStatsSimulated ? " sim" : ""))
            StatTile(icon: "cpu", label: "Decode", value: mgr.decode == "-" ? "-" : mgr.decode + (mgr.virtualMode && mgr.virtualStatsSimulated ? " sim" : ""))
            StatTile(icon: "tray.full", label: "Queue", value: mgr.queueDrop)
        }
    }

    private var logCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Session log").font(.headline)
                Spacer()
                // Redesign (SPEC.md §5): the count as a
                // micro-label, with Clear beside it and the Copy
                // icon button beside Clear.
                Text("\(mgr.logLines.count) lines")
                    .font(.system(size: 11, design: .monospaced))
                    .textCase(.uppercase)
                    .tracking(1)
                    .foregroundColor(microLabel)
                Button("Clear") { mgr.clearConsole() }
                    .buttonStyle(.borderless)
                    .font(.caption)
                    .foregroundColor(textSecondary)
                    .help("Clear the console (the session log file keeps the full session)")
                Button {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(mgr.consoleText(), forType: .string)
                } label: {
                    Image(systemName: "doc.on.doc")
                }
                .buttonStyle(.borderless)
                .font(.caption)
                .foregroundColor(textSecondary)
                .help("Copy the console lines")
            }
            ScrollViewReader { proxy in
                ScrollView {
                    VStack(alignment: .leading, spacing: 2) {
                        ForEach(Array(mgr.logLines.enumerated()), id: \.offset) { i, line in
                            consoleRow(time: i < mgr.logTimes.count ? mgr.logTimes[i] : "", line: line)
                                .id(i)
                        }
                    }
                }
                // Scroll on every new line (logTick), not on the line
                // count: the count stops changing at the 400-line cap,
                // which froze auto-scroll in long sessions (§12).
                .onChange(of: mgr.logTick) { _, _ in
                    let n = mgr.logLines.count
                    if n > 0 { proxy.scrollTo(n - 1, anchor: .bottom) }
                }
            }
            .frame(height: 140)
            .padding(6)
            // The console well is the darkest surface in the
            // window: the site's one dark value (SPEC.md §5).
            .background(dlConsoleWell).cornerRadius(12)
            HStack {
                Text("Saved as \(mgr.logFileName) in ~/Library/Logs/DayLink")
                    .font(.caption).foregroundColor(textFaint)
                Spacer()
                Button("Copy diagnostics") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(mgr.diagnosticsText(), forType: .string)
                    mgr.say("Diagnostics copied to the clipboard.")
                }
                .font(.caption)
                Button("Open log folder") { NSWorkspace.shared.open(mgr.logFolderURL) }
                    .font(.caption)
            }
        }
        .padding(10)
        .background(panel).cornerRadius(16)
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(panelStroke))
        // Fixed-height strip (owner requests, Dec 3 and Dec 8,
        // 2026): the log shows that things are active and scrolls
        // internally; it never grows, so the whole window fits
        // without scrolling. The height is sized for five lines of
        // log with headroom for the entries that wrap to two.
    }

    // One console row (SPEC.md §5): the time-of-day prefix in
    // the faint token, then the line in near-white. A WARNING:
    // tag renders in gold; an ERROR: tag in the site's bad red
    // with a 2 px tick at the row's left edge (the slot is
    // reserved on every row so the text never shifts). Body
    // text stays the same color in both cases — a failure is
    // findable at a glance without turning the console red.
    private func consoleRow(time: String, line: String) -> some View {
        let isError = line.hasPrefix("ERROR:")
        let isWarning = !isError && line.hasPrefix("WARNING:")
        return HStack(alignment: .top, spacing: 6) {
            Rectangle()
                .fill(isError ? dlBad : Color.clear)
                .frame(width: 2)
            Text(time)
                .font(.system(size: 11, design: .monospaced))
                .foregroundColor(textFaint)
            if isError || isWarning {
                let tag = isError ? "ERROR:" : "WARNING:"
                HStack(spacing: 0) {
                    Text(tag).foregroundColor(isError ? dlBad : gold)
                    Text(String(line.dropFirst(tag.count)))
                }
                .font(.system(size: 11, design: .monospaced))
                .foregroundColor(.white.opacity(0.85))
                .fixedSize(horizontal: false, vertical: true)
            } else {
                Text(line)
                    .font(.system(size: 11, design: .monospaced))
                    .foregroundColor(.white.opacity(0.85))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var footer: some View {
        Text("DayLink \(dayLinkDisplayVersion) · A DayOneJourneys project · Weather grounds the flight. It does not have to ground you.")
            .font(.caption2).foregroundColor(textFaint)
    }

    private var appVersion: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
    }

    // The picked app counts as chosen only while it is actually
    // running. A saved pick whose app has closed reads as no pick:
    // the App Window tile falls back to its invitation, and
    // Connect opens the picker instead of aiming at a window
    // that is not there.
    private var appPickValid: Bool {
        !mgr.appName.isEmpty
            && mgr.runningApps.contains { $0.caseInsensitiveCompare(mgr.appName) == .orderedSame }
    }

    // The App Window tile names the current pick as its subtitle;
    // with no live pick it carries the invitation instead.
    private var appWindowSubtitle: String {
        appPickValid ? mgr.appName : "Choose window"
    }

    // Select-then-OK (owner, Dec 8, 2026 — the approved redesign
    // of the Dec 3 pick-on-tap sheet): tapping the App Window tile
    // asks which app, in this sheet. A row tap only SELECTS; OK
    // commits through the same applySourcePick path the tiles use,
    // Cancel discards. The sheet opens with the current pick
    // pre-selected, so OK without a tap is a no-op. The list stays
    // truthful while the sheet is open: a one-second refresh drops
    // apps that quit (rows are removed, never greyed), and a
    // pending selection that disappears falls back to the
    // committed pick, or to nothing (OK disabled). The engine
    // takes the picked app's largest window, so the choices are
    // apps. Light sheet per the approved mockups; even 16 pt
    // padding on all four sides.
    private var appPickerSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Which app should DayLink send?")
                .font(.headline)
            if !mgr.appName.isEmpty && !appPickValid {
                Text("Your saved pick, \(mgr.appName), is not running right now.")
                    .font(.caption).foregroundColor(sheetText3)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if mgr.runningApps.isEmpty {
                Text("No app windows found. Open your sim or game, then try again.")
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                ScrollView {
                    VStack(spacing: 4) {
                        ForEach(mgr.runningApps, id: \.self) { name in
                            pickerRow(name)
                        }
                    }
                }
                .frame(maxHeight: 260)
            }
            HStack(spacing: 8) {
                Spacer()
                Button("Cancel") { showAppPicker = false }
                    .buttonStyle(.bordered)
                    .keyboardShortcut(.cancelAction)
                Button("OK") {
                    if let pick = pendingPick {
                        // A committed pick: while streaming, a
                        // different app restarts only the stream
                        // with the new source (Dec 6, 2026); the
                        // same app is a no-op.
                        mgr.applySourcePick(appMode: true, appName: pick)
                    }
                    showAppPicker = false
                }
                .buttonStyle(.borderedProminent)
                .tint(accent)
                .keyboardShortcut(.defaultAction)
                .disabled(pendingPick == nil)
            }
        }
        .padding(16)
        .frame(width: 440)
        .background(sheetBG)
        .foregroundColor(sheetText)
        .preferredColorScheme(.light)
        .onAppear {
            mgr.refreshDetectedApps()
            pendingPick = appPickValid
                ? mgr.runningApps.first { $0.caseInsensitiveCompare(mgr.appName) == .orderedSame }
                : nil
        }
        .onReceive(Timer.publish(every: 1, on: .main, in: .common).autoconnect()) { _ in
            if showAppPicker { mgr.refreshDetectedApps() }
        }
        .onChange(of: mgr.runningApps) { _, apps in
            if let pick = pendingPick,
               !apps.contains(where: { $0.caseInsensitiveCompare(pick) == .orderedSame }) {
                pendingPick = appPickValid
                    ? apps.first { $0.caseInsensitiveCompare(mgr.appName) == .orderedSame }
                    : nil
            }
        }
    }

    // One picker row: the pending selection gets the one strong
    // treatment (blue tint, border, filled check disc); the
    // committed pick, when it is not the pending selection, gets
    // only a plain "Current" label. Double-click selects and
    // confirms in one gesture.
    private func pickerRow(_ name: String) -> some View {
        let isPending = pendingPick?.caseInsensitiveCompare(name) == .orderedSame
        let isCurrent = !isPending && !mgr.appName.isEmpty
            && name.caseInsensitiveCompare(mgr.appName) == .orderedSame
        return Button {
            pendingPick = name
        } label: {
            HStack {
                Text(name).fontWeight(isPending ? .semibold : .regular)
                Spacer()
                if isPending {
                    ZStack {
                        Circle().fill(accent).frame(width: 20, height: 20)
                        Image(systemName: "checkmark")
                            .font(.system(size: 11, weight: .bold))
                            .foregroundColor(.white)
                    }
                } else if isCurrent {
                    Text("Current")
                        .font(.caption).fontWeight(.medium)
                        .foregroundColor(sheetText2)
                }
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .frame(maxWidth: .infinity)
            // The whole line is selectable (owner, Dec 8, 2026):
            // without an explicit content shape, a plain button only
            // answers taps on its drawn content — the name itself.
            .contentShape(Rectangle())
            .background(isPending ? accent.opacity(0.12) : Color.clear)
            .cornerRadius(8)
            .overlay(RoundedRectangle(cornerRadius: 8)
                .stroke(isPending ? accent : Color.clear, lineWidth: 1))
        }
        .buttonStyle(.plain)
        .onTapGesture(count: 2) {
            pendingPick = name
            mgr.applySourcePick(appMode: true, appName: name)
            showAppPicker = false
        }
    }
}

struct SourceCard: View {
    let title: String
    let subtitle: String
    let systemImage: String
    let selected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                Image(systemName: systemImage)
                    .font(.system(size: 22))
                    .foregroundColor(selected ? .white : .white.opacity(0.6))
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.headline).foregroundColor(.white)
                    Text(subtitle).font(.caption).foregroundColor(.white.opacity(0.6))
                }
                Spacer()
                if selected {
                    Image(systemName: "checkmark.circle.fill")
                        .foregroundColor(dlGold)
                }
            }
            .padding(10)
            .frame(maxWidth: .infinity)
            // Redesign (SPEC.md §2.3/§7): tiles are white at 5%
            // over the vibrancy, the selected tile raised to 9%.
            .background(Color.white.opacity(selected ? 0.09 : 0.05))
            .cornerRadius(14)
            // The gold-tint whisper at the halo's top edge — the
            // only gold-tint use in the window (SPEC.md §2.3).
            .overlay(RoundedRectangle(cornerRadius: 14)
                .fill(LinearGradient(gradient: Gradient(stops: [
                    .init(color: dlGoldTint.opacity(selected ? 0.20 : 0), location: 0),
                    .init(color: .clear, location: 0.3)
                ]), startPoint: .top, endPoint: .bottom))
                .allowsHitTesting(false))
            // The selected tile's core: a 2 px gold stroke at
            // 90%; the unselected tile carries the hairline only.
            .overlay(RoundedRectangle(cornerRadius: 14)
                .stroke(selected ? dlGold.opacity(0.9) : dlHairline, lineWidth: selected ? 2 : 1))
            // The diffused halo: two gold shadows, mid (35%, 8 pt)
            // and outer (12%, 20 pt, spilling onto the card).
            .shadow(color: selected ? dlGold.opacity(0.35) : .clear, radius: selected ? 8 : 0)
            .shadow(color: selected ? dlGold.opacity(0.12) : .clear, radius: selected ? 20 : 0)
        }
        .buttonStyle(.plain)
    }
}

struct StatTile: View {
    let icon: String
    let label: String
    let value: String

    var body: some View {
        VStack(spacing: 5) {
            HStack(spacing: 6) {
                Image(systemName: icon).foregroundColor(dlMicroLabel)
                Text(label).font(.caption).foregroundColor(dlTextSecondary)
            }
            Text(value)
                .font(.system(.title3, design: .monospaced)).bold()
                .lineLimit(1).minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 8)
        .background(Color.white.opacity(0.05)).cornerRadius(14)
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(dlHairline))
    }
}
