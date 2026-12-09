import AppKit
import Foundation

public final class WallpaperViewModel {
    public let configService: ConfigService
    public let desktopService: DesktopWindowService
    public let workspaceObserver: WorkspaceObserverService
    public let powerMonitor: PowerMonitorService

    public private(set) var config: AppConfig
    public private(set) var state: WallpaperState = WallpaperState()
    private var coveredScreenIndices: Set<Int> = []

    public var onStateChanged: ((WallpaperState) -> Void)?

    public init() {
        self.configService = ConfigService()
        self.config = configService.load()
        self.desktopService = DesktopWindowService()
        self.workspaceObserver = WorkspaceObserverService()
        self.powerMonitor = PowerMonitorService()

        setupListeners()

        if config.videoPath == nil || !FileManager.default.fileExists(atPath: config.videoPath!) {
            let preferredSamples = ["exa_purple_live", "sakurajima_mai_live", "gojo_satoru_live", "yae_miko_live"]
            for sampleName in preferredSamples {
                if let bundledSample = Bundle.main.path(forResource: sampleName, ofType: "mp4", inDirectory: "sample-wallpapers") {
                    config.videoPath = bundledSample
                    break
                }
            }
        }

        state.currentVideoPath = effectiveActiveVideoPath(for: config)
        state.isPausedByPower = config.autoPauseOnBattery && powerMonitor.isLowPowerModeEnabled

        desktopService.configure(with: config)
        workspaceObserver.checkFullscreen()
        evaluatePlayback()
    }

    private func effectiveActiveVideoPath(for cfg: AppConfig) -> String? {
        if let path = cfg.videoPath, FileManager.default.fileExists(atPath: path) {
            return path
        }
        if cfg.multiMonitorMode == "PerMonitor" {
            return cfg.monitorVideos.values.first { FileManager.default.fileExists(atPath: $0) }
        }
        return nil
    }

    private func setupListeners() {
        desktopService.onWindowsReconfigured = { [weak self] in
            self?.evaluatePlayback()
        }

        workspaceObserver.onScreenSleepChanged = { [weak self] isSleeping in
            guard let self = self else { return }
            self.state.isPausedByScreenSleep = isSleeping
            self.evaluatePlayback()
        }

        workspaceObserver.onCoveredScreensChanged = { [weak self] covered in
            guard let self = self else { return }
            self.coveredScreenIndices = covered
            if self.config.autoPauseOnFullscreen {
                self.state.isPausedByFullscreen = !covered.isEmpty
                self.evaluatePlayback()
            }
        }

        powerMonitor.onPowerStateChanged = { [weak self] isLowPower in
            guard let self = self else { return }
            if self.config.autoPauseOnBattery {
                self.state.isPausedByPower = isLowPower
                self.evaluatePlayback()
            }
        }
    }

    public func selectVideo(path: String) {
        guard FileManager.default.fileExists(atPath: path) else { return }
        config.videoPath = path
        configService.save(config)

        state.currentVideoPath = path
        state.isPausedByUser = false
        desktopService.loadVideo(path: path)
        evaluatePlayback()
    }

    public func togglePlayPause() {
        state.isPausedByUser = !state.isPausedByUser
        evaluatePlayback()
    }

    public func toggleMute() {
        config.isMuted = !config.isMuted
        configService.save(config)
        desktopService.setMuted(config.isMuted)
        notifyState()
    }

    public func updateConfig(_ newConfig: AppConfig) {
        let videoChanged = newConfig.videoPath != config.videoPath
        let multiMonitorChanged = newConfig.multiMonitorMode != config.multiMonitorMode
        let monitorVideosChanged = newConfig.monitorVideos != config.monitorVideos
        let scalingChanged = newConfig.scalingMode != config.scalingMode

        self.config = newConfig
        configService.save(newConfig)

        if !newConfig.autoPauseOnFullscreen {
            state.isPausedByFullscreen = false
        } else {
            workspaceObserver.checkFullscreen()
            coveredScreenIndices = workspaceObserver.lastCoveredScreens
            state.isPausedByFullscreen = !coveredScreenIndices.isEmpty
        }

        if !newConfig.autoPauseOnBattery {
            state.isPausedByPower = false
        } else {
            state.isPausedByPower = powerMonitor.isLowPowerModeEnabled
        }

        if multiMonitorChanged || monitorVideosChanged || videoChanged {
            state.currentVideoPath = effectiveActiveVideoPath(for: newConfig)
            state.isPausedByUser = false
            desktopService.configure(with: newConfig)
        } else {
            desktopService.setMuted(newConfig.isMuted)
            desktopService.setVolume(Float(newConfig.volume))
            if scalingChanged {
                desktopService.setScalingMode(newConfig.scalingMode)
            }
        }

        evaluatePlayback()
    }

    private func evaluatePlayback() {
        let anyPlaying = desktopService.applyPlaybackPolicy(
            config: config,
            state: state,
            coveredScreenIndices: coveredScreenIndices
        )
        state.isPlaying = anyPlaying
        notifyState()
    }

    private func notifyState() {
        onStateChanged?(state)
    }
}
