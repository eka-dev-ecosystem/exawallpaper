using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;

namespace ExaWallpaper.Services;

public class FullscreenDetectorService
{
    private readonly DispatcherTimer _timer;
    private bool _lastFullscreenState = false;
    private bool _lastHasTrueFullscreen = false;
    private HashSet<Rectangle> _lastCoveredScreens = new();

    public event Action<bool>? FullscreenStateChanged;
    public bool IsFullscreenAppRunning => _lastFullscreenState;
    public bool HasTrueFullscreenApp => _lastHasTrueFullscreen;
    public IReadOnlyCollection<Rectangle> CoveredScreenBounds => _lastCoveredScreens;
    public Rectangle? FullscreenScreenBounds => _lastCoveredScreens.Count > 0 ? _lastCoveredScreens.First() : null;

    public FullscreenDetectorService(int checkIntervalMs = 1000)
    {
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(checkIntervalMs)
        };
        _timer.Tick += (s, e) => CheckVisibleWindows();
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
        CoversBounds(windowRect, screenBounds, tolerance: 0);

    internal static bool CoversBounds(Rectangle windowRect, Rectangle screenBounds, int tolerance) =>
        windowRect.Left <= screenBounds.Left + tolerance &&
        windowRect.Top <= screenBounds.Top + tolerance &&
        windowRect.Right >= screenBounds.Right - tolerance &&
        windowRect.Bottom >= screenBounds.Bottom - tolerance;

    internal static bool IsTrueFullscreenWindow(long style, Rectangle windowRect, Rectangle screenBounds)
    {
        bool hasCaption = (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION;
        return !hasCaption && CoversBounds(windowRect, screenBounds, tolerance: 2);
    }

    internal static bool CoversMonitorArea(Rectangle windowRect, Rectangle screenBounds, Rectangle workingArea, bool isZoomed)
    {
        if (CoversBounds(windowRect, screenBounds, tolerance: 2))
        {
            return true;
        }

        return isZoomed && CoversBounds(windowRect, workingArea, tolerance: 4);
    }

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

    private void CheckVisibleWindows()
    {
        var screens = Screen.AllScreens;
        if (screens.Length == 0)
        {
            UpdateState(false, new HashSet<Rectangle>(), null);
            return;
        }

        IntPtr shellWindow = NativeMethods.GetShellWindow();
        IntPtr desktopWindow = NativeMethods.GetDesktopWindow();
        uint ownPid = (uint)Environment.ProcessId;

        var coveredScreens = new HashSet<Rectangle>();
        bool hasTrueFullscreen = false;
        var details = new List<string>();
        var className = new StringBuilder(256);

        NativeMethods.EnumWindows((hWnd, lParam) =>
        {
            if (hWnd == IntPtr.Zero || hWnd == shellWindow || hWnd == desktopWindow)
            {
                return true;
            }

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == ownPid)
            {
                return true;
            }

            className.Clear();
            NativeMethods.GetClassName(hWnd, className, className.Capacity);
            string name = className.ToString();
            if (IsShellOrDesktopClass(name))
            {
                return true;
            }

            // Ignore cloaked UWP/virtual-desktop windows
            if (NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & (NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
            {
                return true;
            }

            // Ignore translucent layered overlays that don't actually hide the desktop
            if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0 &&
                NativeMethods.GetLayeredWindowAttributes(hWnd, out _, out byte alpha, out uint flags) &&
                (flags & NativeMethods.LWA_ALPHA) != 0 &&
                alpha < 240)
            {
                return true;
            }

            NativeMethods.RECT rect;
            if (NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<NativeMethods.RECT>()) != 0)
            {
                if (!NativeMethods.GetWindowRect(hWnd, out rect))
                {
                    return true;
                }
            }

            var winRect = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (winRect.Width <= 0 || winRect.Height <= 0)
            {
                return true;
            }

            long style = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_STYLE).ToInt64();
            bool isZoomed = NativeMethods.IsZoomed(hWnd);

            foreach (var screen in screens)
            {
                if (IsTrueFullscreenWindow(style, winRect, screen.Bounds))
                {
                    hasTrueFullscreen = true;
                    if (coveredScreens.Add(screen.Bounds))
                    {
                        details.Add($"TRUE-FS {name} ({winRect.Left},{winRect.Top} {winRect.Width}x{winRect.Height}) on {screen.DeviceName}");
                    }
                }
                else if (CoversMonitorArea(winRect, screen.Bounds, screen.WorkingArea, isZoomed))
                {
                    if (coveredScreens.Add(screen.Bounds))
                    {
                        details.Add($"COVERED {name} ({winRect.Left},{winRect.Top} {winRect.Width}x{winRect.Height}) on {screen.DeviceName}");
                    }
                }
            }

            // Stop early once we found true fullscreen AND every monitor is already accounted for
            return !(hasTrueFullscreen && coveredScreens.Count >= screens.Length);
        }, IntPtr.Zero);

        UpdateState(hasTrueFullscreen, coveredScreens, details.Count > 0 ? string.Join("; ", details) : null);
    }

    private void UpdateState(bool hasTrueFullscreen, HashSet<Rectangle> coveredScreens, string? detail)
    {
        bool anyCovered = hasTrueFullscreen || coveredScreens.Count > 0;
        bool screensChanged = !_lastCoveredScreens.SetEquals(coveredScreens);

        if (anyCovered != _lastFullscreenState || hasTrueFullscreen != _lastHasTrueFullscreen || screensChanged)
        {
            _lastFullscreenState = anyCovered;
            _lastHasTrueFullscreen = hasTrueFullscreen;
            _lastCoveredScreens = coveredScreens;

            if (anyCovered && detail != null)
            {
                Log($"Occlusion active (TrueFS={hasTrueFullscreen}): {detail}");
            }

            FullscreenStateChanged?.Invoke(anyCovered);
        }
    }
}
