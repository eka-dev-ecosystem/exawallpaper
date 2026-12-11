using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using ExaWallpaper.Models;
using ExaWallpaper.Services;
using ExaWallpaper.Views;
using Application = System.Windows.Application;

namespace ExaWallpaper;

public partial class App : Application
{
    private NotifyIcon? _notifyIcon;
    private readonly List<WallpaperWindow> _wallpaperWindows = new();
    private SettingsWindow? _settingsWindow;

    private ConfigService _configService = null!;
    private WallpaperWindowService _windowService = null!;
    private FullscreenDetectorService _fullscreenDetector = null!;
    private PowerMonitorService _powerMonitor = null!;

    private AppConfig _config = null!;
    private readonly WallpaperState _state = new();
    private DateTime _lastRecoveryUtc = DateTime.MinValue;
    private System.Windows.Threading.DispatcherTimer? _displayDebounceTimer;
    private bool _isShuttingDown;

    private ToolStripMenuItem? _playPauseMenuItem;
    private ToolStripMenuItem? _muteMenuItem;

    private static System.Threading.Mutex? _singleInstanceMutex;
    private static readonly uint WM_SHOW_SETTINGS = NativeMethods.RegisterWindowMessage("ExaWallpaper_ShowSettings_Message");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Global crash and exception logging to %APPDATA%\ExaWallpaper\error.log
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string logFolder = Path.Combine(appData, "ExaWallpaper");
        Directory.CreateDirectory(logFolder);
        string logFile = Path.Combine(logFolder, "error.log");

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            string msg = $"[UnhandledException] {args.ExceptionObject}";
            try { File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}: {msg}\n"); } catch { }
            System.Windows.MessageBox.Show(msg, "ExaWallpaper Error", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            string msg = $"[DispatcherUnhandledException] {args.Exception}";
            try { File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}: {msg}\n"); } catch { }
            System.Windows.MessageBox.Show(msg, "ExaWallpaper Error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        Log("App OnStartup started.");

        // Enforce single-instance on Windows
        bool isNewInstance = false;
        try
        {
            _singleInstanceMutex = new System.Threading.Mutex(true, "ExaWallpaper_SingleInstance_Mutex", out isNewInstance);
        }
        catch (AbandonedMutexException)
        {
            Log("Mutex was abandoned by previous instance; acquiring ownership.");
            isNewInstance = true;
        }
        catch (Exception ex)
        {
            Log($"Mutex acquisition error: {ex.Message}; proceeding as new instance.");
            isNewInstance = true;
        }

        if (!isNewInstance)
        {
            Log("Another instance of ExaWallpaper is already running. Broadcasting WM_SHOW_SETTINGS and exiting.");
            NativeMethods.PostMessage(new IntPtr(NativeMethods.HWND_BROADCAST), WM_SHOW_SETTINGS, IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        ComponentDispatcher.ThreadFilterMessage += (ref MSG msg, ref bool handled) =>
        {
            if (msg.message == WM_SHOW_SETTINGS)
            {
                Log("Received WM_SHOW_SETTINGS broadcast; opening SettingsWindow.");
                Dispatcher.Invoke(() => ShowSettings());
                handled = true;
            }
        };

        _configService = new ConfigService();
        _config = _configService.Load();

        // If no video is selected yet, check for bundled sample wallpaper
        if (string.IsNullOrEmpty(_config.VideoPath) || !File.Exists(_config.VideoPath))
        {
            string samplesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sample-wallpapers");
            string samplePath = Path.Combine(samplesDir, "exa_purple_live.mp4");
            if (!File.Exists(samplePath))
            {
                samplePath = Path.Combine(samplesDir, "gojo_satoru_live.mp4");
            }
            if (File.Exists(samplePath))
            {
                _config.VideoPath = samplePath;
                _configService.Save(_config);
            }
        }

        // Keep Windows Startup registry path synchronized with the currently running executable
        if (_config.RunAtStartup)
        {
            StartupService.SetStartup(true);
        }

        _windowService = new WallpaperWindowService();
        _fullscreenDetector = new FullscreenDetectorService(1000);
        _powerMonitor = new PowerMonitorService();
        _state.IsPausedByPower = _powerMonitor.IsSuspended || (_config.AutoPauseOnBattery && _powerMonitor.IsOnBattery);

        ReconfigureWallpaperWindows();
        InitializeTray();
        InitializeListeners();

        bool isStartupLaunch = false;
        foreach (var arg in e.Args)
        {
            if (arg.Equals("--startup", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--tray", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            {
                isStartupLaunch = true;
                break;
            }
        }

        if (!isStartupLaunch)
        {
            ShowSettings();
        }
    }

    private static void Log(string message)
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string logFolder = Path.Combine(appData, "ExaWallpaper");
            Directory.CreateDirectory(logFolder);
            string logFile = Path.Combine(logFolder, "debug.log");
            if (File.Exists(logFile) && new FileInfo(logFile).Length > 2 * 1024 * 1024)
            {
                string backupFile = Path.Combine(logFolder, "debug.old.log");
                File.Move(logFile, backupFile, overwrite: true);
            }
            File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}: [App] {message}\n");
        }
        catch { }
    }

    private void ReconfigureWallpaperWindows()
    {
        Log($"ReconfigureWallpaperWindows: Mode = '{_config.MultiMonitorMode}', DefaultVideo = '{_config.VideoPath}'");
        _state.CurrentVideoPath = _config.VideoPath;

        foreach (var win in _wallpaperWindows)
        {
            _windowService.DetachWallpaper(win);
        }
        _wallpaperWindows.Clear();

        switch (_config.MultiMonitorMode)
        {
            case "Span":
                // "ke 3 monitor jadi satu" - VirtualScreen spanning across all connected monitors
                var vs = SystemInformation.VirtualScreen;
                CreateWindowForBounds(vs.X, vs.Y, vs.Width, vs.Height, _config.VideoPath);
                break;

            case "PerMonitor":
                // "setiap monitor bisa beda beda" - Separate window for each screen with monitor-specific video
                var allScreens = Screen.AllScreens;
                for (int i = 0; i < allScreens.Length; i++)
                {
                    var s = allScreens[i];
                    string? video = _config.MonitorVideos.TryGetValue(i.ToString(), out var p) && File.Exists(p)
                        ? p
                        : _config.VideoPath;
                    CreateWindowForBounds(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, video);
                }
                break;

            case "PrimaryOnly":
                var primary = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                CreateWindowForBounds(primary.X, primary.Y, primary.Width, primary.Height, _config.VideoPath);
                break;

            default: // "Duplicate"
                var dupScreens = Screen.AllScreens;
                var dupRects = new List<System.Drawing.Rectangle>(dupScreens.Length);
                foreach (var s in dupScreens) dupRects.Add(s.Bounds);

                if (PlaybackPolicy.CanUseSingleWindowDuplicate(dupRects))
                {
                    var dupVs = SystemInformation.VirtualScreen;
                    CreateWindowForBounds(dupVs.X, dupVs.Y, dupVs.Width, dupVs.Height, _config.VideoPath, dupRects);
                }
                else
                {
                    foreach (var s in dupScreens)
                    {
                        CreateWindowForBounds(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, _config.VideoPath);
                    }
                }
                break;
        }

        EvaluatePlayback();
    }

    private void CreateWindowForBounds(int x, int y, int width, int height, string? videoPath, IReadOnlyList<System.Drawing.Rectangle>? duplicateViewports = null)
    {
        var win = _windowService.CreateWallpaper(x, y, width, height, duplicateViewports);
        win.SetMuted(_config.IsMuted);
        win.SetVolume(_config.Volume);
        win.SetStretchMode(_config.StretchMode);

        if (!string.IsNullOrEmpty(videoPath) && File.Exists(videoPath))
        {
            win.LoadVideo(videoPath);
        }

        _wallpaperWindows.Add(win);
    }

    private void InitializeTray()
    {
        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = "ExaWallpaper"
        };

        Icon? trayIcon = null;
        try
        {
            var resourceInfo = GetResourceStream(new Uri("pack://application:,,,/Resources/app.ico"));
            if (resourceInfo?.Stream != null)
            {
                using var stream = resourceInfo.Stream;
                trayIcon = new Icon(stream, SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex)
        {
            Log($"Failed to load embedded tray icon: {ex.Message}");
        }

        if (trayIcon == null)
        {
            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "app.ico");
            if (File.Exists(iconPath))
            {
                trayIcon = new Icon(iconPath, SystemInformation.SmallIconSize);
            }
            else if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
            {
                trayIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            }
        }

        _notifyIcon.Icon = trayIcon ?? SystemIcons.Application;

        var contextMenu = new ContextMenuStrip();

        _playPauseMenuItem = new ToolStripMenuItem("Pause", null, OnTogglePlayPause);
        _muteMenuItem = new ToolStripMenuItem(_config.IsMuted ? "Unmute" : "Mute", null, OnToggleMute);

        var settingsItem = new ToolStripMenuItem("Settings...", null, (s, e) => ShowSettings());
        var exitItem = new ToolStripMenuItem("Exit", null, (s, e) => ShutdownApp());

        contextMenu.Items.Add(_playPauseMenuItem);
        contextMenu.Items.Add(_muteMenuItem);
        contextMenu.Items.Add(new ToolStripSeparator());
        contextMenu.Items.Add(settingsItem);
        contextMenu.Items.Add(new ToolStripSeparator());
        contextMenu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = contextMenu;
        _notifyIcon.DoubleClick += (s, e) => ShowSettings();
        _notifyIcon.ShowBalloonTip(2000, "ExaWallpaper", "ExaWallpaper aktif di system tray.", ToolTipIcon.Info);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isShuttingDown) return;
            if (_displayDebounceTimer == null)
            {
                _displayDebounceTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(300)
                };
                _displayDebounceTimer.Tick += (ts, te) =>
                {
                    _displayDebounceTimer?.Stop();
                    if (!_isShuttingDown)
                    {
                        ReconfigureWallpaperWindows();
                    }
                };
            }
            _displayDebounceTimer.Stop();
            _displayDebounceTimer.Start();
        });
    }

    private void InitializeListeners()
    {
        _fullscreenDetector.FullscreenStateChanged += isFullscreen =>
        {
            if (_isShuttingDown) return;
            _state.IsPausedByFullscreen = _config.AutoPauseOnFullscreen && isFullscreen;
            EvaluatePlayback();
        };
        _fullscreenDetector.Start();

        _powerMonitor.PowerPauseStateChanged += shouldPause =>
        {
            if (_isShuttingDown) return;
            _state.IsPausedByPower = _powerMonitor.IsSuspended || (_config.AutoPauseOnBattery && shouldPause);
            EvaluatePlayback();
        };

        _powerMonitor.SessionLockStateChanged += isLocked =>
        {
            if (_isShuttingDown) return;
            Log($"Session lock state changed: IsLocked = {isLocked}");
            Dispatcher.BeginInvoke(() =>
            {
                if (_isShuttingDown) return;
                if (!isLocked)
                {
                    RecoverLostWallpaperWindows();
                }
                EvaluatePlayback();
            });
        };

        _powerMonitor.ResumedFromSleep += () =>
        {
            if (_isShuttingDown) return;
            Log("System resumed from sleep; verifying wallpaper windows.");
            Dispatcher.BeginInvoke(() =>
            {
                if (_isShuttingDown) return;
                RecoverLostWallpaperWindows();
                EvaluatePlayback();
            });
        };

        // Listen for display changes (monitors plugged / unplugged) with 300ms debounce
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Recover automatically if Explorer/Progman restarts and destroys wallpaper HWNDs
        _windowService.WallpaperHandlesLost += () =>
        {
            if (_isShuttingDown) return;
            Dispatcher.BeginInvoke(RecoverLostWallpaperWindows);
        };
    }

    private void RecoverLostWallpaperWindows()
    {
        if (_isShuttingDown || _wallpaperWindows.Count == 0) return;

        bool anyDead = false;
        foreach (var win in _wallpaperWindows)
        {
            if (!win.IsAlive)
            {
                anyDead = true;
                break;
            }
        }
        if (!anyDead) return;

        if ((DateTime.UtcNow - _lastRecoveryUtc).TotalSeconds < 3) return;
        if (_windowService.FindProgman() == IntPtr.Zero) return;

        _lastRecoveryUtc = DateTime.UtcNow;
        Log("RecoverLostWallpaperWindows: recreating wallpaper window(s) after desktop layer reset.");
        ReconfigureWallpaperWindows();
    }

    private void EvaluatePlayback()
    {
        if (_isShuttingDown) return;

        var coveredBounds = _fullscreenDetector.CoveredScreenBounds;
        bool hasTrueFullscreen = _fullscreenDetector.HasTrueFullscreenApp;
        int playingCount = 0;

        foreach (var win in _wallpaperWindows)
        {
            bool shouldPlayWindow;
            if (win.DuplicateViewports.Count >= 2)
            {
                // Single-decoder Duplicate window plays if ANY monitor viewport is unobstructed
                shouldPlayWindow = false;
                foreach (var vp in win.DuplicateViewports)
                {
                    if (PlaybackPolicy.ShouldWindowPlay(
                        _config,
                        _state,
                        _powerMonitor.IsSuspended,
                        _powerMonitor.IsSessionLocked,
                        _powerMonitor.IsOnBattery,
                        vp,
                        coveredBounds,
                        hasTrueFullscreen))
                    {
                        shouldPlayWindow = true;
                        break;
                    }
                }
            }
            else
            {
                shouldPlayWindow = PlaybackPolicy.ShouldWindowPlay(
                    _config,
                    _state,
                    _powerMonitor.IsSuspended,
                    _powerMonitor.IsSessionLocked,
                    _powerMonitor.IsOnBattery,
                    win.ScreenBounds,
                    coveredBounds,
                    hasTrueFullscreen);
            }

            if (shouldPlayWindow)
            {
                win.Play();
                playingCount++;
            }
            else
            {
                win.Pause();
            }
        }

        Log($"EvaluatePlayback: UserPaused={_state.IsPausedByUser}, PowerPaused={_state.IsPausedByPower}, Locked={_powerMonitor.IsSessionLocked}, Occluded={_state.IsPausedByFullscreen} (TrueFS={hasTrueFullscreen}, Covered={coveredBounds.Count}), Playing={playingCount}/{_wallpaperWindows.Count}");

        _state.IsPlaying = playingCount > 0;
        if (_playPauseMenuItem != null)
        {
            _playPauseMenuItem.Text = _state.IsPlaying ? "Pause" : "Play";
        }
    }

    private void OnTogglePlayPause(object? sender, EventArgs e)
    {
        _state.IsPausedByUser = !_state.IsPausedByUser;
        EvaluatePlayback();
    }

    private void OnToggleMute(object? sender, EventArgs e)
    {
        _config.IsMuted = !_config.IsMuted;
        _configService.Save(_config);
        foreach (var win in _wallpaperWindows)
        {
            win.SetMuted(_config.IsMuted);
        }

        if (_muteMenuItem != null)
        {
            _muteMenuItem.Text = _config.IsMuted ? "Unmute" : "Mute";
        }
    }

    private void ShowSettings()
    {
        if (_settingsWindow != null && _settingsWindow.IsVisible)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_config, _configService);
        _settingsWindow.ConfigApplied += updatedConfig =>
        {
            _config = updatedConfig;
            if (!_config.AutoPauseOnFullscreen)
            {
                _state.IsPausedByFullscreen = false;
            }
            else
            {
                _state.IsPausedByFullscreen = _fullscreenDetector.IsFullscreenAppRunning;
            }

            _state.IsPausedByPower = _powerMonitor.IsSuspended || (_config.AutoPauseOnBattery && _powerMonitor.IsOnBattery);

            ReconfigureWallpaperWindows();

            if (_muteMenuItem != null)
            {
                _muteMenuItem.Text = updatedConfig.IsMuted ? "Unmute" : "Mute";
            }
        };

        _settingsWindow.Topmost = true;
        _settingsWindow.Show();
        _settingsWindow.Activate();
        _settingsWindow.Focus();
        _settingsWindow.Topmost = false;
    }

    private void ShutdownApp()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _displayDebounceTimer?.Stop();
        _displayDebounceTimer = null;

        _fullscreenDetector?.Stop();
        _powerMonitor?.Dispose();
        foreach (var win in _wallpaperWindows)
        {
            _windowService?.DetachWallpaper(win);
        }
        _wallpaperWindows.Clear();

        _windowService?.RestoreDesktop();

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isShuttingDown = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _displayDebounceTimer?.Stop();
        Log($"App OnExit called with exitCode: {e.ApplicationExitCode}");
        _windowService?.RestoreDesktop();
        if (_singleInstanceMutex != null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
