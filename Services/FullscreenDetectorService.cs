using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;

namespace ExaWallpaper.Services;

public class FullscreenDetectorService
{
    private readonly DispatcherTimer _timer;
    private bool _lastFullscreenState = false;
    private Rectangle? _lastCoveredScreenBounds;
    private IntPtr _shellWindow;
    private IntPtr _progmanWindow;

    public event Action<bool>? FullscreenStateChanged;
    public bool IsFullscreenAppRunning => _lastFullscreenState;
    public Rectangle? FullscreenScreenBounds => _lastCoveredScreenBounds;

    public FullscreenDetectorService(int checkIntervalMs = 1000)
    {
        _shellWindow = NativeMethods.GetShellWindow();
        _progmanWindow = NativeMethods.FindWindow("Progman", null);

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(checkIntervalMs)
        };
        _timer.Tick += (s, e) => CheckForegroundWindow();
    }

    public void Start()
    {
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
    }

    private void CheckForegroundWindow()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _shellWindow || fg == _progmanWindow)
        {
            UpdateState(false, null);
            return;
        }

        if (NativeMethods.IsIconic(fg) || !NativeMethods.IsWindowVisible(fg))
        {
            UpdateState(false, null);
            return;
        }

        // Ignore windows belonging to our own application
        NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == Environment.ProcessId)
        {
            UpdateState(false, null);
            return;
        }

        // Filter out Windows Taskbar, Start Menu, Alt+Tab switcher, and Desktop view windows
        var className = new StringBuilder(256);
        NativeMethods.GetClassName(fg, className, className.Capacity);
        string name = className.ToString();

        if (name == "Shell_TrayWnd" ||
            name == "Shell_SecondaryTrayWnd" ||
            name == "WorkerW" ||
            name == "Progman" ||
            name == "SHELLDLL_DefView" ||
            name == "SysListView32" ||
            name == "Windows.UI.Core.CoreWindow" ||
            name == "XamlExplorerHostIslandWindow" ||
            name == "TaskSwitcherWnd" ||
            name == "MultitaskingViewFrame" ||
            name == "TopLevelWindowForOverflowXamlIsland" ||
            name == "NotifyIconOverflowWindow" ||
            name == "Shell_InputSwitchTopLevelWindow" ||
            name == "ForegroundStaging")
        {
            UpdateState(false, null);
            return;
        }

        if (!NativeMethods.GetWindowRect(fg, out NativeMethods.RECT rect))
        {
            UpdateState(false, null);
            return;
        }

        // Get the monitor on which this foreground window resides
        Screen screen = Screen.FromHandle(fg);
        var bounds = screen.Bounds;

        // If the window covers or exceeds the screen resolution bounds
        bool isFullscreen = rect.Left <= bounds.Left &&
                             rect.Top <= bounds.Top &&
                             rect.Right >= bounds.Right &&
                             rect.Bottom >= bounds.Bottom;

        UpdateState(isFullscreen, isFullscreen ? bounds : null);
    }

    private void UpdateState(bool isFullscreen, Rectangle? coveredBounds)
    {
        if (isFullscreen != _lastFullscreenState || coveredBounds != _lastCoveredScreenBounds)
        {
            _lastFullscreenState = isFullscreen;
            _lastCoveredScreenBounds = coveredBounds;
            FullscreenStateChanged?.Invoke(isFullscreen);
        }
    }
}
