using System.Drawing;
using System.IO;
using ExaWallpaper.Models;
using ExaWallpaper.Services;
using ExaWallpaper.Views;
using Xunit;

namespace ExaWallpaper.Tests;

public class ConfigAndAssetsTests
{
    [Fact]
    public void ConfigService_RoundTripsValidConfig_AndRecoversFromCorruptJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExaWallpaperTests_" + Guid.NewGuid().ToString("N"));
        string configFile = Path.Combine(tempDir, "config.json");
        try
        {
            var svc = new ConfigService(configFile);
            var initial = svc.Load();
            Assert.True(File.Exists(configFile));
            Assert.Equal("Span", initial.MultiMonitorMode);

            initial.MultiMonitorMode = "PerMonitor";
            initial.AutoPauseOnFullscreen = false;
            initial.Volume = 0.75;
            initial.MonitorVideos["0"] = @"C:\a.mp4";
            initial.MonitorVideos["1"] = @"C:\b.mp4";
            svc.Save(initial);

            var loaded = svc.Load();
            Assert.Equal("PerMonitor", loaded.MultiMonitorMode);
            Assert.False(loaded.AutoPauseOnFullscreen);
            Assert.Equal(0.75, loaded.Volume);
            Assert.Equal(@"C:\a.mp4", loaded.MonitorVideos["0"]);
            Assert.Equal(@"C:\b.mp4", loaded.MonitorVideos["1"]);

            // Corrupt JSON must not crash; should fall back to default config cleanly
            File.WriteAllText(configFile, "{ this is invalid json");
            var recovered = svc.Load();
            Assert.NotNull(recovered);
            Assert.Equal("Span", recovered.MultiMonitorMode);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BuildVideoUrl_EscapesSpecialCharactersIncludingApostrophesAndSpaces()
    {
        string url = WallpaperWindow.BuildVideoUrl("wallpaper-1.assets", "kaguya's theme #1 (100%).mp4");
        Assert.Equal("https://wallpaper-1.assets/kaguya%27s%20theme%20%231%20%28100%25%29.mp4", url);
        Assert.DoesNotContain("'", url);
    }

    [Fact]
    public void BuildPlayerHtml_RespectsInitialPlayStateAndStretchModes()
    {
        string htmlPlay = WallpaperWindow.BuildPlayerHtml("https://wallpaper-1.assets/test.mp4", "UniformToFill", true, 0.5, shouldPlay: true);
        Assert.Contains("autoplay", htmlPlay);
        Assert.Contains("let desiredPlay = true;", htmlPlay);
        Assert.Contains("object-fit: cover;", htmlPlay);
        Assert.Contains("window.__exaPause", htmlPlay);
        Assert.Contains("window.__exaPlay", htmlPlay);
        Assert.Contains("window.__exaSync", htmlPlay);
        Assert.Contains("__EXA_READY__", htmlPlay);

        string htmlPaused = WallpaperWindow.BuildPlayerHtml("https://wallpaper-2.assets/test.mp4", "Uniform", false, 0.85, shouldPlay: false);
        Assert.DoesNotContain("autoplay", htmlPaused);
        Assert.Contains("let desiredPlay = false;", htmlPaused);
        Assert.Contains("object-fit: contain;", htmlPaused);
        Assert.Contains("v.volume = 0.85;", htmlPaused);
    }

    [Fact]
    public void BrandAssets_AppIcoAndAppPngExistAndLoadAtSmallTraySize()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string icoPath = Path.Combine(repoRoot, "Resources", "app.ico");
        string pngPath = Path.Combine(repoRoot, "Resources", "app.png");

        Assert.True(File.Exists(icoPath), $"Missing {icoPath}");
        Assert.True(File.Exists(pngPath), $"Missing {pngPath}");

        using var smallIcon = new Icon(icoPath, new Size(16, 16));
        Assert.Equal(16, smallIcon.Width);
        Assert.Equal(16, smallIcon.Height);

        using var largePng = Image.FromFile(pngPath);
        Assert.Equal(1024, largePng.Width);
        Assert.Equal(1024, largePng.Height);
    }
}
