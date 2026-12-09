using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ExaWallpaper.Services;
using ExaWallpaper.Views;
using Xunit;

namespace ExaWallpaper.Tests;

public class Win32WindowLifecycleTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    private static void RunOnStaThread(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { caught = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test thread timed out");
        if (caught != null) throw caught;
    }

    [Fact]
    public void WallpaperWindow_SetsExactChildToolNoActivateStyles_AndNeverShowsFloatingWithoutParent()
    {
        RunOnStaThread(() =>
        {
            // 1. Without a valid parent, WallpaperWindow must stay hidden (never float top-level)
            using (var orphan = new WallpaperWindow(IntPtr.Zero, IntPtr.Zero, 0, 0, 640, 360))
            {
                Assert.False(NativeMethods.IsWindowVisible(orphan.Handle));
            }

            // 2. With a valid parent + shell sibling, must be WS_CHILD without WS_POPUP/WS_EX_TRANSPARENT/WS_EX_APPWINDOW
            using var mockProgman = new Form { Width = 800, Height = 600, ShowInTaskbar = false };
            var mockShell = new Panel { Bounds = new Rectangle(0, 0, 800, 600) };
            mockProgman.Controls.Add(mockShell);
            mockProgman.Show();

            using var win = new WallpaperWindow(mockProgman.Handle, mockShell.Handle, 0, 0, 400, 300);
            IntPtr h = win.Handle;

            Assert.NotEqual(IntPtr.Zero, h);
            Assert.True(win.IsAlive);
            Assert.True(NativeMethods.IsWindowVisible(h));
            Assert.Equal(mockProgman.Handle, NativeMethods.GetParent(h));

            long style = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_STYLE).ToInt64();
            long exStyle = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64();

            Assert.True((style & NativeMethods.WS_CHILD) != 0, "Expected WS_CHILD");
            Assert.True((style & NativeMethods.WS_POPUP) == 0, "WS_POPUP must be cleared");

            Assert.True((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0, "Expected WS_EX_TOOLWINDOW for Alt+Tab exclusion");
            Assert.True((exStyle & NativeMethods.WS_EX_NOACTIVATE) != 0, "Expected WS_EX_NOACTIVATE");
            Assert.True((exStyle & NativeMethods.WS_EX_TRANSPARENT) == 0, "WS_EX_TRANSPARENT must be cleared to prevent sibling flicker");
            Assert.True((exStyle & NativeMethods.WS_EX_LAYERED) == 0, "WS_EX_LAYERED must be cleared");
            Assert.True((exStyle & NativeMethods.WS_EX_APPWINDOW) == 0, "WS_EX_APPWINDOW must be cleared");

            // WM_NCHITTEST -> HTTRANSPARENT, WM_MOUSEACTIVATE -> MA_NOACTIVATE, WM_ERASEBKGND -> 1
            Assert.Equal(new IntPtr(NativeMethods.HTTRANSPARENT), SendMessage(h, NativeMethods.WM_NCHITTEST, IntPtr.Zero, IntPtr.Zero));
            Assert.Equal(new IntPtr(NativeMethods.MA_NOACTIVATE), SendMessage(h, NativeMethods.WM_MOUSEACTIVATE, IntPtr.Zero, IntPtr.Zero));
            Assert.Equal(new IntPtr(1), SendMessage(h, NativeMethods.WM_ERASEBKGND, IntPtr.Zero, IntPtr.Zero));

            // Must never steal foreground focus
            Assert.NotEqual(h, NativeMethods.GetForegroundWindow());
        });
    }

    [Fact]
    public void WallpaperWindow_NeverThrowsObjectDisposedException_WhenParentDestroyedExternally()
    {
        RunOnStaThread(() =>
        {
            var service = new WallpaperWindowService();
            var mockProgman = new Form { Width = 640, Height = 480, ShowInTaskbar = false };
            mockProgman.Show();

            var win = new WallpaperWindow(mockProgman.Handle, IntPtr.Zero, 0, 0, 320, 240);
            IntPtr originalHandle = win.Handle;
            Assert.NotEqual(IntPtr.Zero, originalHandle);

            // Simulate explorer.exe / Progman restart destroying child HWND externally
            DestroyWindow(mockProgman.Handle);
            Application.DoEvents();

            // Every operation on the dead WallpaperWindow must stay completely exception-free
            Assert.False(win.IsAlive);
            Assert.Equal(originalHandle, win.LastKnownHandle);
            _ = win.Handle;
            win.Play();
            win.Pause();
            win.SetMuted(false);
            win.SetVolume(0.3);
            win.SetStretchMode("Uniform");
            win.LoadVideo(@"C:\nonexistent.mp4");

            service.DetachWallpaper(win);
            win.Dispose(); // idempotent double-dispose
            mockProgman.Dispose();
        });
    }

    [Fact]
    public void EnforceZOrderChain_OrdersMultipleWindowsSequentially_AndMakesZeroRedundantSwaps()
    {
        RunOnStaThread(() =>
        {
            using var mockProgman = new Form { Width = 800, Height = 600, ShowInTaskbar = false };
            var mockShell = new Panel { Bounds = new Rectangle(0, 0, 800, 600) };
            mockProgman.Controls.Add(mockShell);
            mockProgman.Show();

            using var w1 = new WallpaperWindow(mockProgman.Handle, mockShell.Handle, 0, 0, 400, 300);
            using var w2 = new WallpaperWindow(mockProgman.Handle, w1.Handle, 400, 0, 400, 300);
            using var w3 = new WallpaperWindow(mockProgman.Handle, w2.Handle, 0, 300, 400, 300);

            var handles = new List<IntPtr> { w1.Handle, w2.Handle, w3.Handle };

            // First call: already chained cleanly -> 0 adjustments needed
            int firstAdjust = WallpaperWindowService.EnforceZOrderChain(mockShell.Handle, handles);
            Assert.Equal(0, firstAdjust);

            // Deliberately scramble w3 behind shell, verify EnforceZOrderChain fixes it in 1 pass
            NativeMethods.SetWindowPos(w3.Handle, mockShell.Handle, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            int fixAdjust = WallpaperWindowService.EnforceZOrderChain(mockShell.Handle, handles);
            Assert.True(fixAdjust > 0);

            // Next tick must perform ZERO adjustments (no 2-second flicker loop!)
            int steadyAdjust = WallpaperWindowService.EnforceZOrderChain(mockShell.Handle, handles);
            Assert.Equal(0, steadyAdjust);

            Assert.Equal(w1.Handle, NativeMethods.GetWindow(mockShell.Handle, NativeMethods.GW_HWNDNEXT));
            Assert.Equal(w2.Handle, NativeMethods.GetWindow(w1.Handle, NativeMethods.GW_HWNDNEXT));
            Assert.Equal(w3.Handle, NativeMethods.GetWindow(w2.Handle, NativeMethods.GW_HWNDNEXT));
        });
    }
}
