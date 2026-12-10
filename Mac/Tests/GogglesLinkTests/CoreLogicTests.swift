import XCTest
@testable import GogglesLink

/// DL-013: automated tests for DayLink's pure logic (DayLinkCore) —
/// the exact functions the app delegates to. Hardware-dependent
/// behavior (device sessions, subprocesses, streaming) is covered by
/// the documented hardware acceptance matrix, not by these tests,
/// and is never claimed as tested here.
final class CoreLogicTests: XCTestCase {

    // MARK: Version comparison

    func testNewerVersionDetected() {
        XCTAssertTrue(DayLinkCore.isVersion("1.1", newerThan: "1.0"))
        XCTAssertTrue(DayLinkCore.isVersion("1.0.1", newerThan: "1.0"))
        XCTAssertTrue(DayLinkCore.isVersion("2.0", newerThan: "1.9.9"))
    }

    func testSameOrOlderVersionIsNotNewer() {
        XCTAssertFalse(DayLinkCore.isVersion("1.0", newerThan: "1.0"))
        XCTAssertFalse(DayLinkCore.isVersion("1.0", newerThan: "1.1"))
        XCTAssertFalse(DayLinkCore.isVersion("0.9", newerThan: "1.0"))
        XCTAssertFalse(DayLinkCore.isVersion("1.0.9", newerThan: "1.1"))
    }

    func testVersionComparisonEdgeCases() {
        XCTAssertTrue(DayLinkCore.isVersion("1.1", newerThan: "1.0.9"))
        XCTAssertFalse(DayLinkCore.isVersion("1.1", newerThan: "1.1.0"))
        XCTAssertFalse(DayLinkCore.isVersion("1.x", newerThan: "1.0")) // non-numeric counts as 0
    }

    // MARK: Update URL allowlist (DL-011)

    func testUpdateURLAllowlist() {
        XCTAssertTrue(DayLinkCore.isUpdateURLAllowed("https://daylink.brockbrown.org/buy/"))
        XCTAssertTrue(DayLinkCore.isUpdateURLAllowed("https://getdaylink.com/buy/"))
        XCTAssertTrue(DayLinkCore.isUpdateURLAllowed("https://www.getdaylink.com/buy/"))
        XCTAssertTrue(DayLinkCore.isUpdateURLAllowed("https://payhip.com/b/70YV8"))
        XCTAssertTrue(DayLinkCore.isUpdateURLAllowed("https://www.payhip.com/checkout"))
    }

    func testUpdateURLRejectsEverythingElse() {
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("http://daylink.brockbrown.org/buy/")) // not https
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("https://evil.example.com/buy/"))
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("https://payhip.com.evil.example.com/"))
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("https://getdaylink.com.evil.example.com/"))
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("https://notpayhip.com/"))
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed("not a url"))
        XCTAssertFalse(DayLinkCore.isUpdateURLAllowed(""))
    }

    // MARK: Frame rates and bitrate

    func testBitrateFollowsFrameRate() {
        XCTAssertEqual(DayLinkCore.bitrateMbit(forFps: 60), 24)
        XCTAssertEqual(DayLinkCore.bitrateMbit(forFps: 100), 40)
        XCTAssertEqual(DayLinkCore.bitrateMbit(forFps: 120), 48)
    }

    func testFrameRateCoercion() {
        XCTAssertEqual(DayLinkCore.coercedFrameRate(60), 60)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(100), 100)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(120), 120)
        // The audit's bug: a raw display rate must never survive.
        XCTAssertEqual(DayLinkCore.coercedFrameRate(75), 60)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(90), 60)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(119), 100)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(240), 120)
        XCTAssertEqual(DayLinkCore.coercedFrameRate(30), 60)
    }

    func testDefaultFrameRateForDisplay() {
        XCTAssertEqual(DayLinkCore.defaultFrameRate(forDisplayHz: 60), 60)
        XCTAssertEqual(DayLinkCore.defaultFrameRate(forDisplayHz: 100), 100)
        XCTAssertEqual(DayLinkCore.defaultFrameRate(forDisplayHz: 120), 120)
        XCTAssertEqual(DayLinkCore.defaultFrameRate(forDisplayHz: 144), 120)
        XCTAssertEqual(DayLinkCore.defaultFrameRate(forDisplayHz: 59), 60)
    }

    // MARK: Firmware policy (DL-003)

    func testFirmwarePolicy() {
        XCTAssertEqual(DayLinkCore.firmwareVerdict(for: "01.00.1600"), .supported)
        XCTAssertEqual(DayLinkCore.firmwareVerdict(for: "01.00.1500"), .unsupported)
        XCTAssertEqual(DayLinkCore.firmwareVerdict(for: "02.00.0000"), .unsupported)
        XCTAssertEqual(DayLinkCore.firmwareVerdict(for: ""), .unknown)
    }

    // MARK: Stream readiness (DL-007 / UPD-02)

    func testShownFramesParsing() {
        XCTAssertEqual(DayLinkCore.shownFrames(inStatsLine: "sent 181 AU | shown 180 (60 fps) | cap->sent 15/24 ms"), 180)
        // The field case: a starved stream reports shown 0 — parsed as
        // 0, so the app can refuse to call it Streaming.
        XCTAssertEqual(DayLinkCore.shownFrames(inStatsLine: "sent 1 AU | shown 0 (0 fps) | cap->sent 796/796 ms"), 0)
        XCTAssertNil(DayLinkCore.shownFrames(inStatsLine: "[eyepiece] client connected"))
        XCTAssertNil(DayLinkCore.shownFrames(inStatsLine: "rx 60.0 fps, 2.74 Mbit/s, dropped 0"))
    }

    func testSentAUsParsing() {
        XCTAssertEqual(DayLinkCore.sentAUs(inStatsLine: "sent 181 AU | shown 180 (60 fps) | cap->sent 15/24 ms"), 181)
        XCTAssertEqual(DayLinkCore.sentAUs(inStatsLine: "sent 0 AU | shown 152 (51 fps) | rtt 6/9 ms"), 0)
        XCTAssertNil(DayLinkCore.sentAUs(inStatsLine: "[eyepiece] client connected"))
        XCTAssertNil(DayLinkCore.sentAUs(inStatsLine: "rx 60.0 fps, 2.74 Mbit/s, dropped 0"))
    }

    // The Dec 6, 2026 measurement trap: "shown" counts the splash
    // (logo) frames, so a logo-only session reported shown ~152 at a
    // healthy cadence while its live "sent" counter never moved off
    // 0 — and the app called it Streaming. Promotion must require
    // live evidence: sent > 0 together with shown > 0.
    func testSplashOnlyStatsLineDoesNotPromote() {
        let trap = "sent 0 AU | shown 152 (51 fps) | rtt 6/9 ms | decode 3.1 ms | q 0 drop 0"
        XCTAssertFalse(DayLinkCore.isLiveStreamStats(inStatsLine: trap))
        // Shown alone would have (wrongly) passed the old rule.
        XCTAssertEqual(DayLinkCore.shownFrames(inStatsLine: trap), 152)
        XCTAssertEqual(DayLinkCore.sentAUs(inStatsLine: trap), 0)
    }

    func testLiveStatsLinePromotes() {
        // The verified healthy signature (Dec 2, 2026): sent ≈ shown.
        XCTAssertTrue(DayLinkCore.isLiveStreamStats(inStatsLine: "sent 180 AU | shown 180 (60 fps) | cap->sent 15/24 ms | rtt 6/9 ms | decode 2.8 ms | q 0 drop 0"))
        // At the audit's takeover threshold: sent ≥ 150 with shown > 0.
        XCTAssertTrue(DayLinkCore.isLiveStreamStats(inStatsLine: "sent 150 AU | shown 149 (50 fps) | cap->sent 12/20 ms"))
        // Live AUs sent but nothing shown yet is not a stream either.
        XCTAssertFalse(DayLinkCore.isLiveStreamStats(inStatsLine: "sent 180 AU | shown 0 (0 fps) | cap->sent 15/24 ms"))
        // Not a stats line at all.
        XCTAssertFalse(DayLinkCore.isLiveStreamStats(inStatsLine: "splash: live stream taking over on a fresh connection"))
    }

    // MARK: Diagnostics redaction (§12)

    func testRedaction() {
        let home = "/Users/someone"
        let serial = "e3t_zv902SECRET"
        let text = "log at \(home)/Library/Logs/DayLink/x.log, goggles \(serial) ok"
        let out = DayLinkCore.redact(text, home: home, serial: serial)
        XCTAssertFalse(out.contains(home))
        XCTAssertFalse(out.contains(serial))
        XCTAssertTrue(out.contains("~/Library/Logs/DayLink/x.log"))
        XCTAssertTrue(out.contains("goggles-…ET"))
    }

    func testRedactionWithNoSerial() {
        let out = DayLinkCore.redact("path /Users/a/b", home: "/Users/a", serial: "")
        XCTAssertEqual(out, "path ~/b")
    }
}
