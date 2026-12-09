import AppKit
import CoreGraphics
import Foundation

public final class WorkspaceObserverService {
    public var onScreenSleepChanged: ((Bool) -> Void)?
    public var onFullscreenChanged: ((Bool) -> Void)?
    public var onCoveredScreensChanged: ((Set<Int>) -> Void)?

    public private(set) var lastCoveredScreens: Set<Int> = []

    private var observers: [NSObjectProtocol] = []
    private var distObservers: [NSObjectProtocol] = []
    private var pollingTimer: Timer?
    private var lastFullscreenState = false

    private static let ignoredOwners: Set<String> = [
        "Dock",
        "Window Server",
        "ExaWallpaper",
        "Finder",
        "Wallpaper",
        "WallpaperAgent",
        "Control Center",
        "Notification Center",
        "WindowManager"
    ]

    public init() {
        registerWorkspaceNotifications()
        startPolling()
    }

    deinit {
        stop()
    }

    public func startPolling() {
        pollingTimer?.invalidate()
        pollingTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.checkFullscreen()
        }
    }

    public func stop() {
        pollingTimer?.invalidate()
        pollingTimer = nil

        let nc = NSWorkspace.shared.notificationCenter
        observers.forEach { nc.removeObserver($0) }
        observers.removeAll()

        let dnc = DistributedNotificationCenter.default()
        distObservers.forEach { dnc.removeObserver($0) }
        distObservers.removeAll()
    }

    private func registerWorkspaceNotifications() {
        let wsCenter = NSWorkspace.shared.notificationCenter

        // Screen sleep
        observers.append(
            wsCenter.addObserver(
                forName: NSWorkspace.screensDidSleepNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.onScreenSleepChanged?(true)
            }
        )

        // Screen wake
        observers.append(
            wsCenter.addObserver(
                forName: NSWorkspace.screensDidWakeNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.onScreenSleepChanged?(false)
                self?.checkFullscreen()
            }
        )

        // Active Space changed (switching desktops or fullscreen spaces)
        observers.append(
            wsCenter.addObserver(
                forName: NSWorkspace.activeSpaceDidChangeNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                // Give OS a moment to settle window layout
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) {
                    self?.checkFullscreen()
                }
            }
        )

        // Screen lock/unlock via DistributedNotificationCenter
        let distCenter = DistributedNotificationCenter.default()
        distObservers.append(
            distCenter.addObserver(
                forName: NSNotification.Name("com.apple.screenIsLocked"),
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.onScreenSleepChanged?(true)
            }
        )

        distObservers.append(
            distCenter.addObserver(
                forName: NSNotification.Name("com.apple.screenIsUnlocked"),
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.onScreenSleepChanged?(false)
                self?.checkFullscreen()
            }
        )
    }

    public func checkFullscreen() {
        let screens = NSScreen.screens
        guard !screens.isEmpty else { return }

        guard let windowInfoList = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else {
            updateCoveredScreens([])
            return
        }

        let primaryHeight = screens[0].frame.height
        var candidateFrames: [CGRect] = []

        for info in windowInfoList {
            // Layer 0 is standard application window layer
            guard let layer = info[kCGWindowLayer as String] as? Int, layer == 0 else { continue }
            guard let ownerName = info[kCGWindowOwnerName as String] as? String else { continue }
            guard let alpha = info[kCGWindowAlpha as String] as? Double, alpha > 0.8 else { continue }

            if Self.ignoredOwners.contains(ownerName) {
                continue
            }

            if let boundsDict = info[kCGWindowBounds as String] as? [String: Any],
               let cgBounds = CGRect(dictionaryRepresentation: boundsDict as CFDictionary) {
                let winFrame = PlaybackPolicy.convertCGToAppKitRect(cgBounds, primaryScreenHeight: primaryHeight)
                candidateFrames.append(winFrame)
            }
        }

        let covered = PlaybackPolicy.detectCoveredScreenIndices(
            screenFrames: screens.map(\.frame),
            windowFrames: candidateFrames
        )
        updateCoveredScreens(covered)
    }

    private func updateCoveredScreens(_ covered: Set<Int>) {
        if covered != lastCoveredScreens {
            lastCoveredScreens = covered
            onCoveredScreensChanged?(covered)
        }

        let isFullscreen = !covered.isEmpty
        if isFullscreen != lastFullscreenState {
            lastFullscreenState = isFullscreen
            onFullscreenChanged?(isFullscreen)
        }
    }
}
