using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ExaWallpaper.Services;

namespace ExaWallpaper.Views;

public class WallpaperWindow : IDisposable
{
    private static readonly object _envLock = new();
    private static Task<CoreWebView2Environment>? _sharedEnvTask;
    private static int _nextInstanceId;

    private readonly int _instanceId;
    private readonly Form _form;
    private readonly WebView2 _webView;
    private bool _isMuted = true;
    private double _volume = 0.5;
    private string _stretchMode = "UniformToFill";
    private string? _currentVideoPath;
    private bool _isInitialized;
    private bool _isDomReady;
    private bool _isDisposed;
    private bool _shouldPlay = true;
    private IntPtr _cachedHandle;

    public Rectangle ScreenBounds { get; }

    public IntPtr Handle =>
        (!_isDisposed && !_form.IsDisposed && !_form.Disposing && _form.IsHandleCreated)
            ? _form.Handle
            : IntPtr.Zero;

    internal IntPtr LastKnownHandle => _cachedHandle;

    public bool IsAlive =>
        !_isDisposed &&
        !_form.IsDisposed &&
        !_form.Disposing &&
        _form.IsHandleCreated &&
        _cachedHandle != IntPtr.Zero &&
        NativeMethods.IsWindow(_cachedHandle);

    private CoreWebView2? SafeCoreWebView =>
        (!_isDisposed && !_form.IsDisposed && !_webView.IsDisposed) ? _webView.CoreWebView2 : null;

    private static void Log(string message)
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string logFolder = Path.Combine(appData, "ExaWallpaper");
            Directory.CreateDirectory(logFolder);
            string logFile = Path.Combine(logFolder, "debug.log");
            File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}: [WallpaperWindow] {message}\n");
        }
        catch { }
    }

    internal class TransparentForm : Form
    {
        public TransparentForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, false);
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
            TabStop = false;
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Prevent GDI black background erase flashes over WebView2 video surface
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= (int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
                cp.ExStyle &= ~(int)(NativeMethods.WS_EX_APPWINDOW | NativeMethods.WS_EX_CONTROLPARENT | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED);
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCHITTEST)
            {
                m.Result = (IntPtr)NativeMethods.HTTRANSPARENT;
                return;
            }
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }
            if (m.Msg == NativeMethods.WM_ERASEBKGND)
            {
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == NativeMethods.WM_ACTIVATE && (m.WParam.ToInt64() & 0xFFFF) != 0)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NativeMethods.WM_SETFOCUS)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NativeMethods.WM_NCACTIVATE && m.WParam != IntPtr.Zero)
            {
                m.WParam = IntPtr.Zero;
            }
            if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero)
            {
                var pos = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(m.LParam);
                pos.flags |= NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOCOPYBITS;
                Marshal.StructureToPtr(pos, m.LParam, false);
            }
            base.WndProc(ref m);
        }
    }

    public WallpaperWindow(IntPtr parentHwnd, IntPtr insertAfterHwnd, int x, int y, int width, int height)
    {
        _instanceId = Interlocked.Increment(ref _nextInstanceId);
        ScreenBounds = new Rectangle(x, y, width, height);
        Log($"Creating WallpaperWindow #{_instanceId} at ({x},{y} {width}x{height}) for parent 0x{parentHwnd.ToInt64():X}");

        _form = new TransparentForm
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(x, y),
            Size = new Size(width, height),
            ShowInTaskbar = false,
            ControlBox = false,
            MaximizeBox = false,
            MinimizeBox = false,
            Text = string.Empty,
            BackColor = Color.Black
        };

        // Create native HWND in hidden state first so it NEVER appears as a floating top-level window in Alt+Tab
        IntPtr hWnd = _form.Handle;
        _cachedHandle = hWnd;
        _form.Disposed += (s, e) => _isDisposed = true;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Black,
            TabStop = false
        };
        _form.Controls.Add(_webView);

        if (parentHwnd != IntPtr.Zero && NativeMethods.IsWindow(parentHwnd))
        {
            try { NativeMethods.SetThreadDpiHostingBehavior(NativeMethods.DPI_HOSTING_BEHAVIOR_MIXED); } catch { }

            // 1. Convert style to child BEFORE showing so Shell/Alt+Tab never registers it as a top-level app window
            long style = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_STYLE).ToInt64();
            style &= ~(long)(NativeMethods.WS_POPUP | NativeMethods.WS_VISIBLE);
            style |= (NativeMethods.WS_CHILD | NativeMethods.WS_CLIPSIBLINGS);
            NativeMethods.SetWindowLongPtr(hWnd, NativeMethods.GWL_STYLE, new IntPtr(style));

            long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
            exStyle &= ~(long)(NativeMethods.WS_EX_APPWINDOW | NativeMethods.WS_EX_CONTROLPARENT | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED);
            NativeMethods.SetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

            // 2. SetParent to desktop container (Progman on Win11, WorkerW on Win10) while still hidden
            IntPtr prevParent = NativeMethods.SetParent(hWnd, parentHwnd);
            int err = Marshal.GetLastWin32Error();
            Log($"SetParent(0x{hWnd.ToInt64():X}, 0x{parentHwnd.ToInt64():X}) -> prev=0x{prevParent.ToInt64():X}, Error={err}, CurrentParent=0x{NativeMethods.GetParent(hWnd).ToInt64():X}");

            // 3. Map screen coordinates to parent client coordinates
            var pt = new NativeMethods.POINT { X = x, Y = y };
            NativeMethods.MapWindowPoints(IntPtr.Zero, parentHwnd, ref pt, 1);

            IntPtr insertPos = (insertAfterHwnd != IntPtr.Zero && NativeMethods.IsWindow(insertAfterHwnd))
                ? insertAfterHwnd
                : new IntPtr(NativeMethods.HWND_BOTTOM);

            // 4. Show inside desktop container without activation, strictly behind SHELLDLL_DefView
            NativeMethods.SetWindowPos(
                hWnd,
                insertPos,
                pt.X, pt.Y, width, height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

            _form.Show();

            NativeMethods.SetWindowPos(
                hWnd,
                insertPos,
                pt.X, pt.Y, width, height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

            Log($"Form 0x{hWnd.ToInt64():X} successfully reparented to 0x{parentHwnd.ToInt64():X} behind 0x{insertPos.ToInt64():X} at ({pt.X},{pt.Y} {width}x{height})");
        }
        else
        {
            Log("Desktop parent container not available; keeping WallpaperWindow hidden to avoid floating window.");
        }

        _ = InitializeWebViewAsync();
    }

    private static Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
    {
        lock (_envLock)
        {
            if (_sharedEnvTask == null || _sharedEnvTask.IsFaulted || _sharedEnvTask.IsCanceled)
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string userDataDir = Path.Combine(appData, "ExaWallpaper", "WebView2Data");
                Directory.CreateDirectory(userDataDir);

                var options = new CoreWebView2EnvironmentOptions(
                    "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion --disable-direct-composition-video-overlays --autoplay-policy=no-user-gesture-required");
                _sharedEnvTask = CreateEnvironmentAndHookExitAsync(userDataDir, options);
            }
            return _sharedEnvTask;
        }
    }

    private static async Task<CoreWebView2Environment> CreateEnvironmentAndHookExitAsync(
        string userDataDir,
        CoreWebView2EnvironmentOptions options)
    {
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataDir, options: options);
        env.BrowserProcessExited += (s, e) =>
        {
            Log($"Shared WebView2 browser process exited ({e.BrowserProcessExitKind}); resetting shared environment.");
            lock (_envLock)
            {
                _sharedEnvTask = null;
            }
        };
        return env;
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var env = await GetSharedEnvironmentAsync();
            if (_isDisposed || _form.IsDisposed || _webView.IsDisposed) return;

            await _webView.EnsureCoreWebView2Async(env);
            if (_isDisposed || _form.IsDisposed || _webView.IsDisposed) return;

            _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            _webView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;

            _webView.CoreWebView2.WebMessageReceived += (s, e) =>
            {
                try
                {
                    string msg = e.TryGetWebMessageAsString();
                    if (msg == "__EXA_READY__")
                    {
                        _isDomReady = true;
                        SyncStateToWebView();
                        return;
                    }
                    Log($"[WebView2 #{_instanceId}] {msg}");
                }
                catch { }
            };

            _webView.CoreWebView2.ProcessFailed += (s, e) =>
            {
                Log($"[WebView2 #{_instanceId}] ProcessFailed: {e.ProcessFailedKind}");
                if (!_isDisposed && !_form.IsDisposed &&
                    (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                     e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive))
                {
                    if (!string.IsNullOrEmpty(_currentVideoPath))
                    {
                        _form.BeginInvoke(() => NavigateVideo());
                    }
                }
            };

            _isInitialized = true;
            Log($"WebView2 #{_instanceId} initialized successfully.");

            if (!string.IsNullOrEmpty(_currentVideoPath))
            {
                NavigateVideo();
            }
        }
        catch (ObjectDisposedException)
        {
            Log($"InitializeWebViewAsync #{_instanceId} aborted because WallpaperWindow was already disposed.");
        }
        catch (Exception ex)
        {
            Log($"InitializeWebViewAsync #{_instanceId} exception: {ex.Message}");
        }
    }

    internal static string BuildVideoUrl(string hostName, string fileName)
    {
        string escaped = Uri.EscapeDataString(fileName).Replace("'", "%27");
        return $"https://{hostName}/{escaped}";
    }

    internal static string BuildPlayerHtml(
        string videoUrl,
        string stretchMode,
        bool isMuted,
        double volume,
        bool shouldPlay)
    {
        string objectFit = stretchMode switch
        {
            "Uniform" => "contain",
            "Fill" => "fill",
            _ => "cover"
        };
        string mutedAttr = isMuted ? "muted" : "";
        string volumeStr = Math.Clamp(volume, 0.0, 1.0).ToString("0.00", CultureInfo.InvariantCulture);
        string initialPlayAttr = shouldPlay ? "autoplay" : "";
        string initialPlayJs = shouldPlay ? "true" : "false";

        return $@"<!DOCTYPE html>
<html>
<head>
<meta charset='utf-8'/>
<style>
  html, body {{
    margin: 0;
    padding: 0;
    overflow: hidden;
    width: 100%;
    height: 100%;
    background-color: #000000;
    pointer-events: none;
    user-select: none;
  }}
  video {{
    position: fixed;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: {objectFit};
    pointer-events: none;
    display: block;
    z-index: 1;
  }}
  #pauseFrame {{
    position: fixed;
    inset: 0;
    width: 100%;
    height: 100%;
    pointer-events: none;
    opacity: 0;
    z-index: 2;
  }}
</style>
</head>
<body>
  <video id='bgvid' src='{videoUrl}' {initialPlayAttr} loop {mutedAttr} playsinline preload='auto'></video>
  <canvas id='pauseFrame'></canvas>
  <script>
    const v = document.getElementById('bgvid');
    const c = document.getElementById('pauseFrame');
    const ctx = c.getContext('2d', {{ alpha: false }});
    let desiredPlay = {initialPlayJs};
    let hideTimer = null;
    let lastTime = -1;
    let stalledTicks = 0;

    function postMsg(msg) {{
      if (window.chrome && window.chrome.webview) {{
        window.chrome.webview.postMessage(msg);
      }}
    }}

    function clearHideTimer() {{
      if (hideTimer !== null) {{
        clearTimeout(hideTimer);
        hideTimer = null;
      }}
    }}

    function hideOverlayNow() {{
      clearHideTimer();
      if (!desiredPlay) return;
      c.style.opacity = '0';
    }}

    function drawCurrentFrame() {{
      if (!ctx || v.readyState < 2 || !v.videoWidth || !v.videoHeight) return false;
      const cw = window.innerWidth || 1920;
      const ch = window.innerHeight || 1080;
      if (c.width !== cw || c.height !== ch) {{
        c.width = cw;
        c.height = ch;
      }}
      const vw = v.videoWidth;
      const vh = v.videoHeight;
      const fit = v.style.objectFit || '{objectFit}';
      let dx = 0, dy = 0, dw = cw, dh = ch;
      if (fit !== 'fill') {{
        const scale = fit === 'contain' ? Math.min(cw / vw, ch / vh) : Math.max(cw / vw, ch / vh);
        dw = vw * scale;
        dh = vh * scale;
        dx = (cw - dw) * 0.5;
        dy = (ch - dh) * 0.5;
      }}
      ctx.fillStyle = '#000000';
      ctx.fillRect(0, 0, cw, ch);
      ctx.drawImage(v, dx, dy, dw, dh);
      return true;
    }}

    window.__exaPause = () => {{
      desiredPlay = false;
      clearHideTimer();
      stalledTicks = 0;
      if (drawCurrentFrame()) {{
        c.style.opacity = '1';
      }}
      if (!v.paused) v.pause();
    }};

    window.__exaPlay = () => {{
      desiredPlay = true;
      stalledTicks = 0;
      clearHideTimer();
      hideTimer = setTimeout(hideOverlayNow, 120);
      if (v.paused) {{
        v.play().then(() => {{
          if (typeof v.requestVideoFrameCallback === 'function') {{
            v.requestVideoFrameCallback(() => hideOverlayNow());
          }}
        }}).catch(() => {{
          hideOverlayNow();
        }});
      }} else {{
        hideOverlayNow();
      }}
    }};

    window.__exaSync = (opts) => {{
      if (typeof opts.muted === 'boolean') v.muted = opts.muted;
      if (typeof opts.volume === 'number') v.volume = opts.volume;
      if (typeof opts.fit === 'string') {{
        v.style.objectFit = opts.fit;
        if (!desiredPlay && c.style.opacity === '1') drawCurrentFrame();
      }}
      if (typeof opts.play === 'boolean') {{
        if (opts.play) window.__exaPlay();
        else window.__exaPause();
      }}
    }};

    v.onplay = () => {{
      if (desiredPlay && c.style.opacity !== '0' && hideTimer === null) {{
        hideTimer = setTimeout(hideOverlayNow, 120);
      }}
      postMsg('Video started playing');
    }};
    v.onplaying = () => hideOverlayNow();
    v.ontimeupdate = () => {{
      if (desiredPlay && c.style.opacity !== '0') hideOverlayNow();
    }};
    v.onerror = () => postMsg('Video error: ' + (v.error ? v.error.message : 'unknown'));
    v.onloadeddata = () => {{
      if (!desiredPlay) {{
        window.__exaPause();
      }}
    }};

    // Watchdog: recover automatically if Chromium/GPU decoder stalls after fullscreen occlusion
    setInterval(() => {{
      if (!desiredPlay || v.readyState < 2) {{
        stalledTicks = 0;
        lastTime = v.currentTime;
        return;
      }}
      if (c.style.opacity !== '0') hideOverlayNow();
      if (v.paused) {{
        v.play().catch(() => {{}});
        stalledTicks = 0;
        return;
      }}
      if (Math.abs(v.currentTime - lastTime) < 0.001) {{
        stalledTicks++;
        if (stalledTicks >= 2) {{
          stalledTicks = 0;
          const dur = v.duration && isFinite(v.duration) && v.duration > 0 ? v.duration : 10;
          v.currentTime = (v.currentTime + 0.04) % dur;
          v.play().catch(() => {{}});
          postMsg('Recovered stalled video playback');
        }}
      }} else {{
        stalledTicks = 0;
        lastTime = v.currentTime;
      }}
    }}, 1000);

    v.volume = {volumeStr};
    if (desiredPlay) {{
      v.play().catch(() => {{}});
    }}
    postMsg('__EXA_READY__');
  </script>
</body>
</html>";
    }

    public void LoadVideo(string filePath)
    {
        if (_isDisposed || _form.IsDisposed) return;
        Log($"LoadVideo #{_instanceId}: '{filePath}'");
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            Log($"Video file does not exist: '{filePath}'");
            return;
        }

        _currentVideoPath = filePath;

        if (_isInitialized)
        {
            NavigateVideo();
        }
    }

    private void NavigateVideo()
    {
        var core = SafeCoreWebView;
        if (string.IsNullOrEmpty(_currentVideoPath) || core == null) return;

        string folder = Path.GetDirectoryName(_currentVideoPath) ?? "";
        string fileName = Path.GetFileName(_currentVideoPath);
        string hostName = $"wallpaper-{_instanceId}.assets";

        try
        {
            core.SetVirtualHostNameToFolderMapping(
                hostName,
                folder,
                CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex)
        {
            Log($"SetVirtualHostNameToFolderMapping error: {ex.Message}");
        }

        string videoUrl = BuildVideoUrl(hostName, fileName);
        string html = BuildPlayerHtml(videoUrl, _stretchMode, _isMuted, _volume, _shouldPlay);

        _isDomReady = false;
        _webView.NavigateToString(html);
        Log($"Navigated video #{_instanceId} to '{videoUrl}' (Fit: {_stretchMode}, Muted: {_isMuted}, Volume: {_volume:0.00}, Play: {_shouldPlay})");
    }

    private void SyncStateToWebView()
    {
        var core = SafeCoreWebView;
        if (core == null || !_isDomReady) return;

        string fit = _stretchMode switch { "Uniform" => "contain", "Fill" => "fill", _ => "cover" };
        string vol = _volume.ToString("0.00", CultureInfo.InvariantCulture);
        string muted = _isMuted ? "true" : "false";
        string play = _shouldPlay ? "true" : "false";
        try
        {
            core.ExecuteScriptAsync($"window.__exaSync && window.__exaSync({{ muted: {muted}, volume: {vol}, fit: '{fit}', play: {play} }});");
        }
        catch { }
    }

    public void Play()
    {
        if (_shouldPlay) return;
        _shouldPlay = true;

        var core = SafeCoreWebView;
        if (core != null && _isDomReady)
        {
            try { core.ExecuteScriptAsync("window.__exaPlay && window.__exaPlay();"); } catch { }
        }
    }

    public void Pause()
    {
        if (!_shouldPlay) return;
        _shouldPlay = false;

        var core = SafeCoreWebView;
        if (core != null && _isDomReady)
        {
            try { core.ExecuteScriptAsync("window.__exaPause && window.__exaPause();"); } catch { }
        }
    }

    public void SetMuted(bool isMuted)
    {
        _isMuted = isMuted;
        var core = SafeCoreWebView;
        if (core != null && _isDomReady)
        {
            try { core.ExecuteScriptAsync($"window.__exaSync && window.__exaSync({{ muted: {isMuted.ToString().ToLower()} }});"); } catch { }
        }
    }

    public void SetVolume(double volume)
    {
        _volume = Math.Clamp(volume, 0.0, 1.0);
        var core = SafeCoreWebView;
        if (core != null && _isDomReady)
        {
            string vol = _volume.ToString("0.00", CultureInfo.InvariantCulture);
            try { core.ExecuteScriptAsync($"window.__exaSync && window.__exaSync({{ volume: {vol} }});"); } catch { }
        }
    }

    public void SetStretchMode(string mode)
    {
        _stretchMode = mode;
        var core = SafeCoreWebView;
        if (core != null && _isDomReady)
        {
            string fit = mode switch { "Uniform" => "contain", "Fill" => "fill", _ => "cover" };
            try { core.ExecuteScriptAsync($"window.__exaSync && window.__exaSync({{ fit: '{fit}' }});"); } catch { }
        }
    }

    public void Close()
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_isDisposed && _form.IsDisposed && _webView.IsDisposed) return;
        _isDisposed = true;
        _isDomReady = false;

        Log($"Disposing WallpaperWindow #{_instanceId} 0x{_cachedHandle.ToInt64():X}");

        try
        {
            if (!_webView.IsDisposed)
            {
                _webView.Dispose();
            }
            if (!_form.IsDisposed && !_form.Disposing)
            {
                if (_form.IsHandleCreated && _cachedHandle != IntPtr.Zero && NativeMethods.IsWindow(_cachedHandle))
                {
                    _form.Close();
                }
                if (!_form.IsDisposed)
                {
                    _form.Dispose();
                }
            }
        }
        catch { }
    }
}
