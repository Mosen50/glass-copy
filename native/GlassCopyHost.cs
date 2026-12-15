using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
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
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WpfApplication = System.Windows.Application;
using PhysicalPoint = System.Drawing.Point;
using PhysicalRect = System.Windows.Rect;

[assembly: System.Reflection.AssemblyVersion("1.2.4.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.2.4")]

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
    private const uint LwaAlpha = 0x00000002;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    private OverlayHostWindow(int x, int y, int width, int height)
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
        if (!SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha))
        {
            int error = Marshal.GetLastWin32Error();
            DestroyHandle();
            throw new Win32Exception(error, "Could not set the overlay's layered window attributes.");
        }
    }

    public static Task<OverlayHostWindow> CreateAsync(int x, int y, int width, int height)
    {
        var ready = new TaskCompletionSource<OverlayHostWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        // ShowWindow can wait for the HWND's owner. Keep that pump independent of WPF and WebView2.
        var thread = new Thread(() =>
        {
            OverlayHostWindow window;
            try { window = new OverlayHostWindow(x, y, width, height); }
            catch (Exception error)
            {
                ready.SetException(error);
                return;
            }

            ready.SetResult(window);
            try { Dispatcher.Run(); }
            finally { window.DestroyHandle(); }
        }) { IsBackground = true, Name = "GlassCopy overlay HWND" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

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
        dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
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
    private const string ShowStudioEventName = @"Local\GlassCopy_ShowStudio_Event";
    private const int BackdropPadding = 20;
    private const int PngSizeLimit = 180 * 1024;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const int OverlayWatchdogMs = 1400;
    private const uint EventSystemForeground = 0x0003;
    private const uint WinEventOutOfContext = 0x0000;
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
    private bool showStudioOnStartup;

    private WpfApplication wpfApp;
    private CoreWebView2Environment webEnv;

    // DirectComposition renders the overlay without WebView2 child windows.
    private OverlayHostWindow overlayHwndHost;
    private IDCompositionDevice dcompDevice;
    private IDCompositionTarget dcompTarget;
    private IDCompositionVisual dcompVisual;
    private CoreWebView2CompositionController overlayController;
    private CoreWebView2 overlayCore;
    private bool overlayReady;
    private CancellationTokenSource hideOverlayCts;
    private readonly object overlayVisibilityGate = new object();
    private System.Threading.Timer overlayWatchdog;
    private WinEventProc foregroundProc;
    private IntPtr foregroundHook;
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
    private Icon appIcon;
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

        bool background = Array.Exists(args, arg => string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase));
        bool createdNew;
        // Publish the event before the mutex so an immediate relaunch can signal during startup.
        using (var showStudio = new EventWaitHandle(false, EventResetMode.AutoReset, ShowStudioEventName))
        using (var mutex = new Mutex(true, "Local\\GlassCopy_WebView2_SingleInstance", out createdNew))
        {
            if (!createdNew)
            {
                if (!background) showStudio.Set();
                return;
            }

            var host = new GlassCopyHost(background);
            host.Run(showStudio);
        }
    }

    private GlassCopyHost(bool background)
    {
        showStudioOnStartup = !background;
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

    private void Run(EventWaitHandle showStudio)
    {
        LoadSettings();

        wpfApp = new WpfApplication();
        wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        wpfApp.Startup += OnWpfStartup;
        wpfApp.Exit += OnWpfExit;
        using (var quit = new ManualResetEvent(false))
        {
            var listener = new Thread(() =>
            {
                var signals = new WaitHandle[] { quit, showStudio };
                while (WaitHandle.WaitAny(signals) == 1)
                    wpfApp.Dispatcher.BeginInvoke(new Action(ShowStudio));
            }) { IsBackground = true, Name = "GlassCopy Studio wake-up" };
            listener.Start();
            try
            {
                wpfApp.Run();
            }
            finally
            {
                quit.Set();
                listener.Join();
            }
        }
    }

    private async void OnWpfStartup(object sender, StartupEventArgs e)
    {
        try
        {
            foregroundProc = OnForegroundChanged;
            foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero,
                foregroundProc, 0, 0, WinEventOutOfContext);
            if (foregroundHook == IntPtr.Zero)
                throw new InvalidOperationException("Could not listen for foreground window changes.");

            Directory.CreateDirectory(userDataDir);
            string wv2Data = Path.Combine(userDataDir, "WebView2");
            var options = new CoreWebView2EnvironmentOptions("--disable-background-timer-throttling");
            webEnv = await CoreWebView2Environment.CreateAsync(null, wv2Data, options);

            SetupTray();
            if (settings.enabled)
                StartSensor();

            await InitOverlayComposition();
            if (quitting) return;
            InitStudioWindow();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            if (showStudioOnStartup)
                ShowStudio();
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show(
                "GlassCopy could not initialize:\n" + ex.Message,
                "GlassCopy",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            QuitApp();
        }
    }

    private void OnWpfExit(object sender, ExitEventArgs e)
    {
        quitting = true;
        if (foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(foregroundHook);
            foregroundHook = IntPtr.Zero;
        }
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
        if (appIcon != null)
        {
            appIcon.Dispose();
            appIcon = null;
        }
    }

    private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime)
    {
        if (!quitting)
            HideOverlayImmediately();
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
    triggerDemo: function(payload) {
      return invoke('trigger-demo', payload && Object.assign({}, payload, {
        screenX: window.screenX, screenY: window.screenY
      }));
    },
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
        var window = await OverlayHostWindow.CreateAsync(overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH);
        if (quitting)
        {
            window.Dispose();
            return;
        }
        overlayHwndHost = window;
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
        overlayController.IsVisible = false;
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
        ++eventCounter;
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
        long id = eventCounter;
        if (overlayController != null) overlayController.IsVisible = true;
        SetWindowPos(hwnd, HwndTopmost, overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH, SwpNoActivate);
        if (quitting || id != eventCounter) return;

        lock (overlayVisibilityGate)
        {
            // Every copy in the current visible period shares the native deadline.
            if (overlayWatchdog == null)
                ArmOverlayWatchdog(hwnd);
            ShowWindow(hwnd, SwShowNoActivate);
        }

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
                if (hideOverlayCts == cts)
                    HideOverlayImmediately();
            }));
        });
    }

    private void ArmOverlayWatchdog(IntPtr hwnd)
    {
        System.Threading.Timer watchdog = null;
        watchdog = new System.Threading.Timer(_ =>
        {
            lock (overlayVisibilityGate)
            {
                if (overlayWatchdog != watchdog) return;
                if (IsWindowVisible(hwnd))
                    ShowWindow(hwnd, SwHide);
                StopOverlayWatchdog();
            }
        }, null, OverlayWatchdogMs, Timeout.Infinite);
        overlayWatchdog = watchdog;
    }

    private void StopOverlayWatchdog()
    {
        if (overlayWatchdog == null) return;
        overlayWatchdog.Dispose();
        overlayWatchdog = null;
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
            Icon = Imaging.CreateBitmapSourceFromHIcon(
                appIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()),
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
        if (quitting) return;
        HideOverlayImmediately();
        if (studioWindow == null)
        {
            showStudioOnStartup = true;
            return;
        }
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
        double studioScale = 1.0;
        double offsetX = 0;
        double offsetY = 0;

        if (payload != null && studioWebView != null && studioWebView.IsVisible)
        {
            IntPtr studioHwnd = new WindowInteropHelper(studioWindow).Handle;
            try
            {
                uint dpi = GetDpiForWindow(studioHwnd);
                if (dpi != 0) studioScale = dpi / 96.0;
            }
            catch (EntryPointNotFoundException)
            {
                studioScale = PresentationSource.FromVisual(studioWebView).CompositionTarget.TransformToDevice.M11;
            }

            // The renderer adds window.screenX/Y to its viewport coordinates.
            // Anchor the viewport at the physical WebView origin on the Studio monitor.
            System.Windows.Point origin = studioWebView.PointToScreen(new System.Windows.Point());
            offsetX = origin.X - ToDouble(payload, "screenX") * studioScale;
            offsetY = origin.Y - ToDouble(payload, "screenY") * studioScale;
        }

        var rects = ReadPhysicalRects(payload, studioScale, offsetX, offsetY);
        if (rects.Count == 0)
        {
            UpdateOverlayScale();
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            double width = 320 * overlayScale;
            double height = 36 * overlayScale;
            rects.Add(new PhysicalRect(area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2, width, height));
        }

        double curX = rects[0].X + rects[0].Width / 2;
        double curY = rects[0].Y + rects[0].Height / 2;
        object cursor;
        if (payload != null && payload.TryGetValue("cursor", out cursor))
        {
            var point = cursor as Dictionary<string, object>;
            if (point != null)
            {
                curX = ToDouble(point, "x") * studioScale + offsetX;
                curY = ToDouble(point, "y") * studioScale + offsetY;
            }
        }

        string text = (payload != null && payload.ContainsKey("text"))
            ? Convert.ToString(payload["text"])
            : "GlassCopy preview";

        DispatchOverlayCopy("demo", text, text.Length, rects, curX, curY);
    }

    private static List<PhysicalRect> ReadPhysicalRects(
        Dictionary<string, object> message, double scale, double offsetX, double offsetY)
    {
        var rects = new List<PhysicalRect>();
        object value;
        if (message == null || !message.TryGetValue("rects", out value)) return rects;
        var rawRects = value as System.Collections.IList;
        if (rawRects == null) return rects;

        foreach (object item in rawRects)
        {
            var rect = item as Dictionary<string, object>;
            if (rect == null) continue;
            double w = ToDouble(rect, "w") * scale;
            double h = ToDouble(rect, "h") * scale;
            if (w > 0 && h > 0)
                rects.Add(new PhysicalRect(ToDouble(rect, "x") * scale + offsetX,
                    ToDouble(rect, "y") * scale + offsetY, w, h));
        }
        return rects;
    }

    private Dictionary<string, object> ToOverlayRect(double x, double y, double w, double h)
    {
        return new Dictionary<string, object>
        {
            { "x", (x - overlayPhysX) / overlayScale },
            { "y", (y - overlayPhysY) / overlayScale },
            { "w", w / overlayScale },
            { "h", h / overlayScale }
        };
    }

    private Bitmap CaptureBackdrop(List<PhysicalRect> rects, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (rects.Count == 0 || overlayHwndHost == null || overlayHwndHost.Handle == IntPtr.Zero ||
            IsWindowVisible(overlayHwndHost.Handle))
            return null;

        PhysicalRect union = rects[0];
        for (int i = 1; i < rects.Count; i++)
            union.Union(rects[i]);
        union.Inflate(BackdropPadding, BackdropPadding);
        union.Intersect(new PhysicalRect(overlayPhysX, overlayPhysY, overlayPhysW, overlayPhysH));
        if (union.IsEmpty) return null;

        bounds = Rectangle.FromLTRB((int)Math.Floor(union.Left), (int)Math.Floor(union.Top),
            (int)Math.Ceiling(union.Right), (int)Math.Ceiling(union.Bottom));
        if (bounds.Width < 16 || bounds.Height < 16 || bounds.Width > 1600 || bounds.Height > 900 ||
            bounds.Width * bounds.Height > 900000)
            return null;

        Bitmap bitmap = null;
        try
        {
            bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Location, PhysicalPoint.Empty, bounds.Size);
            return bitmap;
        }
        catch
        {
            if (bitmap != null) bitmap.Dispose();
            return null;
        }
    }

    private static string EncodeBackdrop(Bitmap bitmap)
    {
        using (bitmap)
        using (var stream = new MemoryStream())
        {
            try
            {
                bitmap.Save(stream, ImageFormat.Png);
                string mimeType = "image/png";
                if (stream.Length > PngSizeLimit)
                {
                    stream.SetLength(0);
                    bitmap.Save(stream, ImageFormat.Jpeg);
                    mimeType = "image/jpeg";
                }
                return "data:" + mimeType + ";base64," +
                    Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
            }
            catch
            {
                return null;
            }
        }
    }

    private async void DispatchOverlayCopy(
        string source,
        string text,
        int charCount,
        List<PhysicalRect> physicalRects,
        double cursorX,
        double cursorY)
    {
        if (quitting || !overlayReady || overlayCore == null) return;
        UpdateOverlayScale();
        long id = ++eventCounter;

        var localRects = new List<Dictionary<string, object>>(physicalRects.Count);
        foreach (PhysicalRect rect in physicalRects)
            localRects.Add(ToOverlayRect(rect.X, rect.Y, rect.Width, rect.Height));
        var center = physicalRects.Count > 0
            ? new PhysicalPoint((int)Math.Floor(physicalRects[0].X + physicalRects[0].Width / 2),
                (int)Math.Floor(physicalRects[0].Y + physicalRects[0].Height / 2))
            : new PhysicalPoint((int)cursorX, (int)cursorY);
        Rectangle area = Screen.FromPoint(center).WorkingArea;

        var copyEvent = new Dictionary<string, object>
        {
            { "type", "copy" },
            { "id", id },
            { "timestamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
            { "source", source },
            { "text", text ?? "" },
            { "charCount", charCount },
            { "rects", localRects },
            { "cursor", new Dictionary<string, object>
                {
                    { "x", (cursorX - overlayPhysX) / overlayScale },
                    { "y", (cursorY - overlayPhysY) / overlayScale }
                } },
            { "monitorBounds", ToOverlayRect(area.X, area.Y, area.Width, area.Height) }
        };

        Rectangle captureBounds;
        Bitmap bitmap = CaptureBackdrop(physicalRects, out captureBounds);
        if (bitmap != null)
        {
            var backdrop = ToOverlayRect(captureBounds.X, captureBounds.Y, captureBounds.Width, captureBounds.Height);
            // Encoding can take longer than the desktop blit, especially over photos.
            string dataUrl = await Task.Run(() => EncodeBackdrop(bitmap));
            if (quitting || id != eventCounter) return;
            if (dataUrl != null)
            {
                backdrop.Add("dataUrl", dataUrl);
                copyEvent.Add("backdrop", backdrop);
            }
        }

        ShowOverlayTemporarily(1300);
        if (quitting || id != eventCounter) return;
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
        proc.ErrorDataReceived += (s, e) => { };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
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
        ++eventCounter;
        bool wasShowing = hideOverlayCts != null;
        lock (overlayVisibilityGate)
        {
            if (overlayHwndHost != null && overlayHwndHost.Handle != IntPtr.Zero
                && IsWindowVisible(overlayHwndHost.Handle))
            {
                ShowWindow(overlayHwndHost.Handle, SwHide);
                wasShowing = true;
            }
            StopOverlayWatchdog();
        }
        if (hideOverlayCts != null)
        {
            try { hideOverlayCts.Cancel(); hideOverlayCts.Dispose(); } catch { }
            hideOverlayCts = null;
        }
        if (overlayController != null)
            overlayController.IsVisible = false;
        if (wasShowing && overlayReady && overlayCore != null)
            PostToCore(overlayCore, new Dictionary<string, object> { { "type", "dismiss" } });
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
                    if (quitting || Interlocked.Read(ref sensorGeneration) != gen) return;
                    HideOverlayImmediately();
                }));
            }
            return;
        }

        if (type != "copy" || !settings.enabled) return;

        string source = msg.ContainsKey("source") ? Convert.ToString(msg["source"]) : "cursor";
        string text = msg.ContainsKey("text") ? Convert.ToString(msg["text"]) : "";
        int charCount = msg.ContainsKey("charCount") ? Convert.ToInt32(msg["charCount"]) : text.Length;
        var rawCursor = msg.ContainsKey("cursor") ? msg["cursor"] as Dictionary<string, object> : null;

        if (wpfApp != null && !quitting)
        {
            wpfApp.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!settings.enabled || Interlocked.Read(ref sensorGeneration) != gen) return;
                NativePoint cursor = new NativePoint();
                if (rawCursor == null) GetCursorPos(out cursor);
                DispatchOverlayCopy(source, text, charCount, ReadPhysicalRects(msg, 1, 0, 0),
                    rawCursor != null ? ToDouble(rawCursor, "x") : cursor.X,
                    rawCursor != null ? ToDouble(rawCursor, "y") : cursor.Y);
            }));
        }
    }

    private void SetupTray()
    {
        try { appIcon = Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath); }
        catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception) { }
        if (appIcon == null) appIcon = CreateTrayIcon();

        trayIcon = new NotifyIcon
        {
            Text = "GlassCopy",
            Icon = appIcon,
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

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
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
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
