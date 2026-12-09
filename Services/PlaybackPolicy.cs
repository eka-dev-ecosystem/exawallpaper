using System.Drawing;
using ExaWallpaper.Models;

namespace ExaWallpaper.Services;

internal static class PlaybackPolicy
{
    public static bool ShouldWindowPlay(
        AppConfig config,
        WallpaperState state,
        bool isSuspended,
        bool isSessionLocked,
        bool isOnBattery,
        Rectangle windowBounds,
        Rectangle? fullscreenCoveredBounds)
    {
        if (string.IsNullOrEmpty(state.CurrentVideoPath) && config.MultiMonitorMode != "PerMonitor")
        {
            return false;
        }

        if (state.IsPausedByUser || isSuspended || isSessionLocked)
        {
            return false;
        }

        if (config.AutoPauseOnBattery && (state.IsPausedByPower || isOnBattery))
        {
            return false;
        }

        if (config.AutoPauseOnFullscreen && state.IsPausedByFullscreen && fullscreenCoveredBounds.HasValue)
        {
            if (windowBounds == fullscreenCoveredBounds.Value || windowBounds.IntersectsWith(fullscreenCoveredBounds.Value))
            {
                return false;
            }
        }

        return true;
    }
}
