import CoreGraphics
import XCTest
@testable import ExaWallpaper

final class ExaWallpaperTests: XCTestCase {
    func testCGToAppKitCoordinateConversionSingleAndDualMonitor() {
        // Primary display 1680x1050 at (0,0); secondary 1920x1080 at AppKit (1680, 84) => CG (1680, -114)
        let primaryHeight: CGFloat = 1050

        let cgPrimaryWindow = CGRect(x: 0, y: 0, width: 1680, height: 1050)
        let appKitPrimary = PlaybackPolicy.convertCGToAppKitRect(cgPrimaryWindow, primaryScreenHeight: primaryHeight)
        XCTAssertEqual(appKitPrimary, CGRect(x: 0, y: 0, width: 1680, height: 1050))

        let cgSecondaryWindow = CGRect(x: 1680, y: -114, width: 1920, height: 1080)
        let appKitSecondary = PlaybackPolicy.convertCGToAppKitRect(cgSecondaryWindow, primaryScreenHeight: primaryHeight)
        XCTAssertEqual(appKitSecondary, CGRect(x: 1680, y: 84, width: 1920, height: 1080))
    }

    func testDetectCoveredScreensUsesIntersectionAreaNotEdgeTouch() {
        let screen0 = CGRect(x: 0, y: 0, width: 1680, height: 1050)
        let screen1 = CGRect(x: 1680, y: 84, width: 1920, height: 1080)

        // Fullscreen window on Screen 1 that slightly bleeds 1px onto Screen 0 must ONLY mark Screen 1 covered
        let fullscreenOnScreen1 = CGRect(x: 1679, y: 84, width: 1921, height: 1080)
        let covered = PlaybackPolicy.detectCoveredScreenIndices(
            screenFrames: [screen0, screen1],
            windowFrames: [fullscreenOnScreen1]
        )
        XCTAssertEqual(covered, [1])
        XCTAssertFalse(covered.contains(0))

        // Non-fullscreen window on Screen 0 should mark neither screen covered
        let normalWindow = CGRect(x: 100, y: 100, width: 1200, height: 800)
        XCTAssertTrue(
            PlaybackPolicy.detectCoveredScreenIndices(
                screenFrames: [screen0, screen1],
                windowFrames: [normalWindow]
            ).isEmpty
        )
    }

    func testPlaybackPolicyPerMonitorFullscreenOnlyPausesCoveredMonitor() {
        let config = AppConfig(
            videoPath: "/tmp/test.mp4",
            autoPauseOnFullscreen: true,
            autoPauseOnBattery: true,
            multiMonitorMode: "PerMonitor"
        )
        var state = WallpaperState()
        state.currentVideoPath = "/tmp/test.mp4"
        state.isPausedByFullscreen = true

        // Monitor 1 has fullscreen app; Monitor 0 must keep playing while Monitor 1 pauses
        XCTAssertTrue(
            PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [1], targetScreenIndices: [0])
        )
        XCTAssertFalse(
            PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [1], targetScreenIndices: [1])
        )
    }

    func testPlaybackPolicyDuplicateAndSpanOnlyPauseWhenAllScreensCovered() {
        let config = AppConfig(
            videoPath: "/tmp/test.mp4",
            autoPauseOnFullscreen: true,
            multiMonitorMode: "Duplicate"
        )
        var state = WallpaperState()
        state.currentVideoPath = "/tmp/test.mp4"

        // Only 1 of 2 displays covered => keep playing for visible monitor
        XCTAssertTrue(
            PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [1], targetScreenIndices: [0, 1])
        )
        // Both displays covered => pause shared player
        XCTAssertFalse(
            PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [0, 1], targetScreenIndices: [0, 1])
        )
        // Auto-pause disabled => keep playing even when both covered
        var disabledConfig = config
        disabledConfig.autoPauseOnFullscreen = false
        XCTAssertTrue(
            PlaybackPolicy.shouldPlay(config: disabledConfig, state: state, coveredScreenIndices: [0, 1], targetScreenIndices: [0, 1])
        )
    }

    func testPlaybackPolicyRespectsUserPauseSleepAndBattery() {
        let config = AppConfig(
            videoPath: "/tmp/test.mp4",
            autoPauseOnFullscreen: true,
            autoPauseOnBattery: true,
            multiMonitorMode: "PrimaryOnly"
        )
        var state = WallpaperState()
        state.currentVideoPath = "/tmp/test.mp4"

        XCTAssertTrue(PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [], targetScreenIndices: [0]))

        state.isPausedByUser = true
        XCTAssertFalse(PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [], targetScreenIndices: [0]))
        state.isPausedByUser = false

        state.isPausedByScreenSleep = true
        XCTAssertFalse(PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [], targetScreenIndices: [0]))
        state.isPausedByScreenSleep = false

        state.isPausedByPower = true
        XCTAssertFalse(PlaybackPolicy.shouldPlay(config: config, state: state, coveredScreenIndices: [], targetScreenIndices: [0]))

        var ignoreBattery = config
        ignoreBattery.autoPauseOnBattery = false
        XCTAssertTrue(PlaybackPolicy.shouldPlay(config: ignoreBattery, state: state, coveredScreenIndices: [], targetScreenIndices: [0]))
    }

    func testAppConfigRoundTripCodable() throws {
        let original = AppConfig(
            videoPath: "/Users/test/exa_purple_live.mp4",
            isMuted: false,
            volume: 0.75,
            scalingMode: "AspectFill",
            autoPauseOnFullscreen: true,
            autoPauseOnBattery: false,
            multiMonitorMode: "PerMonitor",
            monitorVideos: ["0": "/a.mp4", "1": "/b.mp4"],
            runAtStartup: true
        )

        let data = try JSONEncoder().encode(original)
        let decoded = try JSONDecoder().decode(AppConfig.self, from: data)
        XCTAssertEqual(decoded, original)
    }
}
