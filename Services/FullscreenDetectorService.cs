using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;

namespace ExaWallpaper.Services;

public class FullscreenDetectorService
{
    private readonly DispatcherTimer _timer;
    private bool _lastFullscreenState = false;
    private Rectangle? _lastCoveredScreenBounds;

    public event Action<bool>? FullscreenStateChanged;
    public bool IsFullscreenAppRunning => _lastFullscreenState;
    public Rectangle? FullscreenScreenBounds => _lastCoveredScreenBounds;

    public FullscreenDetectorService(int checkIntervalMs = 1000)
    {
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(checkIntervalMs)
        };
        _timer.Tick += (s, e) => CheckForegroundWindow();
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    internal static bool IsShellOrDesktopClass(string className) =>
        className is "Shell_TrayWnd"
            or "Shell_SecondaryTrayWnd"
            or "WorkerW"
            or "Progman"
            or "SHELLDLL_DefView"
            or "SysListView32"
            or "Windows.UI.Core.CoreWindow"
            or "XamlExplorerHostIslandWindow"
            or "TaskSwitcherWnd"
            or "MultitaskingViewFrame"
            or "TopLevelWindowForOverflowXamlIsland"
            or "NotifyIconOverflowWindow"
            or "Shell_InputSwitchTopLevelWindow"
            or "ForegroundStaging";

    internal static bool CoversBounds(Rectangle windowRect, Rectangle screenBounds) =>
        windowRect.Left <= screenBounds.Left &&
        windowRect.Top <= screenBounds.Top &&
        windowRect.Right >= screenBounds.Right &&
        windowRect.Bottom >= screenBounds.Bottom;

    private static void Log(string message)
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string logFolder = Path.Combine(appData, "ExaWallpaper");
            Directory.CreateDirectory(logFolder);
            string logFile = Path.Combine(logFolder, "debug.log");
            File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}: [FullscreenDetector] {message}\n");
        }
        catch { }
    }

    private void CheckForegroundWindow()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            UpdateState(false, null, null);
            return;
        }

        IntPtr shellWindow = NativeMethods.GetShellWindow();
        if (fg == shellWindow)
        {
            UpdateState(false, null, null);
            return;
        }

        if (NativeMethods.IsIconic(fg) || !NativeMethods.IsWindowVisible(fg))
        {
            UpdateState(false, null, null);
            return;
        }

        // Ignore windows belonging to our own application
        NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == Environment.ProcessId)
        {
            UpdateState(false, null, null);
            return;
        }

        // Filter out Windows Taskbar, Start Menu, Alt+Tab switcher, and Desktop view windows
        var className = new StringBuilder(256);
        NativeMethods.GetClassName(fg, className, className.Capacity);
        string name = className.ToString();
        if (IsShellOrDesktopClass(name))
        {
            UpdateState(false, null, null);
            return;
        }

        // Ignore cloaked UWP/virtual-desktop windows or transparent/tool overlays
        if (NativeMethods.DwmGetWindowAttribute(fg, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            UpdateState(false, null, null);
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & (NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
        {
            UpdateState(false, null, null);
            return;
        }

        // Prefer DWM extended frame bounds so invisible 7-8px resize shadows don't bleed across monitors
        NativeMethods.RECT rect;
        if (NativeMethods.DwmGetWindowAttribute(fg, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<NativeMethods.RECT>()) != 0)
        {
            if (!NativeMethods.GetWindowRect(fg, out rect))
            {
                UpdateState(false, null, null);
                return;
            }
        }

        var winRect = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        Screen screen = Screen.FromHandle(fg);
        var bounds = screen.Bounds;

        bool isFullscreen = CoversBounds(winRect, bounds);
        UpdateState(isFullscreen, isFullscreen ? bounds : null, isFullscreen ? $"{name} ({winRect.Left},{winRect.Top} {winRect.Width}x{winRect.Height})" : null);
    }

    private void UpdateState(bool isFullscreen, Rectangle? coveredBounds, string? detail)
    {
        if (isFullscreen != _lastFullscreenState || coveredBounds != _lastCoveredScreenBounds)
        {
            _lastFullscreenState = isFullscreen;
            _lastCoveredScreenBounds = coveredBounds;
            if (isFullscreen && detail != null)
            {
                Log($"Fullscreen active: {detail} on screen {coveredBounds}");
            }
            FullscreenStateChanged?.Invoke(isFullscreen);
        }
    }
}
