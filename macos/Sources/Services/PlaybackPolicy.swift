import CoreGraphics
import Foundation

public struct PlaybackPolicy {
    public static func shouldPlay(
        config: AppConfig,
        state: WallpaperState,
        coveredScreenIndices: Set<Int>,
        targetScreenIndices: [Int]
    ) -> Bool {
        if state.currentVideoPath == nil && config.multiMonitorMode != "PerMonitor" {
            return false
        }

        if state.isPausedByUser || state.isPausedByScreenSleep {
            return false
        }

        if config.autoPauseOnBattery && state.isPausedByPower {
            return false
        }

        if config.autoPauseOnFullscreen && !targetScreenIndices.isEmpty {
            let allTargetsCovered = targetScreenIndices.allSatisfy { coveredScreenIndices.contains($0) }
            if allTargetsCovered {
                return false
            }
        }

        return true
    }

    public static func convertCGToAppKitRect(_ cgRect: CGRect, primaryScreenHeight: CGFloat) -> CGRect {
        let appKitY = primaryScreenHeight - cgRect.origin.y - cgRect.height
        return CGRect(x: cgRect.origin.x, y: appKitY, width: cgRect.width, height: cgRect.height)
    }

    public static func detectCoveredScreenIndices(screenFrames: [CGRect], windowFrames: [CGRect]) -> Set<Int> {
        var covered = Set<Int>()
        for winFrame in windowFrames {
            for (index, sf) in screenFrames.enumerated() {
                let overlap = winFrame.intersection(sf)
                if !overlap.isNull &&
                   overlap.width >= (sf.width - 2) &&
                   overlap.height >= (sf.height - 2) {
                    covered.insert(index)
                }
            }
        }
        return covered
    }
}
