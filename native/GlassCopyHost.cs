using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WpfApplication = System.Windows.Application;

[ComImport]
[Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionDevice
{
    [PreserveSig]
    int Commit();
    [PreserveSig]
    int WaitForCommitCompletion();
    [PreserveSig]
    int GetFrameStatistics(IntPtr statistics);
    [PreserveSig]
    int CreateTargetForHwnd(
        IntPtr hwnd,
        [MarshalAs(UnmanagedType.Bool)] bool topmost,
        [MarshalAs(UnmanagedType.Interface)] out IDCompositionTarget target);
    [PreserveSig]
    int CreateVisual([MarshalAs(UnmanagedType.Interface)] out IDCompositionVisual visual);
}

[ComImport]
[Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionTarget
{
    [PreserveSig]
    int SetRoot([MarshalAs(UnmanagedType.Interface)] IDCompositionVisual visual);
}

[ComImport]
[Guid("4D93059D-097B-4651-9A60-F0F25116E2F3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionVisual
{
}

internal sealed class OverlayHostWindow : NativeWindow, IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTopMost = 0x00000008;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoRedirectionBitmap = 0x00200000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmNcHitTest = 0x0084;
    private const int WmMouseActivate = 0x0021;
    private const int HtTransparent = -1;
    private const int MaNoActivate = 3;

    public OverlayHostWindow(int x, int y, int width, int height)
    {
        var cp = new CreateParams
        {
            Caption = "GlassCopy Overlay",
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Style = WsPopup,
            ExStyle = WsExTopMost | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoRedirectionBitmap | WsExNoActivate
        };
        CreateHandle(cp);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            m.Result = new IntPtr(HtTransparent);
            return;
        }
        if (m.Msg == WmMouseActivate)
        {
            m.Result = new IntPtr(MaNoActivate);
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
            DestroyHandle();
    }
}

internal sealed class GlassCopySettings
{
    public string theme = "liquid-clear";
    public string motionPreset = "silky";
    public bool showBadge = true;
    public bool launchAtStartup = false;
    public bool enabled = true;
}

internal sealed class GlassCopyHost
{
    private const string VirtualHost = "glasscopy.local";
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunRegName = "GlassCopy";
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new IntPtr(-1);
    private static readonly Guid IidDCompositionDevice = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    private static readonly HashSet<string> ValidThemes = new HashSet<string>(
        new[] { "liquid-clear", "prism-frost", "aurora-glass", "obsidian-glass" });
    private static readonly HashSet<string> ValidMotions = new HashSet<string>(
        new[] { "silky", "snappy", "bouncy" });

    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private readonly string appDir;
    private readonly string distDir;
    private readonly string userDataDir;
    private readonly string settingsFile;
    private readonly bool startInBackground;

    private WpfApplication wpfApp;
    private CoreWebView2Environment webEnv;

    // Zero-HWND DirectComposition WebView2 overlay (100% kernel click-through, zero beep!)
    private OverlayHostWindow overlayHwndHost;
    private IDCompositionDevice dcompDevice;
    private IDCompositionTarget dcompTarget;
    private IDCompositionVisual dcompVisual;
    private CoreWebView2CompositionController overlayController;
    private CoreWebView2 overlayCore;
    private bool overlayReady;
    private CancellationTokenSource hideOverlayCts;
    private int overlayPhysX;
    private int overlayPhysY;
    private int overlayPhysW;
    private int overlayPhysH;
    private double overlayScale = 1.0;

    // Studio Settings Window
    private Window studioWindow;
    private WebView2 studioWebView;
    private bool studioWebViewInitialized;
    private bool studioReady;

    private NotifyIcon trayIcon;
    private ToolStripMenuItem pauseMenuItem;
    private ToolStripMenuItem startupMenuItem;
    private Process sensorProcess;
    private long sensorGeneration;
    private bool quitting;
    private long eventCounter;
    private GlassCopySettings settings = new GlassCopySettings();

    [STAThread]
    private static void Main(string[] args)
    {
        EnableDpiAwareness();

        bool createdNew;
        using (var mutex = new Mutex(true, "Local\\GlassCopy_WebView2_SingleInstance", out createdNew))
        {
            if (!createdNew)
                return;

            bool bg = false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase))
                    bg = true;
            }

            var host = new GlassCopyHost(bg);
            host.Run();
        }
    }

    private GlassCopyHost(bool background)
    {
        startInBackground = background;
        appDir = AppDomain.CurrentDomain.BaseDirectory;
        distDir = ResolveDistDir(appDir);
        userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GlassCopy");
        settingsFile = Path.Combine(userDataDir, "settings.json");
    }

    private static string ResolveDistDir(string baseDir)
    {
        string[] candidates = new[]
        {
            Path.Combine(baseDir, "dist"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "dist")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "dist"))
        };
        foreach (string c in candidates)
        {
            if (Directory.Exists(c)) return c;
        }
        return candidates[0];
    }

    private static string ResolveSensorExe(string baseDir)
    {
        string[] candidates = new[]
        {
            Path.Combine(baseDir, "CopySensor.exe"),
            Path.Combine(baseDir, "native", "CopySensor.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "CopySensor.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "native", "CopySensor.exe"))
        };
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    private void Run()
    {
        LoadSettings();

        wpfApp = new WpfApplication();
        wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        wpfApp.Startup += OnWpfStartup;
        wpfApp.Exit += OnWpfExit;
        wpfApp.Run();
    }

    private async void OnWpfStartup(object sender, StartupEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(userDataDir);
            string wv2Data = Path.Combine(userDataDir, "WebView2");
            var options = new CoreWebView2EnvironmentOptions("--disable-background-timer-throttling");
            webEnv = await CoreWebView2Environment.CreateAsync(null, wv2Data, options);

            SetupTray();
            if (settings.enabled)
                StartSensor();

            await InitOverlayComposition();
            InitStudioWindow();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            if (!startInBackground)
                ShowStudio();
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show(
                "GlassCopy could not initialize Edge WebView2:\n" + ex.Message,
                "GlassCopy",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            QuitApp();
        }
    }

    private void OnWpfExit(object sender, ExitEventArgs e)
    {
        quitting = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        StopSensor();
        if (overlayController != null)
        {
            try { overlayController.Close(); } catch { }
            overlayController = null;
        }
        if (overlayHwndHost != null)
        {
            overlayHwndHost.Dispose();
            overlayHwndHost = null;
        }
        if (trayIcon != null)
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayIcon = null;
        }
    }

    private void QuitApp()
    {
        quitting = true;
        StopSensor();
        if (wpfApp != null)
            wpfApp.Dispatcher.BeginInvoke(new Action(() => wpfApp.Shutdown()));
    }

    private static string BuildBridgeScript()
    {
        return @"
(function() {
  if (window.glassCopy) return;
  const copyListeners = new Set();
  const dismissListeners = new Set();
  const settingsListeners = new Set();
  let reqId = 0;
  const pending = new Map();

  window.chrome.webview.addEventListener('message', function(ev) {
    const msg = ev.data;
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'response' && pending.has(msg.id)) {
      const resolve = pending.get(msg.id);
      pending.delete(msg.id);
      resolve(msg.data);
      return;
    }
    if (msg.type === 'copy-event') {
      copyListeners.forEach(fn => { try { fn(msg.payload); } catch (e) {} });
    } else if (msg.type === 'dismiss') {
      dismissListeners.forEach(fn => { try { fn(); } catch (e) {} });
    } else if (msg.type === 'settings-change') {
      settingsListeners.forEach(fn => { try { fn(msg.payload); } catch (e) {} });
    }
  });

  function invoke(action, payload) {
    return new Promise(function(resolve) {
      const id = ++reqId;
      pending.set(id, resolve);
      window.chrome.webview.postMessage({ type: 'invoke', id: id, action: action, payload: payload });
    });
  }

  window.glassCopy = {
    onCopyEvent: function(cb) { copyListeners.add(cb); return function() { copyListeners.delete(cb); }; },
    onDismiss: function(cb) { dismissListeners.add(cb); return function() { dismissListeners.delete(cb); }; },
    onSettingsChange: function(cb) { settingsListeners.add(cb); return function() { settingsListeners.delete(cb); }; },
    getSettings: function() { return invoke('get-settings', null); },
    updateSettings: function(partial) { return invoke('update-settings', partial); },
    triggerDemo: function(payload) { return invoke('trigger-demo', payload || null); },
    windowControls: {
      minimize: function() { window.chrome.webview.postMessage({ type: 'window', action: 'minimize' }); },
      close: function() { window.chrome.webview.postMessage({ type: 'window', action: 'close' }); },
      startDrag: function() { window.chrome.webview.postMessage({ type: 'window', action: 'drag' }); }
    }
  };
})();
";
    }

    private async Task InitOverlayComposition()
    {
        RefreshVirtualScreenMetrics();
        overlayHwndHost = new OverlayHostWindow(overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH);
        IntPtr hwnd = overlayHwndHost.Handle;

        // Create DirectComposition device, target, and root visual (NO child HWNDs!)
        Guid iid = IidDCompositionDevice;
        int hr = DCompositionCreateDevice(IntPtr.Zero, ref iid, out dcompDevice);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = dcompDevice.CreateTargetForHwnd(hwnd, true, out dcompTarget);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = dcompDevice.CreateVisual(out dcompVisual);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = dcompTarget.SetRoot(dcompVisual);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = dcompDevice.Commit();
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        overlayController = await webEnv.CreateCoreWebView2CompositionControllerAsync(hwnd);
        overlayController.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        overlayController.RootVisualTarget = dcompVisual;
        overlayController.Bounds = new Rectangle(0, 0, overlayPhysW, overlayPhysH);
        overlayController.IsVisible = true;
        dcompDevice.Commit();

        overlayCore = overlayController.CoreWebView2;
        overlayCore.Settings.AreDefaultContextMenusEnabled = false;
        overlayCore.Settings.AreDevToolsEnabled = false;
        overlayCore.Settings.IsStatusBarEnabled = false;
        overlayCore.SetVirtualHostNameToFolderMapping(VirtualHost, distDir, CoreWebView2HostResourceAccessKind.Allow);
        await overlayCore.AddScriptToExecuteOnDocumentCreatedAsync(BuildBridgeScript());
        overlayCore.WebMessageReceived += (s, e) => HandleWebMessage(overlayCore, e.WebMessageAsJson, false);
        overlayCore.NavigationCompleted += (s, e) =>
        {
            if (!e.IsSuccess) return;
            overlayReady = true;
            UpdateOverlayScale();
            PostToCore(overlayCore, new Dictionary<string, object>
            {
                { "type", "settings-change" },
                { "payload", SettingsToDict() }
            });
        };
        overlayCore.Navigate("https://" + VirtualHost + "/overlay.html");
        ShowWindow(hwnd, SwHide);
    }

    private void RefreshVirtualScreenMetrics()
    {
        overlayPhysX = GetSystemMetrics(SmXVirtualScreen);
        overlayPhysY = GetSystemMetrics(SmYVirtualScreen);
        overlayPhysW = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        overlayPhysH = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        UpdateOverlayScale();
    }

    private void UpdateOverlayScale()
    {
        if (overlayController != null && overlayController.RasterizationScale > 0)
        {
            overlayScale = overlayController.RasterizationScale;
            return;
        }
        if (overlayHwndHost != null && overlayHwndHost.Handle != IntPtr.Zero)
        {
            try
            {
                uint dpi = GetDpiForWindow(overlayHwndHost.Handle);
                if (dpi >= 96)
                {
                    overlayScale = dpi / 96.0;
                    return;
                }
            }
            catch { }
        }
        overlayScale = 1.0;
    }

    private void UpdateOverlayBounds()
    {
        RefreshVirtualScreenMetrics();
        if (overlayHwndHost != null && overlayHwndHost.Handle != IntPtr.Zero)
        {
            SetWindowPos(overlayHwndHost.Handle, HwndTopmost,
                overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH, SwpNoActivate);
        }
        if (overlayController != null)
        {
            overlayController.Bounds = new Rectangle(0, 0, overlayPhysW, overlayPhysH);
            if (dcompDevice != null) dcompDevice.Commit();
        }
    }

    private void ShowOverlayTemporarily(int durationMs)
    {
        if (overlayHwndHost == null || overlayHwndHost.Handle == IntPtr.Zero || quitting) return;
        IntPtr hwnd = overlayHwndHost.Handle;
        ShowWindow(hwnd, SwShowNoActivate);
        SetWindowPos(hwnd, HwndTopmost, overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH, SwpNoActivate);

        if (hideOverlayCts != null)
        {
            try { hideOverlayCts.Cancel(); hideOverlayCts.Dispose(); } catch { }
        }
        var cts = new CancellationTokenSource();
        hideOverlayCts = cts;
        Task.Delay(durationMs, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled || quitting || wpfApp == null) return;
            wpfApp.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (hideOverlayCts == cts && overlayHwndHost != null && overlayHwndHost.Handle != IntPtr.Zero)
                {
                    hideOverlayCts = null;
                    ShowWindow(overlayHwndHost.Handle, SwHide);
                }
            }));
        });
    }

    private void OnDisplaySettingsChanged(object sender, EventArgs e)
    {
        if (wpfApp != null && !quitting)
            wpfApp.Dispatcher.BeginInvoke(new Action(UpdateOverlayBounds));
    }

    private void InitStudioWindow()
    {
        studioWindow = new Window
        {
            Title = "GlassCopy",
            Width = 820,
            Height = 530,
            MinWidth = 740,
            MinHeight = 490,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(9, 12, 18))
        };

        studioWindow.Closing += (s, e) =>
        {
            if (quitting) return;
            e.Cancel = true;
            studioWindow.Hide();
        };

        studioWebView = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 9, 12, 18)
        };
        studioWindow.Content = studioWebView;
        studioWindow.Loaded += OnStudioLoaded;
    }

    private async void OnStudioLoaded(object sender, RoutedEventArgs e)
    {
        if (studioWebViewInitialized || studioWebView == null || webEnv == null) return;
        studioWebViewInitialized = true;
        try
        {
            await studioWebView.EnsureCoreWebView2Async(webEnv);
            CoreWebView2 core = studioWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, distDir, CoreWebView2HostResourceAccessKind.Allow);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildBridgeScript());
            core.WebMessageReceived += (s2, e2) => HandleWebMessage(core, e2.WebMessageAsJson, true);
            core.NavigationCompleted += (s2, e2) =>
            {
                if (!e2.IsSuccess) return;
                studioReady = true;
                PostToCore(core, new Dictionary<string, object>
                {
                    { "type", "settings-change" },
                    { "payload", SettingsToDict() }
                });
            };
            core.Navigate("https://" + VirtualHost + "/settings.html");
        }
        catch
        {
            studioWebViewInitialized = false;
        }
    }

    private void ShowStudio()
    {
        if (studioWindow == null || quitting) return;
        if (studioWindow.WindowState == WindowState.Minimized)
            studioWindow.WindowState = WindowState.Normal;
        studioWindow.Show();
        studioWindow.Activate();
    }

    private void HandleWebMessage(CoreWebView2 targetCore, string rawJson, bool isStudio)
    {
        Dictionary<string, object> msg;
        try
        {
            msg = json.Deserialize<Dictionary<string, object>>(rawJson);
        }
        catch
        {
            return;
        }
        if (msg == null || !msg.ContainsKey("type")) return;

        string type = Convert.ToString(msg["type"]);
        if (type == "window" && isStudio && studioWindow != null)
        {
            string act = msg.ContainsKey("action") ? Convert.ToString(msg["action"]) : "";
            if (act == "minimize") studioWindow.WindowState = WindowState.Minimized;
            else if (act == "close") studioWindow.Hide();
            else if (act == "drag")
            {
                IntPtr studioHwnd = new WindowInteropHelper(studioWindow).Handle;
                if (studioHwnd != IntPtr.Zero)
                {
                    NativePoint pt;
                    IntPtr lParam = GetCursorPos(out pt)
                        ? new IntPtr(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF))
                        : IntPtr.Zero;
                    ReleaseCapture();
                    SendMessage(studioHwnd, WmNcLButtonDown, new IntPtr(HtCaption), lParam);
                }
            }
            return;
        }

        if (type == "invoke")
        {
            object id = msg.ContainsKey("id") ? msg["id"] : 0;
            string action = msg.ContainsKey("action") ? Convert.ToString(msg["action"]) : "";
            object payload = msg.ContainsKey("payload") ? msg["payload"] : null;

            object result = null;
            if (action == "get-settings")
            {
                result = SettingsToDict();
            }
            else if (action == "update-settings" && isStudio)
            {
                var partial = payload as Dictionary<string, object>;
                if (partial != null) ApplySettingsUpdate(partial);
                result = SettingsToDict();
            }
            else if (action == "trigger-demo" && isStudio)
            {
                TriggerDemo(payload as Dictionary<string, object>);
                result = true;
            }

            PostToCore(targetCore, new Dictionary<string, object>
            {
                { "type", "response" },
                { "id", id },
                { "data", result }
            });
        }
    }

    private void PostToCore(CoreWebView2 core, object messageObj)
    {
        if (core != null)
        {
            core.PostWebMessageAsJson(json.Serialize(messageObj));
        }
    }

    private void TriggerDemo(Dictionary<string, object> payload)
    {
        UpdateOverlayScale();
        double originDipX = overlayPhysX / overlayScale;
        double originDipY = overlayPhysY / overlayScale;
        var rects = new List<Dictionary<string, object>>();

        if (payload != null && payload.ContainsKey("rects"))
        {
            var rawRects = payload["rects"] as System.Collections.ArrayList;
            if (rawRects != null)
            {
                foreach (object item in rawRects)
                {
                    var r = item as Dictionary<string, object>;
                    if (r == null) continue;
                    double x = ToDouble(r, "x") - originDipX;
                    double y = ToDouble(r, "y") - originDipY;
                    double w = ToDouble(r, "w");
                    double h = ToDouble(r, "h");
                    if (w > 0 && h > 0)
                    {
                        rects.Add(new Dictionary<string, object>
                        {
                            { "x", x }, { "y", y }, { "w", w }, { "h", h }
                        });
                    }
                }
            }
        }

        if (rects.Count == 0)
        {
            double cx = (SystemParameters.PrimaryScreenWidth - 320) / 2.0 - originDipX;
            double cy = (SystemParameters.PrimaryScreenHeight - 36) / 2.0 - originDipY;
            rects.Add(new Dictionary<string, object>
            {
                { "x", cx }, { "y", cy }, { "w", 320.0 }, { "h", 36.0 }
            });
        }

        double curX = (double)rects[0]["x"] + (double)rects[0]["w"] / 2.0;
        double curY = (double)rects[0]["y"] + (double)rects[0]["h"] / 2.0;
        if (payload != null && payload.ContainsKey("cursor"))
        {
            var c = payload["cursor"] as Dictionary<string, object>;
            if (c != null)
            {
                curX = ToDouble(c, "x") - originDipX;
                curY = ToDouble(c, "y") - originDipY;
            }
        }

        string text = (payload != null && payload.ContainsKey("text"))
            ? Convert.ToString(payload["text"])
            : "GlassCopy preview";

        DispatchOverlayCopy("demo", text, text.Length, rects, curX, curY);
    }

    private void DispatchOverlayCopy(
        string source,
        string text,
        int charCount,
        List<Dictionary<string, object>> localRects,
        double localCurX,
        double localCurY)
    {
        if (!overlayReady || overlayCore == null) return;
        ShowOverlayTemporarily(1300);

        var copyEvent = new Dictionary<string, object>
        {
            { "type", "copy" },
            { "id", Interlocked.Increment(ref eventCounter) },
            { "timestamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
            { "source", source },
            { "text", text ?? "" },
            { "charCount", charCount },
            { "rects", localRects },
            { "cursor", new Dictionary<string, object> { { "x", localCurX }, { "y", localCurY } } }
        };

        PostToCore(overlayCore, new Dictionary<string, object>
        {
            { "type", "copy-event" },
            { "payload", copyEvent }
        });
    }

    private void StartSensor()
    {
        if (quitting || !settings.enabled || sensorProcess != null) return;
        string exe = ResolveSensorExe(appDir);
        if (exe == null) return;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };

        Process proc = Process.Start(psi);
        sensorProcess = proc;
        long gen = Interlocked.Increment(ref sensorGeneration);
        proc.EnableRaisingEvents = true;
        proc.OutputDataReceived += (s, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            if (Interlocked.Read(ref sensorGeneration) != gen) return;
            HandleSensorLine(e.Data, gen);
        };
        proc.Exited += (s, e) =>
        {
            if (wpfApp == null) return;
            wpfApp.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (sensorProcess == proc)
                    sensorProcess = null;
                if (!quitting && settings.enabled && Interlocked.Read(ref sensorGeneration) == gen)
                {
                    Task.Delay(1000).ContinueWith(_ =>
                    {
                        if (!quitting && settings.enabled && wpfApp != null)
                            wpfApp.Dispatcher.BeginInvoke(new Action(StartSensor));
                    });
                }
            }));
        };
        proc.BeginOutputReadLine();
    }

    private void StopSensor()
    {
        Interlocked.Increment(ref sensorGeneration);
        Process proc = sensorProcess;
        sensorProcess = null;
        HideOverlayImmediately();
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.StandardInput.WriteLine("{\"type\":\"quit\"}");
                proc.StandardInput.Close();
                if (!proc.WaitForExit(350))
                    proc.Kill();
            }
        }
        catch { }
        try { proc.Dispose(); } catch { }
    }

    private void HideOverlayImmediately()
    {
        if (hideOverlayCts != null)
        {
            try { hideOverlayCts.Cancel(); hideOverlayCts.Dispose(); } catch { }
            hideOverlayCts = null;
        }
        if (overlayReady && overlayCore != null)
            PostToCore(overlayCore, new Dictionary<string, object> { { "type", "dismiss" } });
        if (overlayHwndHost != null && overlayHwndHost.Handle != IntPtr.Zero)
            ShowWindow(overlayHwndHost.Handle, SwHide);
    }

    private void HandleSensorLine(string line, long gen)
    {
        Dictionary<string, object> msg;
        try
        {
            msg = json.Deserialize<Dictionary<string, object>>(line);
        }
        catch
        {
            return;
        }
        if (msg == null || !msg.ContainsKey("type")) return;

        string type = Convert.ToString(msg["type"]);
        if (type == "dismiss")
        {
            if (wpfApp != null && !quitting)
            {
                wpfApp.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (overlayReady && overlayCore != null && hideOverlayCts != null)
                    {
                        PostToCore(overlayCore, new Dictionary<string, object> { { "type", "dismiss" } });
                        ShowOverlayTemporarily(250);
                    }
                }));
            }
            return;
        }

        if (type != "copy" || !settings.enabled) return;

        string source = msg.ContainsKey("source") ? Convert.ToString(msg["source"]) : "cursor";
        string text = msg.ContainsKey("text") ? Convert.ToString(msg["text"]) : "";
        int charCount = msg.ContainsKey("charCount") ? Convert.ToInt32(msg["charCount"]) : text.Length;
        var rawRects = msg.ContainsKey("rects") ? msg["rects"] as System.Collections.ArrayList : null;
        var rawCursor = msg.ContainsKey("cursor") ? msg["cursor"] as Dictionary<string, object> : null;

        if (wpfApp != null && !quitting)
        {
            wpfApp.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!settings.enabled || Interlocked.Read(ref sensorGeneration) != gen) return;
                UpdateOverlayScale();
                var localRects = new List<Dictionary<string, object>>();
                if (rawRects != null)
                {
                    foreach (object item in rawRects)
                    {
                        var r = item as Dictionary<string, object>;
                        if (r == null) continue;
                        double x = (ToDouble(r, "x") - overlayPhysX) / overlayScale;
                        double y = (ToDouble(r, "y") - overlayPhysY) / overlayScale;
                        double w = ToDouble(r, "w") / overlayScale;
                        double h = ToDouble(r, "h") / overlayScale;
                        if (w > 0 && h > 0)
                        {
                            localRects.Add(new Dictionary<string, object>
                            {
                                { "x", x }, { "y", y }, { "w", w }, { "h", h }
                            });
                        }
                    }
                }

                double cx = rawCursor != null ? (ToDouble(rawCursor, "x") - overlayPhysX) / overlayScale : 0;
                double cy = rawCursor != null ? (ToDouble(rawCursor, "y") - overlayPhysY) / overlayScale : 0;
                DispatchOverlayCopy(source, text, charCount, localRects, cx, cy);
            }));
        }
    }

    private void SetupTray()
    {
        trayIcon = new NotifyIcon
        {
            Text = "GlassCopy",
            Icon = CreateTrayIcon(),
            Visible = true
        };
        trayIcon.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowStudio();
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 GlassCopy", null, (s, e) => ShowStudio());
        pauseMenuItem = new ToolStripMenuItem(settings.enabled ? "暂停监听" : "恢复监听", null, (s, e) =>
        {
            ApplySettingsUpdate(new Dictionary<string, object> { { "enabled", !settings.enabled } });
        });
        menu.Items.Add(pauseMenuItem);

        startupMenuItem = new ToolStripMenuItem("开机自启动", null, (s, e) =>
        {
            ApplySettingsUpdate(new Dictionary<string, object> { { "launchAtStartup", !settings.launchAtStartup } });
        });
        startupMenuItem.Checked = settings.launchAtStartup;
        menu.Items.Add(startupMenuItem);

        menu.Items.Add("预览特效", null, (s, e) => TriggerDemo(null));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (s, e) => QuitApp());
        trayIcon.ContextMenuStrip = menu;
    }

    private static Icon CreateTrayIcon()
    {
        const int size = 32;
        using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = Math.Max(8 - x, Math.Max(x - 23, 0));
                    double dy = Math.Max(8 - y, Math.Max(y - 23, 0));
                    double alpha = Math.Min(1.0, Math.Max(0.0, 7.5 - Math.Sqrt(dx * dx + dy * dy)));
                    if (alpha <= 0.01) continue;

                    bool inside = x >= 7 && x <= 24 && y >= 10 && y <= 21;
                    bool rim = inside && (x <= 8 || x >= 23 || y == 10 || y == 21);
                    bool sheen = inside && (x - y >= 1 && x - y <= 4);

                    int r = rim ? 206 : sheen ? 93 : inside ? 48 : 18;
                    int g = rim ? 239 : sheen ? 167 : inside ? 98 : 31;
                    int b = rim ? 255 : sheen ? 223 : inside ? 150 : 52;
                    bmp.SetPixel(x, y, System.Drawing.Color.FromArgb((int)(alpha * 255), r, g, b));
                }
            }
            IntPtr hIcon = bmp.GetHicon();
            Icon icon = (Icon)Icon.FromHandle(hIcon).Clone();
            DestroyIcon(hIcon);
            return icon;
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(settingsFile))
            {
                var raw = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsFile, Encoding.UTF8));
                if (raw != null)
                {
                    if (raw.ContainsKey("theme") && ValidThemes.Contains(Convert.ToString(raw["theme"])))
                        settings.theme = Convert.ToString(raw["theme"]);
                    if (raw.ContainsKey("motionPreset") && ValidMotions.Contains(Convert.ToString(raw["motionPreset"])))
                        settings.motionPreset = Convert.ToString(raw["motionPreset"]);
                    if (raw.ContainsKey("showBadge") && raw["showBadge"] is bool)
                        settings.showBadge = (bool)raw["showBadge"];
                    if (raw.ContainsKey("enabled") && raw["enabled"] is bool)
                        settings.enabled = (bool)raw["enabled"];
                }
            }
        }
        catch { }
        settings.launchAtStartup = GetStartupRegistryEnabled();
    }

    private void SaveSettings()
    {
        try
        {
            File.WriteAllText(settingsFile, json.Serialize(SettingsToDict()), Encoding.UTF8);
        }
        catch { }
    }

    private void ApplySettingsUpdate(Dictionary<string, object> partial)
    {
        bool prevEnabled = settings.enabled;
        bool prevStartup = settings.launchAtStartup;

        if (partial.ContainsKey("theme") && ValidThemes.Contains(Convert.ToString(partial["theme"])))
            settings.theme = Convert.ToString(partial["theme"]);
        if (partial.ContainsKey("motionPreset") && ValidMotions.Contains(Convert.ToString(partial["motionPreset"])))
            settings.motionPreset = Convert.ToString(partial["motionPreset"]);
        if (partial.ContainsKey("showBadge") && partial["showBadge"] is bool)
            settings.showBadge = (bool)partial["showBadge"];
        if (partial.ContainsKey("enabled") && partial["enabled"] is bool)
            settings.enabled = (bool)partial["enabled"];
        if (partial.ContainsKey("launchAtStartup") && partial["launchAtStartup"] is bool)
            settings.launchAtStartup = (bool)partial["launchAtStartup"];

        if (settings.launchAtStartup != prevStartup)
        {
            SetStartupRegistry(settings.launchAtStartup);
            settings.launchAtStartup = GetStartupRegistryEnabled();
        }

        if (settings.enabled != prevEnabled)
        {
            if (settings.enabled) StartSensor();
            else StopSensor();
        }

        SaveSettings();

        if (pauseMenuItem != null)
            pauseMenuItem.Text = settings.enabled ? "暂停监听" : "恢复监听";
        if (startupMenuItem != null)
            startupMenuItem.Checked = settings.launchAtStartup;

        var msg = new Dictionary<string, object>
        {
            { "type", "settings-change" },
            { "payload", SettingsToDict() }
        };
        if (overlayReady && overlayCore != null) PostToCore(overlayCore, msg);
        if (studioReady && studioWebView != null && studioWebView.CoreWebView2 != null)
            PostToCore(studioWebView.CoreWebView2, msg);
    }

    private Dictionary<string, object> SettingsToDict()
    {
        return new Dictionary<string, object>
        {
            { "theme", settings.theme },
            { "motionPreset", settings.motionPreset },
            { "showBadge", settings.showBadge },
            { "launchAtStartup", settings.launchAtStartup },
            { "enabled", settings.enabled }
        };
    }

    private static bool GetStartupRegistryEnabled()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
            {
                if (key == null) return false;
                string val = Convert.ToString(key.GetValue(RunRegName));
                if (string.IsNullOrEmpty(val)) return false;
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                return val.IndexOf(exePath, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        catch { return false; }
    }

    private static void SetStartupRegistry(bool enable)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
            {
                if (key == null) return;
                if (enable)
                {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    key.SetValue(RunRegName, "\"" + exePath + "\" --background");
                }
                else
                {
                    key.DeleteValue(RunRegName, false);
                }
            }
        }
        catch { }
    }

    private static double ToDouble(Dictionary<string, object> dict, string key)
    {
        if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return 0;
        return Convert.ToDouble(dict[key]);
    }

    private static void EnableDpiAwareness()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
        }
        catch { }
        try { SetProcessDPIAware(); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice(
        IntPtr dxgiDevice,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IDCompositionDevice device);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint pt);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
