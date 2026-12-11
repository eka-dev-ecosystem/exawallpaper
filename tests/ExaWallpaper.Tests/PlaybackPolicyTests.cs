using System.Drawing;
using ExaWallpaper.Models;
using ExaWallpaper.Services;
using Xunit;

namespace ExaWallpaper.Tests;

public class PlaybackPolicyTests
{
    private static readonly Rectangle Monitor1 = new(0, 0, 1920, 1080);
    private static readonly Rectangle Monitor2 = new(1920, 0, 1920, 1080);
    private static readonly Rectangle SpanBoth = new(0, 0, 3840, 1080);

    private static AppConfig DefaultConfig(string mode = "Duplicate") => new()
    {
        VideoPath = @"C:\dummy\video.mp4",
        MultiMonitorMode = mode,
        AutoPauseOnFullscreen = true,
        AutoPauseOnBattery = true
    };

    private static WallpaperState ActiveState() => new()
    {
        CurrentVideoPath = @"C:\dummy\video.mp4"
    };

    [Fact]
    public void PlaysNormally_WhenNoPauseConditionActive()
    {
        var cfg = DefaultConfig();
        var state = ActiveState();

        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, null));
        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor2, null));
    }

    [Fact]
    public void PausesAllMonitors_WhenUserPausedOrSuspendedOrSessionLocked()
    {
        var cfg = DefaultConfig();
        var state = ActiveState();

        state.IsPausedByUser = true;
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, null));
        state.IsPausedByUser = false;

        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, isSuspended: true, false, false, Monitor1, null));
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, isSessionLocked: true, false, Monitor1, null));
    }

    [Fact]
    public void BatteryAutoPause_RespectsToggleImmediately_EvenIfStateWasPaused()
    {
        var cfg = DefaultConfig();
        var state = ActiveState();
        state.IsPausedByPower = true;

        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, isOnBattery: true, Monitor1, null));

        // Disabling AutoPauseOnBattery must immediately allow playback without waiting for AC event
        cfg.AutoPauseOnBattery = false;
        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, isOnBattery: true, Monitor1, null));
    }

    [Fact]
    public void FullscreenOnMonitor2_PausesOnlyMonitor2_KeepsMonitor1Playing()
    {
        var cfg = DefaultConfig("Duplicate");
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, Monitor2));
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor2, Monitor2));
    }

    [Fact]
    public void FullscreenOnMonitor1_PausesOnlyMonitor1_KeepsMonitor2Playing()
    {
        var cfg = DefaultConfig("PerMonitor");
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, Monitor1));
        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor2, Monitor1));
    }

    [Fact]
    public void FullscreenInSpanMode_PausesSpanWindow_WhenEitherMonitorCovered()
    {
        var cfg = DefaultConfig("Span");
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, SpanBoth, Monitor1));
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, SpanBoth, Monitor2));
    }

    [Fact]
    public void DisablingAutoPauseOnFullscreen_ResumesImmediately()
    {
        var cfg = DefaultConfig("Duplicate");
        cfg.AutoPauseOnFullscreen = false;
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        Assert.True(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, Monitor1));
    }

    [Fact]
    public void FullscreenDetector_ExcludesWindows11ShellAndSwitcherClasses()
    {
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("Progman"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("WorkerW"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("SHELLDLL_DefView"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("XamlExplorerHostIslandWindow"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("TaskSwitcherWnd"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("MultitaskingViewFrame"));
        Assert.True(FullscreenDetectorService.IsShellOrDesktopClass("NotifyIconOverflowWindow"));
        Assert.False(FullscreenDetectorService.IsShellOrDesktopClass("Chrome_WidgetWin_1"));
    }

    [Fact]
    public void FullscreenDetector_CoversBounds_ChecksExactCoverage()
    {
        Assert.True(FullscreenDetectorService.CoversBounds(new Rectangle(0, 0, 1920, 1080), Monitor1));
        Assert.False(FullscreenDetectorService.CoversBounds(new Rectangle(0, 0, 1920, 1040), Monitor1));
        Assert.False(FullscreenDetectorService.CoversBounds(new Rectangle(100, 100, 1280, 720), Monitor1));
        Assert.True(FullscreenDetectorService.CoversBounds(new Rectangle(1920, 0, 1920, 1080), Monitor2));
    }

    [Fact]
    public void FullscreenDetector_DistinguishesTrueFullscreenFromMaximizedWindow()
    {
        long normalMaximizedStyle = NativeMethods.WS_VISIBLE | NativeMethods.WS_CAPTION;
        long borderlessFullscreenStyle = NativeMethods.WS_VISIBLE | NativeMethods.WS_POPUP;

        Assert.False(FullscreenDetectorService.IsTrueFullscreenWindow(normalMaximizedStyle, Monitor1, Monitor1));
        Assert.True(FullscreenDetectorService.IsTrueFullscreenWindow(borderlessFullscreenStyle, Monitor1, Monitor1));
        Assert.False(FullscreenDetectorService.IsTrueFullscreenWindow(borderlessFullscreenStyle, new Rectangle(100, 100, 1280, 720), Monitor1));
    }

    [Fact]
    public void FullscreenDetector_CoversMonitorArea_DetectsMaximizedWindowOverWorkingArea()
    {
        var workingAreaWithTaskbar = new Rectangle(0, 0, 1920, 1040);
        var maximizedRect = new Rectangle(0, 0, 1920, 1040);

        Assert.True(FullscreenDetectorService.CoversMonitorArea(maximizedRect, Monitor1, workingAreaWithTaskbar, isZoomed: true));
        Assert.False(FullscreenDetectorService.CoversMonitorArea(maximizedRect, Monitor1, workingAreaWithTaskbar, isZoomed: false));
    }

    [Fact]
    public void TrueFullscreen_PausesAllMonitors_EvenUncoveredSecondary()
    {
        var cfg = DefaultConfig("Duplicate");
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        var covered = new[] { Monitor1 };
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, covered, hasTrueFullscreenApp: true));
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor2, covered, hasTrueFullscreenApp: true));
    }

    [Fact]
    public void MultiMonitorOcclusion_PausesAllCoveredMonitorsSimultaneously()
    {
        var cfg = DefaultConfig("Duplicate");
        var state = ActiveState();
        state.IsPausedByFullscreen = true;

        var bothCovered = new[] { Monitor1, Monitor2 };
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor1, bothCovered, hasTrueFullscreenApp: false));
        Assert.False(PlaybackPolicy.ShouldWindowPlay(cfg, state, false, false, false, Monitor2, bothCovered, hasTrueFullscreenApp: false));
    }

    [Fact]
    public void CanUseSingleWindowDuplicate_ValidatesLayouts()
    {
        Assert.False(PlaybackPolicy.CanUseSingleWindowDuplicate(new[] { Monitor1 }));
        Assert.True(PlaybackPolicy.CanUseSingleWindowDuplicate(new[] { Monitor1, Monitor2 }));
        Assert.True(PlaybackPolicy.CanUseSingleWindowDuplicate(new[] { new Rectangle(-1920, 0, 1920, 1080), Monitor1 }));
        // Huge empty gap between diagonal monitors should fall back to separate windows
        Assert.False(PlaybackPolicy.CanUseSingleWindowDuplicate(new[] { Monitor1, new Rectangle(1920, 1080, 1920, 1080) }));
    }

    [Fact]
    public void BuildDuplicatePlayerHtml_ComputesRelativeViewports_ForNegativeVirtualOrigin()
    {
        var leftMon = new Rectangle(-1920, 0, 1920, 1080);
        var virtualBounds = new Rectangle(-1920, 0, 3840, 1080);
        string html = ExaWallpaper.Views.WallpaperWindow.BuildDuplicatePlayerHtml(
            "https://wallpaper-1.assets/test.mp4",
            "UniformToFill",
            isMuted: true,
            volume: 0.5,
            shouldPlay: true,
            virtualBounds,
            new[] { leftMon, Monitor1 });

        Assert.Contains("width='3840' height='1080'", html);
        Assert.Contains("{x:0,y:0,w:1920,h:1080},{x:1920,y:0,w:1920,h:1080}", html);
        Assert.Contains("webgl2", html);
        Assert.Contains("__exaPause", html);
        Assert.Contains("__exaPlay", html);
        Assert.Contains("__exaSync", html);
    }
}
