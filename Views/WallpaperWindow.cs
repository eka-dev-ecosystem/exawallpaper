using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
    public IReadOnlyList<Rectangle> DuplicateViewports { get; }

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

    public WallpaperWindow(IntPtr parentHwnd, IntPtr insertAfterHwnd, int x, int y, int width, int height, IReadOnlyList<Rectangle>? duplicateViewports = null)
    {
        _instanceId = Interlocked.Increment(ref _nextInstanceId);
        ScreenBounds = new Rectangle(x, y, width, height);
        DuplicateViewports = duplicateViewports ?? Array.Empty<Rectangle>();
        Log($"Creating WallpaperWindow #{_instanceId} at ({x},{y} {width}x{height}) for parent 0x{parentHwnd.ToInt64():X} (DuplicateViewports={DuplicateViewports.Count})");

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
            uint browserPid = _webView.CoreWebView2.BrowserProcessId;
            Log($"WebView2 #{_instanceId} initialized successfully (BrowserPid={browserPid}).");
            LowerWebViewProcessTreePriority(browserPid);
            _ = Task.Delay(1500).ContinueWith(_ => LowerWebViewProcessTreePriority(browserPid));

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

    internal static int LowerWebViewProcessTreePriority(uint browserPid)
    {
        if (browserPid == 0) return 0;
        int lowered = 0;
        try
        {
            var pids = new HashSet<uint> { browserPid };
            var parentMap = new List<(uint Pid, uint ParentPid)>();

            IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snap != IntPtr.Zero && snap != new IntPtr(-1))
            {
                try
                {
                    var pe = new NativeMethods.PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>() };
                    if (NativeMethods.Process32First(snap, ref pe))
                    {
                        do
                        {
                            parentMap.Add((pe.th32ProcessID, pe.th32ParentProcessID));
                        } while (NativeMethods.Process32Next(snap, ref pe));
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(snap);
                }
            }

            bool added;
            do
            {
                added = false;
                foreach (var (pid, ppid) in parentMap)
                {
                    if (pids.Contains(ppid) && pids.Add(pid))
                    {
                        added = true;
                    }
                }
            } while (added);

            foreach (uint pid in pids)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (proc.PriorityClass != ProcessPriorityClass.BelowNormal &&
                        proc.PriorityClass != ProcessPriorityClass.Idle)
                    {
                        proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                        lowered++;
                    }
                }
                catch { }
            }
        }
        catch { }

        if (lowered > 0)
        {
            Log($"Lowered WebView2 process tree priority to BelowNormal for {lowered} process(es) under BrowserPid={browserPid}.");
        }
        return lowered;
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
    display: none;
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
      c.style.display = 'none';
      if (c.width > 1 || c.height > 1) {{
        c.width = 1;
        c.height = 1;
      }}
    }}

    function drawCurrentFrame() {{
      if (!ctx || v.readyState < 2 || !v.videoWidth || !v.videoHeight) return false;
      const cw = window.innerWidth || 1920;
      const ch = window.innerHeight || 1080;
      c.style.display = 'block';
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
        if (!v.seeking) stalledTicks++;
        if (stalledTicks === 2) {{
          v.play().catch(() => {{}});
        }} else if (stalledTicks >= 4) {{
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

    internal static string BuildDuplicatePlayerHtml(
        string videoUrl,
        string stretchMode,
        bool isMuted,
        double volume,
        bool shouldPlay,
        Rectangle virtualBounds,
        IReadOnlyList<Rectangle> monitorBounds)
    {
        string fitMode = stretchMode switch
        {
            "Uniform" => "contain",
            "Fill" => "fill",
            _ => "cover"
        };
        string mutedAttr = isMuted ? "muted" : "";
        string volumeStr = Math.Clamp(volume, 0.0, 1.0).ToString("0.00", CultureInfo.InvariantCulture);
        string initialPlayAttr = shouldPlay ? "autoplay" : "";
        string initialPlayJs = shouldPlay ? "true" : "false";

        var vpJson = new StringBuilder("[");
        for (int i = 0; i < monitorBounds.Count; i++)
        {
            if (i > 0) vpJson.Append(',');
            var m = monitorBounds[i];
            int rx = m.X - virtualBounds.X;
            int ry = m.Y - virtualBounds.Y;
            vpJson.Append($"{{x:{rx},y:{ry},w:{m.Width},h:{m.Height}}}");
        }
        vpJson.Append(']');

        int totalW = Math.Max(1, virtualBounds.Width);
        int totalH = Math.Max(1, virtualBounds.Height);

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
  #bgvid {{
    position: fixed;
    left: 0;
    top: 0;
    width: 2px;
    height: 2px;
    opacity: 0.01;
    pointer-events: none;
  }}
  #glCanvas {{
    position: fixed;
    inset: 0;
    width: 100%;
    height: 100%;
    display: block;
    pointer-events: none;
  }}
</style>
</head>
<body>
  <video id='bgvid' src='{videoUrl}' {initialPlayAttr} loop {mutedAttr} playsinline preload='auto'></video>
  <canvas id='glCanvas' width='{totalW}' height='{totalH}'></canvas>
  <script>
    const v = document.getElementById('bgvid');
    const c = document.getElementById('glCanvas');
    const totalW = {totalW};
    const totalH = {totalH};
    const viewports = {vpJson};
    let fitMode = '{fitMode}';
    let desiredPlay = {initialPlayJs};
    let lastTime = -1;
    let stalledTicks = 0;
    let rafToken = null;
    let hasUploadedFrame = false;

    function postMsg(msg) {{
      if (window.chrome && window.chrome.webview) {{
        window.chrome.webview.postMessage(msg);
      }}
    }}

    const gl = c.getContext('webgl2', {{
      alpha: false,
      antialias: false,
      depth: false,
      stencil: false,
      preserveDrawingBuffer: false,
      powerPreference: 'low-power'
    }});
    const ctx2d = gl ? null : c.getContext('2d', {{ alpha: false }});

    let prog = null, tex = null, uPosScale = null, uUvScale = null;
    if (gl) {{
      const vs = gl.createShader(gl.VERTEX_SHADER);
      gl.shaderSource(vs, '#version 300 es\nin vec2 p; uniform vec2 uPosScale; uniform vec2 uUvScale; out vec2 uv; void main(){{ vec2 rawUv = vec2(p.x*0.5+0.5, 0.5-p.y*0.5); uv = (rawUv - 0.5) * uUvScale + 0.5; gl_Position = vec4(p * uPosScale, 0.0, 1.0); }}');
      gl.compileShader(vs);
      const fs = gl.createShader(gl.FRAGMENT_SHADER);
      gl.shaderSource(fs, '#version 300 es\nprecision mediump float; uniform sampler2D t; in vec2 uv; out vec4 o; void main(){{ o = texture(t, uv); }}');
      gl.compileShader(fs);
      prog = gl.createProgram();
      gl.attachShader(prog, vs);
      gl.attachShader(prog, fs);
      gl.linkProgram(prog);
      gl.useProgram(prog);
      const buf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, buf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
      const loc = gl.getAttribLocation(prog, 'p');
      gl.enableVertexAttribArray(loc);
      gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);
      uPosScale = gl.getUniformLocation(prog, 'uPosScale');
      uUvScale = gl.getUniformLocation(prog, 'uUvScale');
      tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.clearColor(0, 0, 0, 1);
    }}

    function renderFrame(uploadVideo) {{
      if (v.readyState < 2 || !v.videoWidth || !v.videoHeight) return false;
      const vw = v.videoWidth;
      const vh = v.videoHeight;
      const va = vw / vh;

      if (gl && prog && tex) {{
        if (uploadVideo || !hasUploadedFrame) {{
          gl.bindTexture(gl.TEXTURE_2D, tex);
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, v);
          hasUploadedFrame = true;
        }}
        gl.enable(gl.SCISSOR_TEST);
        for (let i = 0; i < viewports.length; i++) {{
          const vp = viewports[i];
          const glY = totalH - (vp.y + vp.h);
          const ca = vp.w / vp.h;
          let px = 1.0, py = 1.0, ux = 1.0, uy = 1.0;
          if (fitMode === 'cover') {{
            if (va > ca) ux = ca / va;
            else uy = va / ca;
          }} else if (fitMode === 'contain') {{
            if (va > ca) py = ca / va;
            else px = va / ca;
          }}
          gl.scissor(vp.x, glY, vp.w, vp.h);
          if (fitMode === 'contain') gl.clear(gl.COLOR_BUFFER_BIT);
          gl.viewport(vp.x, glY, vp.w, vp.h);
          gl.uniform2f(uPosScale, px, py);
          gl.uniform2f(uUvScale, ux, uy);
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        }}
        gl.disable(gl.SCISSOR_TEST);
        return true;
      }}

      if (ctx2d) {{
        for (let i = 0; i < viewports.length; i++) {{
          const vp = viewports[i];
          ctx2d.save();
          ctx2d.beginPath();
          ctx2d.rect(vp.x, vp.y, vp.w, vp.h);
          ctx2d.clip();
          let dx = vp.x, dy = vp.y, dw = vp.w, dh = vp.h;
          if (fitMode !== 'fill') {{
            const scale = fitMode === 'contain' ? Math.min(vp.w / vw, vp.h / vh) : Math.max(vp.w / vw, vp.h / vh);
            dw = vw * scale;
            dh = vh * scale;
            dx = vp.x + (vp.w - dw) * 0.5;
            dy = vp.y + (vp.h - dh) * 0.5;
            if (fitMode === 'contain') {{
              ctx2d.fillStyle = '#000000';
              ctx2d.fillRect(vp.x, vp.y, vp.w, vp.h);
            }}
          }}
          ctx2d.drawImage(v, dx, dy, dw, dh);
          ctx2d.restore();
        }}
        return true;
      }}
      return false;
    }}

    function scheduleNextFrame() {{
      if (!desiredPlay) return;
      if (typeof v.requestVideoFrameCallback === 'function') {{
        rafToken = v.requestVideoFrameCallback(() => {{
          rafToken = null;
          if (!desiredPlay) return;
          renderFrame(true);
          scheduleNextFrame();
        }});
      }} else {{
        rafToken = requestAnimationFrame(() => {{
          rafToken = null;
          if (!desiredPlay) return;
          renderFrame(true);
          scheduleNextFrame();
        }});
      }}
    }}

    function cancelFrameLoop() {{
      if (rafToken !== null) {{
        if (typeof v.cancelVideoFrameCallback === 'function') {{
          try {{ v.cancelVideoFrameCallback(rafToken); }} catch {{}}
        }} else {{
          cancelAnimationFrame(rafToken);
        }}
        rafToken = null;
      }}
    }}

    window.__exaPause = () => {{
      desiredPlay = false;
      stalledTicks = 0;
      cancelFrameLoop();
      renderFrame(true);
      if (!v.paused) v.pause();
    }};

    window.__exaPlay = () => {{
      desiredPlay = true;
      stalledTicks = 0;
      if (v.paused) {{
        v.play().then(() => {{
          renderFrame(true);
          scheduleNextFrame();
        }}).catch(() => {{}});
      }} else {{
        if (rafToken === null) scheduleNextFrame();
      }}
    }};

    window.__exaSync = (opts) => {{
      if (typeof opts.muted === 'boolean') v.muted = opts.muted;
      if (typeof opts.volume === 'number') v.volume = opts.volume;
      if (typeof opts.fit === 'string') {{
        fitMode = opts.fit;
        renderFrame(false);
      }}
      if (typeof opts.play === 'boolean') {{
        if (opts.play) window.__exaPlay();
        else window.__exaPause();
      }}
    }};

    v.onplay = () => {{
      if (desiredPlay && rafToken === null) scheduleNextFrame();
      postMsg('Video started playing (single-decoder duplicate)');
    }};
    v.onerror = () => postMsg('Video error: ' + (v.error ? v.error.message : 'unknown'));
    v.onloadeddata = () => {{
      renderFrame(true);
      if (!desiredPlay) {{
        window.__exaPause();
      }} else if (rafToken === null) {{
        scheduleNextFrame();
      }}
    }};

    setInterval(() => {{
      if (!desiredPlay || v.readyState < 2) {{
        stalledTicks = 0;
        lastTime = v.currentTime;
        return;
      }}
      if (v.paused) {{
        v.play().catch(() => {{}});
        stalledTicks = 0;
        return;
      }}
      if (Math.abs(v.currentTime - lastTime) < 0.001) {{
        if (!v.seeking) stalledTicks++;
        if (stalledTicks === 2) {{
          v.play().catch(() => {{}});
        }} else if (stalledTicks >= 4) {{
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
      scheduleNextFrame();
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
        string html = DuplicateViewports.Count >= 2
            ? BuildDuplicatePlayerHtml(videoUrl, _stretchMode, _isMuted, _volume, _shouldPlay, ScreenBounds, DuplicateViewports)
            : BuildPlayerHtml(videoUrl, _stretchMode, _isMuted, _volume, _shouldPlay);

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
