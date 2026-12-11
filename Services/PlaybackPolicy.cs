using System.Collections.Generic;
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
        IReadOnlyCollection<Rectangle>? covered = fullscreenCoveredBounds.HasValue
            ? new[] { fullscreenCoveredBounds.Value }
            : null;
        return ShouldWindowPlay(config, state, isSuspended, isSessionLocked, isOnBattery, windowBounds, covered, hasTrueFullscreenApp: false);
    }

    public static bool ShouldWindowPlay(
        AppConfig config,
        WallpaperState state,
        bool isSuspended,
        bool isSessionLocked,
        bool isOnBattery,
        Rectangle windowBounds,
        IReadOnlyCollection<Rectangle>? coveredScreenBounds,
        bool hasTrueFullscreenApp = false)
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

        if (config.AutoPauseOnFullscreen)
        {
            if (hasTrueFullscreenApp)
            {
                return false;
            }

            if (state.IsPausedByFullscreen && coveredScreenBounds != null && coveredScreenBounds.Count > 0)
            {
                foreach (var covered in coveredScreenBounds)
                {
                    if (windowBounds == covered || windowBounds.IntersectsWith(covered))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    public static bool CanUseSingleWindowDuplicate(IReadOnlyList<Rectangle> screens)
    {
        if (screens == null || screens.Count < 2)
        {
            return false;
        }

        int minX = int.MaxValue, minY = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue;
        long totalArea = 0;

        foreach (var s in screens)
        {
            if (s.Width <= 0 || s.Height <= 0) return false;
            if (s.Left < minX) minX = s.Left;
            if (s.Top < minY) minY = s.Top;
            if (s.Right > maxX) maxX = s.Right;
            if (s.Bottom > maxY) maxY = s.Bottom;
            totalArea += (long)s.Width * s.Height;
        }

        long boundingW = (long)maxX - minX;
        long boundingH = (long)maxY - minY;
        if (boundingW <= 0 || boundingH <= 0 || boundingW > 7680 || boundingH > 4320)
        {
            return false;
        }

        long boundingArea = boundingW * boundingH;
        return boundingArea <= totalArea * 1.5;
    }
}
