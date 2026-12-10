import Foundation

/// Pure, hardware-free logic for DayLink 1.1, extracted from the app so
/// it can be unit tested without a Mac display, goggles or subprocesses
/// (DL-013). Everything here is a static function of its inputs; the
/// app delegates to it, so the tests exercise the exact code that
/// ships — not a copy.
enum DayLinkCore {

    // MARK: Versions and the update check

    /// Dotted-numeric comparison: is `candidate` strictly newer than
    /// `current`? Missing components count as 0 ("1.1" > "1.0.9" is
    /// false; "1.1" > "1.0" is true). Non-numeric components count as 0.
    static func isVersion(_ candidate: String, newerThan current: String) -> Bool {
        let a = candidate.split(separator: ".").map { Int($0) ?? 0 }
        let b = current.split(separator: ".").map { Int($0) ?? 0 }
        for i in 0..<max(a.count, b.count) {
            let x = i < a.count ? a[i] : 0
            let y = i < b.count ? b[i] : 0
            if x != y { return x > y }
        }
        return false
    }

    /// The update note's destination is only ever opened when it is
    /// https and on the DayLink site or the Payhip store (DL-011).
    static func isUpdateURLAllowed(_ urlString: String) -> Bool {
        guard let url = URL(string: urlString), url.scheme == "https" else { return false }
        let host = url.host ?? ""
        return host == "daylink.brockbrown.org" || host == "getdaylink.com" || host == "www.getdaylink.com" || host == "payhip.com" || host.hasSuffix(".payhip.com")
    }

    // MARK: Stream configuration

    /// The frame rates the picker offers. 120 is beyond the goggles'
    /// 100 Hz panel and stays labeled experimental in the UI.
    static let offeredFrameRates = [60, 100, 120]

    /// Bitrate follows frame rate: 60→24, 100→40, 120→48 Mbit/s.
    static func bitrateMbit(forFps fps: Int) -> Int { fps * 2 / 5 }

    /// Correct any stored frame rate that is not one of the offered
    /// values (an earlier build could store a raw display rate like 75
    /// or 90, which no picker option matches): the largest offered
    /// rate at or below the value, else the lowest offered rate.
    static func coercedFrameRate(_ value: Int) -> Int {
        if offeredFrameRates.contains(value) { return value }
        return offeredFrameRates.sorted().last { $0 <= value } ?? offeredFrameRates.min()!
    }

    /// The default pick for a display: the largest offered rate the
    /// display can actually feed with new frames.
    static func defaultFrameRate(forDisplayHz hz: Int) -> Int {
        offeredFrameRates.sorted().last { $0 <= hz } ?? offeredFrameRates.min()!
    }

    // MARK: Stream readiness (DL-007)

    /// The "shown N" count from an eyepiece.py stats line ("sent 181
    /// AU | shown 180 (60 fps) | ..."), or nil when the line is not a
    /// stats line. Shown alone is NOT proof of a live stream: the
    /// splash (the DayLink logo) is itself frames shown on the
    /// goggles, so a session can report a healthy-looking shown count
    /// while displaying nothing but the logo (field-found Dec 6,
    /// 2026 — a full day of logo-only sessions the app called
    /// "streaming"). Kept as a parser for the stats tiles and tests;
    /// promotion goes through isLiveStreamStats below.
    static func shownFrames(inStatsLine line: String) -> Int? {
        guard let r = line.range(of: #"shown \d+"#, options: .regularExpression) else { return nil }
        return Int(line[r].dropFirst(6))
    }

    /// The "sent N AU" count from an eyepiece.py stats line, or nil
    /// when the line is not a stats line. Per the sender's contract,
    /// this counter counts LIVE access units only: splash AUs are
    /// sent on their own connection and never increment it. Sent > 0
    /// is therefore the one stats signal the splash cannot fake.
    static func sentAUs(inStatsLine line: String) -> Int? {
        guard let r = line.range(of: #"sent \d+ AU"#, options: .regularExpression) else { return nil }
        return Int(line[r].dropFirst(5).dropLast(3))
    }

    /// True only when a stats line proves LIVE video: live AUs were
    /// actually sent (sent > 0) AND frames were shown (shown > 0).
    /// This is the DL-007 promotion rule since the Dec 6, 2026
    /// reconstruction: "shown > 0" alone promoted splash-only
    /// sessions (shown ~152, sent 0 AU) to Streaming all day.
    static func isLiveStreamStats(inStatsLine line: String) -> Bool {
        guard let sent = sentAUs(inStatsLine: line),
              let shown = shownFrames(inStatsLine: line) else { return false }
        return sent > 0 && shown > 0
    }

    // MARK: Firmware policy (DL-003)

    static let supportedFirmware: Set<String> = ["01.00.1600"]

    enum FirmwareVerdict { case supported, unsupported, unknown }

    static func firmwareVerdict(for firmware: String) -> FirmwareVerdict {
        if firmware.isEmpty { return .unknown }
        return supportedFirmware.contains(firmware) ? .supported : .unsupported
    }

    // MARK: Diagnostics redaction (§12)

    /// Mask what should not travel in exported diagnostics: the user's
    /// home path becomes "~" and the goggles' serial is reduced to its
    /// last two characters.
    static func redact(_ text: String, home: String, serial: String) -> String {
        var out = text.replacingOccurrences(of: home, with: "~")
        if !serial.isEmpty {
            out = out.replacingOccurrences(of: serial, with: "goggles-…\(serial.suffix(2))")
        }
        return out
    }
}
