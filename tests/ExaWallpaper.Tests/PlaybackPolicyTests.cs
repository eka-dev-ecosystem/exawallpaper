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
}
