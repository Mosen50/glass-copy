using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;
using Application = System.Windows.Forms.Application;

internal sealed class CopySensor : NativeWindow
{
    private const int ClipboardUpdateMessage = 0x031D;
    private const int QuitMessage = 0x0012;
    private const int ShortcutWindowMs = 1000;
    private const int DuplicateWindowMs = 120;
    private const int DragWindowMs = 8000;
    private const int GesturePollMs = 16;
    private const int GestureSampleWindowMs = 100;
    private const int PreviewLimit = 160;
    private const int RectLimit = 48;
    private const int AutomationBudgetMs = 220;
    private const int KeyboardLowLevelHook = 13;
    private const int MouseLowLevelHook = 14;
    private const int LeftControlKey = 0xA2;
    private const int RightControlKey = 0xA3;
    private const int LeftAltKey = 0xA4;
    private const int RightAltKey = 0xA5;
    private const int TabKey = 0x09;
    private const int EscapeKey = 0x1B;
    private const int PageUpKey = 0x21;
    private const int PageDownKey = 0x22;
    private const int LeftWinKey = 0x5B;
    private const int RightWinKey = 0x5C;
    private const int F4Key = 0x73;
    private const int WKey = 0x57;
    private const int VirtualScreenWidth = 78;
    private const int VirtualScreenHeight = 79;
    private const uint UnicodeText = 13;
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Regex CommandPattern = new Regex(
        @"\A\s*\{\s*(?:""type""\s*:\s*""(?<quit>quit)""|"
        + @"""type""\s*:\s*""config""\s*,\s*""anyCopy""\s*:\s*(?<anyCopy>true|false)|"
        + @"""anyCopy""\s*:\s*(?<anyCopy>true|false)\s*,\s*""type""\s*:\s*""config"")\s*\}\s*\z",
        RegexOptions.CultureInvariant);

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly BlockingCollection<ClipboardUpdate> updates = new BlockingCollection<ClipboardUpdate>(8);
    private readonly ConcurrentQueue<string> outboundLines = new ConcurrentQueue<string>();
    private readonly AutoResetEvent outboundSignal = new AutoResetEvent(false);
    private volatile bool stopping;
    private int pendingDismissFlag;
    private readonly HookProc keyboardProc;
    private readonly HookProc mouseProc;
    private uint hookThreadId;
    private uint clipboardThreadId;
    private volatile Exception clipboardError;
    private volatile bool anyCopy;
    private bool leftCtrl;
    private bool rightCtrl;
    private bool leftAlt;
    private bool rightAlt;
    private long lastShortcut = -ShortcutWindowMs - 1;
    private long dismissGeneration;
    private bool leftDown;
    private PixelPoint dragMin;
    private PixelPoint dragMax;
    // The hook publishes a completed gesture or a cancellation between two version increments.
    private int gestureVersion;
    private PixelPoint gestureMin;
    private PixelPoint gestureMax;
    private PixelPoint gestureEnd;
    private long gestureTime = -1;
    private long lastDismissSent = -200;
    private int lastGestureVersion;
    private Rect lastDrag = Rect.Empty;
    private Point lastDragEnd;
    private IntPtr dragWindow;
    private long lastDragTime;
    private Task<List<Rect>> automationQuery;

    private CopySensor()
    {
        keyboardProc = OnKeyboard;
        mouseProc = OnMouse;
    }

    [STAThread]
    private static int Main()
    {
        EnableDpiAwareness();
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true });

        try
        {
            new CopySensor().Run();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("CopySensor: " + error.Message);
            return 1;
        }
    }

    private void Run()
    {
        hookThreadId = GetCurrentThreadId();
        NativeMessage message;
        // Create the hook thread's message queue before any worker can request shutdown.
        PeekMessage(out message, IntPtr.Zero, 0, 0, 0);

        Thread clipboardThread;
        using (var clipboardReady = new ManualResetEvent(false))
        {
            clipboardThread = new Thread(() => RunClipboard(clipboardReady))
                { IsBackground = true, Name = "GlassCopy clipboard listener" };
            clipboardThread.SetApartmentState(ApartmentState.STA);
            clipboardThread.Start();
            clipboardReady.WaitOne();
        }

        IntPtr keyboardHook = IntPtr.Zero;
        IntPtr mouseHook = IntPtr.Zero;
        try
        {
            if (clipboardError != null)
                throw clipboardError;

            leftCtrl = GetAsyncKeyState(LeftControlKey) < 0;
            rightCtrl = GetAsyncKeyState(RightControlKey) < 0;
            leftAlt = GetAsyncKeyState(LeftAltKey) < 0;
            rightAlt = GetAsyncKeyState(RightAltKey) < 0;
            IntPtr module = GetModuleHandle(null);
            keyboardHook = SetWindowsHookEx(KeyboardLowLevelHook, keyboardProc, module, 0);
            if (keyboardHook == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the copy shortcut hook.");
            mouseHook = SetWindowsHookEx(MouseLowLevelHook, mouseProc, module, 0);
            if (mouseHook == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the mouse selection hook.");

            new Thread(FlushOutbound) { IsBackground = true, Name = "GlassCopy stdout" }.Start();
            new Thread(ProcessUpdates) { IsBackground = true, Name = "GlassCopy clipboard worker" }.Start();
            new Thread(ReadCommands) { IsBackground = true, Name = "GlassCopy commands" }.Start();

            while (!stopping)
            {
                int result = GetMessage(out message, IntPtr.Zero, 0, 0);
                if (result == 0)
                    break;
                if (result == -1)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The hook message pump failed.");
                DispatchMessage(ref message);
            }

            if (clipboardError != null)
                throw clipboardError;
        }
        finally
        {
            if (mouseHook != IntPtr.Zero)
                UnhookWindowsHookEx(mouseHook);
            if (keyboardHook != IntPtr.Zero)
                UnhookWindowsHookEx(keyboardHook);

            stopping = true;
            outboundSignal.Set();
            PostThreadMessage(clipboardThreadId, QuitMessage, IntPtr.Zero, IntPtr.Zero);
            // Clipboard access and a blocked stdout pipe must never hold up process exit.
            clipboardThread.Join(100);
        }
    }

    private void RunClipboard(ManualResetEvent ready)
    {
        bool listening = false;
        bool initialized = false;
        System.Windows.Forms.Timer gestureTimer = null;
        try
        {
            clipboardThreadId = GetCurrentThreadId();
            CreateHandle(new CreateParams { Caption = "GlassCopy Copy Sensor", Parent = new IntPtr(-3) });
            listening = AddClipboardFormatListener(Handle);
            if (!listening)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not listen for clipboard changes.");

            gestureTimer = new System.Windows.Forms.Timer { Interval = GesturePollMs };
            gestureTimer.Tick += (sender, args) => RefreshMouseGesture();
            gestureTimer.Start();
            initialized = true;
            ready.Set();
            if (!stopping)
                Application.Run();
        }
        catch (Exception error)
        {
            clipboardError = error;
            if (initialized)
                RequestStop();
        }
        finally
        {
            if (!initialized)
                ready.Set();
            if (gestureTimer != null)
                gestureTimer.Dispose();
            if (listening)
                RemoveClipboardFormatListener(Handle);
            if (Handle != IntPtr.Zero)
                DestroyHandle();
            updates.CompleteAdding();
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == ClipboardUpdateMessage && !stopping)
            QueueClipboardUpdate();

        base.WndProc(ref message);
    }

    private void ReadCommands()
    {
        try
        {
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                Match command = CommandPattern.Match(line);
                if (command.Groups["quit"].Success)
                    break;
                if (command.Groups["anyCopy"].Success)
                    anyCopy = command.Groups["anyCopy"].Value == "true";
            }
        }
        catch (IOException)
        {
            // A closed stdin pipe also ends the sensor.
        }
        RequestStop();
    }

    private void RequestStop()
    {
        stopping = true;
        PostThreadMessage(hookThreadId, QuitMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            int key = Marshal.ReadInt32(data);
            int kind = message.ToInt32();
            bool pressed = kind == 0x0100 || kind == 0x0104;
            bool released = kind == 0x0101 || kind == 0x0105;
            if (pressed || released)
            {
                if (key == LeftControlKey)
                    leftCtrl = pressed;
                else if (key == RightControlKey)
                    rightCtrl = pressed;
                else if (key == LeftAltKey)
                    leftAlt = pressed;
                else if (key == RightAltKey)
                    rightAlt = pressed;
                else if (pressed)
                {
                    bool ctrlDown = leftCtrl || rightCtrl;
                    bool altDown = leftAlt || rightAlt;
                    if (ctrlDown && !altDown && (key == 0x43 || key == 0x2D))
                        Interlocked.Exchange(ref lastShortcut, clock.ElapsedMilliseconds);
                    else if (
                        key == EscapeKey || key == PageUpKey || key == PageDownKey
                        || key == LeftWinKey || key == RightWinKey
                        || (altDown && (key == TabKey || key == F4Key))
                        || (ctrlDown && key == WKey))
                        EmitDismiss();
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            int kind = message.ToInt32();
            if (kind == 0x0201)
            {
                leftDown = true;
                dragMin = dragMax = ReadHookPoint(data);
                Interlocked.Increment(ref gestureVersion);
                gestureTime = -1;
                Interlocked.Increment(ref gestureVersion);
                EmitDismiss();
            }
            else if (leftDown && (kind == 0x0200 || kind == 0x0202))
            {
                PixelPoint point = ReadHookPoint(data);
                dragMin.X = Math.Min(dragMin.X, point.X);
                dragMin.Y = Math.Min(dragMin.Y, point.Y);
                dragMax.X = Math.Max(dragMax.X, point.X);
                dragMax.Y = Math.Max(dragMax.Y, point.Y);
                if (kind == 0x0202)
                {
                    leftDown = false;
                    Interlocked.Increment(ref gestureVersion);
                    gestureMin = dragMin;
                    gestureMax = dragMax;
                    gestureEnd = point;
                    gestureTime = clock.ElapsedMilliseconds;
                    Interlocked.Increment(ref gestureVersion);
                }
            }
            else if (kind == 0x0204 || kind == 0x0207 || kind == 0x020A || kind == 0x020E)
            {
                EmitDismiss();
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private void EmitDismiss()
    {
        Interlocked.Increment(ref dismissGeneration);
        if (Interlocked.Exchange(ref pendingDismissFlag, 1) == 0)
            outboundSignal.Set();
    }

    private void EnqueueOutbound(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        outboundLines.Enqueue(line);
        outboundSignal.Set();
    }

    private void FlushOutbound()
    {
        try
        {
            Console.WriteLine("{\"type\":\"ready\"}");
            while (!stopping)
            {
                outboundSignal.WaitOne(250);
                DrainOutbound();
            }
            DrainOutbound();
        }
        catch (IOException)
        {
            RequestStop();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void DrainOutbound()
    {
        if (Interlocked.Exchange(ref pendingDismissFlag, 0) != 0)
        {
            long now = clock.ElapsedMilliseconds;
            if (now - lastDismissSent >= 50)
            {
                lastDismissSent = now;
                Console.WriteLine("{\"type\":\"dismiss\"}");
            }
        }
        string line;
        while (outboundLines.TryDequeue(out line))
        {
            Console.WriteLine(line);
        }
    }

    private static PixelPoint ReadHookPoint(IntPtr data)
    {
        return new PixelPoint { X = Marshal.ReadInt32(data), Y = Marshal.ReadInt32(data, sizeof(int)) };
    }

    private void RefreshMouseGesture()
    {
        int version = Volatile.Read(ref gestureVersion);
        if (version == lastGestureVersion || (version & 1) != 0)
            return;

        PixelPoint min = gestureMin;
        PixelPoint max = gestureMax;
        PixelPoint end = gestureEnd;
        long time = gestureTime;
        if (Interlocked.CompareExchange(ref gestureVersion, 0, 0) != version)
            return;

        lastGestureVersion = version;
        lastDrag = Rect.Empty;
        // Associate coordinates only while the foreground sample is close to mouse-up.
        if (time < 0 || clock.ElapsedMilliseconds - time > GestureSampleWindowMs
            || (long)max.X - min.X < 8 || (long)max.Y - min.Y < 6)
            return;

        dragWindow = GetForegroundWindow();
        lastDrag = new Rect(new Point(min.X, min.Y), new Point(max.X, max.Y));
        lastDragEnd = new Point(end.X, end.Y);
        lastDragTime = time;
    }

    private void QueueClipboardUpdate()
    {
        long now = clock.ElapsedMilliseconds;
        long shortcutTime = Interlocked.Read(ref lastShortcut);
        if ((!anyCopy && now - shortcutTime > ShortcutWindowMs) || !IsClipboardFormatAvailable(UnicodeText))
            return;

        long dismissGen = Interlocked.Read(ref dismissGeneration);
        RefreshMouseGesture();
        IntPtr foreground = GetForegroundWindow();
        PixelPoint cursor;
        if (!GetPhysicalCursorPos(out cursor))
            GetCursorPos(out cursor);
        double maxArea = GetSystemMetrics(VirtualScreenWidth) * (double)GetSystemMetrics(VirtualScreenHeight) * 0.92;
        Rect drag = Rect.Empty;
        Point dragEnd = new Point(cursor.X, cursor.Y);
        bool useDragEnd = false;
        if (lastGestureVersion == Volatile.Read(ref gestureVersion) && foreground == dragWindow
            && now - lastDragTime <= DragWindowMs && IsUsable(lastDrag, maxArea))
        {
            drag = lastDrag;
            dragEnd = lastDragEnd;
            useDragEnd = true;
        }

        var update = new ClipboardUpdate
        {
            Sequence = GetClipboardSequenceNumber(),
            ClockTime = now,
            ShortcutTime = shortcutTime,
            Timestamp = (long)(DateTime.UtcNow - Epoch).TotalMilliseconds,
            DismissGen = dismissGen,
            Foreground = foreground,
            Cursor = cursor,
            DragEnd = dragEnd,
            HasDragEnd = useDragEnd,
            MaxArea = maxArea,
            Drag = drag,
            Caret = GetCaret(foreground)
        };
        if (!updates.TryAdd(update))
        {
            // The clipboard only retains the latest contents.
            ClipboardUpdate stale;
            updates.TryTake(out stale);
            updates.TryAdd(update);
        }
    }

    private void ProcessUpdates()
    {
        long id = 0;
        uint lastSequence = 0;
        long lastCopyTime = -DuplicateWindowMs - 1;
        int lastLength = 0;
        int lastHash = 0;
        string lastPreview = null;

        try
        {
            foreach (ClipboardUpdate update in updates.GetConsumingEnumerable())
            {
                if (update.Sequence != 0 && update.Sequence == lastSequence)
                    continue;
                string text = ReadClipboardText(update.Sequence);
                if (string.IsNullOrEmpty(text))
                    continue;

                int length = text.Length;
                int hash = text.GetHashCode();
                int previewLength = Math.Min(PreviewLimit, length);
                if (previewLength < length && char.IsHighSurrogate(text[previewLength - 1]))
                    previewLength--;
                string preview = text.Substring(0, previewLength);
                lastSequence = update.Sequence;
                if (update.ClockTime - lastCopyTime < DuplicateWindowMs
                    && length == lastLength && hash == lastHash && preview == lastPreview)
                    continue;

                lastCopyTime = update.ClockTime;
                lastLength = length;
                lastHash = hash;
                lastPreview = preview;
                WriteCopy(++id, update, preview, length);
            }
        }
        catch (IOException)
        {
            RequestStop();
        }
    }

    private static string ReadClipboardText(uint sequence)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(10);
                continue;
            }

            try
            {
                IntPtr data = GetClipboardData(UnicodeText);
                if (data == IntPtr.Zero)
                    return null;
                ulong byteSize = GlobalSize(data).ToUInt64();
                if (byteSize < 2)
                    return null;
                int maxChars = (int)Math.Min(byteSize / 2UL, 262144UL);
                IntPtr value = GlobalLock(data);
                if (value == IntPtr.Zero)
                    return null;
                try
                {
                    int length = 0;
                    while (length < maxChars && Marshal.ReadInt16(value, length * 2) != 0)
                        length++;
                    return length > 0 ? Marshal.PtrToStringUni(value, length) : string.Empty;
                }
                finally
                {
                    GlobalUnlock(data);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        return null;
    }

    private void WriteCopy(long id, ClipboardUpdate update, string preview, int length)
    {
        // Abort if user already clicked, scrolled, or switched/closed the window while queued
        if (Interlocked.Read(ref dismissGeneration) != update.DismissGen
            || (update.Foreground != IntPtr.Zero && GetForegroundWindow() != update.Foreground))
            return;

        List<Rect> rects = ResolveAutomation(update);

        // Re-check after UIA wait: if user clicked/closed/switched during UIA, drop stale copy!
        if (Interlocked.Read(ref dismissGeneration) != update.DismissGen
            || (update.Foreground != IntPtr.Zero && GetForegroundWindow() != update.Foreground))
            return;

        string source = "uia";
        if (rects.Count == 0)
        {
            bool looksMultiLine = (!update.Drag.IsEmpty && update.Drag.Height > 44)
                || (preview != null && (preview.IndexOf('\n') >= 0 || preview.IndexOf('\r') >= 0));
            if (!update.Drag.IsEmpty && !looksMultiLine)
            {
                source = "mouse";
                rects.Add(update.Drag);
            }
            else if (IsUsable(update.Caret, update.MaxArea) && !looksMultiLine)
            {
                source = "caret";
                rects.Add(update.Caret);
            }
            else
            {
                source = "cursor";
            }
        }

        var json = new StringBuilder(384);
        json.AppendFormat(CultureInfo.InvariantCulture,
            "{{\"type\":\"copy\",\"id\":{0},\"timestamp\":{1},\"source\":\"{2}\",\"text\":",
            id, update.Timestamp, source);
        AppendJsonString(json, preview);
        json.AppendFormat(CultureInfo.InvariantCulture, ",\"charCount\":{0},\"rects\":[", length);
        for (int index = 0; index < rects.Count; index++)
        {
            if (index > 0)
                json.Append(',');
            Rect rect = rects[index];
            json.AppendFormat(CultureInfo.InvariantCulture, "{{\"x\":{0:R},\"y\":{1:R},\"w\":{2:R},\"h\":{3:R}",
                rect.X, rect.Y, rect.Width, rect.Height);
            json.Append('}');
        }
        json.AppendFormat(CultureInfo.InvariantCulture, "],\"cursor\":{{\"x\":{0},\"y\":{1}}}}}",
            update.Cursor.X, update.Cursor.Y);
        if (!anyCopy)
            Interlocked.CompareExchange(ref lastShortcut, -ShortcutWindowMs - 1, update.ShortcutTime);
        EnqueueOutbound(json.ToString());
    }

    private static void AppendJsonString(StringBuilder json, string value)
    {
        json.Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '"': json.Append("\\\""); break;
                case '\\': json.Append("\\\\"); break;
                case '\b': json.Append("\\b"); break;
                case '\f': json.Append("\\f"); break;
                case '\n': json.Append("\\n"); break;
                case '\r': json.Append("\\r"); break;
                case '\t': json.Append("\\t"); break;
                default:
                    if (character < ' ' || char.IsSurrogate(character))
                        json.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)character);
                    else
                        json.Append(character);
                    break;
            }
        }
        json.Append('"');
    }

    private List<Rect> ResolveAutomation(ClipboardUpdate update)
    {
        // Keep one query in flight so an unresponsive accessibility provider cannot build a backlog.
        if (automationQuery != null && !automationQuery.IsCompleted)
            return new List<Rect>();

        automationQuery = Task.Factory.StartNew(() => FindAutomationRects(update),
            CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        try
        {
            return automationQuery.Wait(AutomationBudgetMs) ? automationQuery.Result : new List<Rect>();
        }
        catch (AggregateException)
        {
            return new List<Rect>();
        }
    }

    private static List<Rect> FindAutomationRects(ClipboardUpdate update)
    {
        var rects = new List<Rect>(RectLimit);
        if (update.Foreground == IntPtr.Zero || GetForegroundWindow() != update.Foreground)
            return rects;

        try
        {
            TreeWalker walker = TreeWalker.RawViewWalker;
            AutomationElement root = AutomationElement.RootElement;

            // 1. Try FocusedElement and walk up to 16 ancestors (catches Chromium/Electron Document nodes)
            AutomationElement focus = AutomationElement.FocusedElement;
            if (focus != null)
            {
                TryElementAndAncestors(focus, walker, root, 16, update.MaxArea, rects);
                if (rects.Count == 0)
                    TryDescendants(focus, walker, update.MaxArea, rects);

                // 1.5 Fast-path for single-line inputs (Chrome/Edge address bar, search bars, Explorer path bar)
                // where TextPattern.GetBoundingRectangles() returns empty and scanning the whole page would time out.
                if (rects.Count == 0)
                    TrySingleLineInputBounds(focus, update.MaxArea, rects);
            }

            // 2. Try AutomationElement at the drag release point (works even when focus is elsewhere)
            if (rects.Count == 0 && update.HasDragEnd)
            {
                AutomationElement atDrag = AutomationElement.FromPoint(update.DragEnd);
                if (atDrag != null)
                    TryElementAndAncestors(atDrag, walker, root, 16, update.MaxArea, rects);
            }

            // 3. Try AutomationElement at the current cursor position (skip if same point as DragEnd)
            bool cursorNearDragEnd = update.HasDragEnd
                && Math.Abs(update.Cursor.X - update.DragEnd.X) <= 8
                && Math.Abs(update.Cursor.Y - update.DragEnd.Y) <= 8;
            if (rects.Count == 0 && !cursorNearDragEnd)
            {
                AutomationElement atCursor = AutomationElement.FromPoint(new Point(update.Cursor.X, update.Cursor.Y));
                if (atCursor != null)
                {
                    TryElementAndAncestors(atCursor, walker, root, 14, update.MaxArea, rects);
                    if (rects.Count == 0)
                        TrySingleLineInputBounds(atCursor, update.MaxArea, rects);
                }
            }

            // 4. Search ALL TextPattern providers in the foreground window (FindFirst stops at empty inputs!)
            if (rects.Count == 0)
            {
                AutomationElement fgElem = AutomationElement.FromHandle(update.Foreground);
                if (fgElem != null)
                {
                    TryTextSelection(fgElem, update.MaxArea, rects);
                    if (rects.Count == 0)
                    {
                        AutomationElementCollection providers = fgElem.FindAll(
                            TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true));
                        if (providers != null)
                        {
                            int checkedCount = 0;
                            foreach (AutomationElement provider in providers)
                            {
                                TryTextSelection(provider, update.MaxArea, rects);
                                if (rects.Count > 0 || ++checkedCount >= 18)
                                    break;
                            }
                        }
                    }
                }
            }
        }
        catch (ElementNotAvailableException) { rects.Clear(); }
        catch (COMException) { rects.Clear(); }
        catch (InvalidOperationException) { rects.Clear(); }
        catch (UnauthorizedAccessException) { rects.Clear(); }
        catch (NotSupportedException) { rects.Clear(); }
        catch (ArgumentException) { rects.Clear(); }

        if (GetForegroundWindow() != update.Foreground)
            rects.Clear();
        return rects;
    }

    private static void TrySingleLineInputBounds(AutomationElement element, double maxArea, List<Rect> rects)
    {
        try
        {
            TreeWalker walker = TreeWalker.RawViewWalker;
            AutomationElement current = element;
            for (int depth = 0; current != null && depth <= 2; depth++)
            {
                ControlType ct = current.Current.ControlType;
                if (ct == ControlType.Edit || ct == ControlType.ComboBox)
                {
                    Rect bounds = current.Current.BoundingRectangle;
                    if (IsUsable(bounds, maxArea)
                        && bounds.Height >= 14.0 && bounds.Height <= 84.0
                        && bounds.Width >= 36.0 && bounds.Width <= 2600.0)
                    {
                        rects.Add(bounds);
                        return;
                    }
                }
                current = walker.GetParent(current);
            }
        }
        catch { }
    }

    private static void TryElementAndAncestors(
        AutomationElement start,
        TreeWalker walker,
        AutomationElement root,
        int maxDepth,
        double maxArea,
        List<Rect> rects)
    {
        AutomationElement current = start;
        for (int depth = 0; rects.Count == 0 && current != null && depth <= maxDepth; depth++)
        {
            if (root != null && Automation.Compare(current, root))
                break;
            TryTextSelection(current, maxArea, rects);
            if (rects.Count > 0)
                return;
            current = walker.GetParent(current);
        }
    }

    private static void TryDescendants(AutomationElement focus, TreeWalker walker, double maxArea, List<Rect> rects)
    {
        const int visitLimit = 32;
        var children = new List<AutomationElement>();
        for (AutomationElement child = walker.GetFirstChild(focus); child != null;
            child = walker.GetNextSibling(child))
        {
            TryTextSelection(child, maxArea, rects);
            if (rects.Count > 0)
                return;
            children.Add(child);
            if (children.Count >= visitLimit / 2)
                break;
        }

        int visited = children.Count;
        foreach (AutomationElement child in children)
        {
            for (AutomationElement grandchild = walker.GetFirstChild(child); grandchild != null;
                grandchild = walker.GetNextSibling(grandchild))
            {
                TryTextSelection(grandchild, maxArea, rects);
                if (rects.Count > 0 || ++visited >= visitLimit)
                    return;
            }
        }
    }

    private static void TryTextSelection(AutomationElement element, double maxArea, List<Rect> rects)
    {
        object supported;
        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out supported))
            return;

        var pattern = supported as TextPattern;
        if (pattern == null)
            return;

        TextPatternRange[] selections = pattern.GetSelection();
        if (selections == null)
            return;

        foreach (TextPatternRange selection in selections)
        {
            if (selection == null)
                continue;
            Rect[] bounds = selection.GetBoundingRectangles();
            if (bounds == null)
                continue;
            foreach (Rect rect in bounds)
            {
                if (IsUsable(rect, maxArea))
                    MergeLineRect(rects, rect, maxArea);
            }
        }
    }

    private static void MergeLineRect(List<Rect> rects, Rect rect, double maxArea)
    {
        int insertion = rects.Count;
        for (int index = 0; index < rects.Count;)
        {
            Rect current = rects[index];
            double tolerance = Math.Max(2, Math.Min(current.Height, rect.Height) * 0.2);
            if (Math.Abs(current.Top - rect.Top) <= tolerance && Math.Abs(current.Bottom - rect.Bottom) <= tolerance
                && current.Right + 2 >= rect.Left && rect.Right + 2 >= current.Left)
            {
                Rect merged = Rect.Union(rect, current);
                if (IsUsable(merged, maxArea))
                {
                    rect = merged;
                    insertion = Math.Min(insertion, index);
                    rects.RemoveAt(index);
                    index = 0;
                    continue;
                }
            }
            index++;
        }
        if (rects.Count < RectLimit)
            rects.Insert(insertion, rect);
    }

    private static bool IsUsable(Rect rect, double maxArea)
    {
        return !rect.IsEmpty && rect.Width > 0 && rect.Height > 0
            && IsFinite(rect.Left) && IsFinite(rect.Top) && IsFinite(rect.Right) && IsFinite(rect.Bottom)
            && rect.Width * rect.Height <= maxArea;
    }

    private static bool IsFinite(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static Rect GetCaret(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero)
            return Rect.Empty;
        uint thread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.CaretWindow == IntPtr.Zero)
            return Rect.Empty;

        WinRect caret = info.Caret;
        var start = new PixelPoint { X = caret.Left, Y = caret.Top };
        var end = new PixelPoint { X = caret.Right, Y = caret.Bottom };
        IntPtr previousContext = IntPtr.Zero;
        try
        {
            IntPtr context = GetWindowDpiAwarenessContext(info.CaretWindow);
            if (context != IntPtr.Zero)
                previousContext = SetThreadDpiAwarenessContext(context);
        }
        catch (EntryPointNotFoundException) { }

        try
        {
            if (!ClientToScreen(info.CaretWindow, ref start) || !ClientToScreen(info.CaretWindow, ref end))
                return Rect.Empty;
        }
        finally
        {
            if (previousContext != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previousContext);
        }

        if (previousContext != IntPtr.Zero
            && (!LogicalToPhysicalPointForPerMonitorDPI(info.CaretWindow, ref start)
                || !LogicalToPhysicalPointForPerMonitorDPI(info.CaretWindow, ref end)))
            return Rect.Empty;

        return end.Y > start.Y && end.X >= start.X
            ? new Rect(start.X, start.Y, Math.Max(1.0, (double)end.X - start.X), (double)end.Y - start.Y)
            : Rect.Empty;
    }

    private static void EnableDpiAwareness()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                return;
        }
        catch (EntryPointNotFoundException) { }

        try
        {
            if (SetProcessDpiAwareness(2) == 0)
                return;
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }

        SetProcessDPIAware();
    }

    private sealed class ClipboardUpdate
    {
        public uint Sequence;
        public long ClockTime;
        public long ShortcutTime;
        public long Timestamp;
        public long DismissGen;
        public IntPtr Foreground;
        public PixelPoint Cursor;
        public Point DragEnd;
        public bool HasDragEnd;
        public double MaxArea;
        public Rect Drag;
        public Rect Caret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public PixelPoint Point;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr ActiveWindow;
        public IntPtr FocusWindow;
        public IntPtr CaptureWindow;
        public IntPtr MenuOwner;
        public IntPtr MoveSizeWindow;
        public IntPtr CaretWindow;
        public WinRect Caret;
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr data);
    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr data);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int kind, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool GetPhysicalCursorPos(out PixelPoint point);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PixelPoint point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref PixelPoint point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")]
    private static extern bool LogicalToPhysicalPointForPerMonitorDPI(IntPtr window, ref PixelPoint point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostThreadMessage(uint thread, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int awareness);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
}
