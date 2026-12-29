using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Optionus;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Snapus;

internal static unsafe class Program
{
    /// <summary>Release builds get the version from CI (next SemVer from the commits); local builds are marked -dev.</summary>
    public const string VERSION = BuildInfo.VERSION;

    internal const string MAIN_CLASS = "SnapusMain";
    internal const string OVERLAY_CLASS = "SnapusOverlay";
    private const uint WM_APP_CAPTURE = PInvoke.WM_APP + 2;
    private const int HOTKEY_ID = 1;
    private const uint CMD_CAPTURE = 1;
    private const uint CMD_SETTINGS = 2;
    private const uint CMD_AUTOSTART = 3;
    private const uint CMD_EXIT = 4;

    internal static Gfx gfx = null!;
    private static HWND main;
    private static string? ini;
    private static Settings settings = new();
    private static Settings saved = new();
    private static string? registeredHotkey;
    /// <summary>Shown in the tray tooltip and menu, so a failed hotkey is visible even when notifications are off.</summary>
    public static string HotkeyStatus { get; private set; } = "";
    internal static Overlay? overlay;
    /// <summary>Pieces kept by Append, top to bottom; the next capture goes below them.</summary>
    private static readonly List<(int W, int H, byte[] Px)> pieces = [];
    public static int Pending => pieces.Count;
    private static DateTime piecesSince;
    private static uint taskbarCreated;

    private static string? IniPath()
    {
        var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Settings.ChoosePath(dir, appData.Length == 0 ? null : appData, File.Exists, p =>
        {
            try
            {
                using var _ = new FileStream(p, FileMode.Append);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
    }

    private static void LoadSettings()
    {
        try
        {
            settings = Settings.Parse(ini is null || !File.Exists(ini) ? "" : File.ReadAllText(ini));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Locked or unreadable for a moment: keep the last settings rather than defaults.
            return;
        }
        saved = Copy(settings);
    }

    private static Settings Copy(Settings s) => s with { CustomColors = (uint[])s.CustomColors.Clone() };

    private static void SaveSettings()
    {
        // Unchanged settings are not written: edits made to the file since the last load stay.
        // An empty file (left by the writability probe in IniPath) still gets the defaults.
        if (ini is null || (settings.Equals(saved) && new FileInfo(ini) is { Exists: true, Length: > 0 }))
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
            File.WriteAllText(ini, settings.MergeInto(File.Exists(ini) ? File.ReadAllText(ini) : "", saved));
            saved = Copy(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience; capturing must go on.
        }
    }

    private static void RegisterHotkey()
    {
        if (registeredHotkey == settings.Hotkey)
            return;
        PInvoke.UnregisterHotKey(main, HOTKEY_ID);
        registeredHotkey = settings.Hotkey;
        var (mods, vk) = Settings.ParseHotkey(settings.Hotkey) ?? (0u, 0x2Cu);
        // Snipping Tool takes PrintScreen with a keyboard hook, so RegisterHotKey still succeeds.
        var registered = PInvoke.RegisterHotKey(main, HOTKEY_ID, (HOT_KEY_MODIFIERS)mods | HOT_KEY_MODIFIERS.MOD_NOREPEAT, vk);
        var error = registered ? 0 : Marshal.GetLastPInvokeError();
        var snipping = vk == 0x2C && Sys.SnippingToolOwnsPrintScreen();
        HotkeyStatus = registered && !snipping ? $"Hotkey: {settings.Hotkey}"
            : snipping ? $"Hotkey {settings.Hotkey} not available: Snipping Tool"
            : $"Hotkey {settings.Hotkey} not available (error {error})";
        Sys.TrayAdd(main, add: false);
        if (registered && !snipping)
            return;
        var tip = vk == 0x2C
            ? "PrintScreen is taken, usually by Snipping Tool. Turn off Settings > Accessibility > Keyboard > \"Use the Print screen key to open screen capture\", or set another Hotkey in Snapus.ini."
            : "Another program uses this key. Set another Hotkey in Snapus.ini.";
        Sys.TrayBalloon(main, $"Snapus: hotkey {settings.Hotkey} is not available", tip);
    }

    private static void StartCapture()
    {
        if (overlay is not null)
            return;
        LoadSettings();
        RegisterHotkey();
        var cap = Gfx.CaptureScreen();
        var hwnd = PInvoke.CreateWindowEx(WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, OVERLAY_CLASS, "Snapus",
            WINDOW_STYLE.WS_POPUP, cap.X0, cap.Y0, cap.W, cap.H, HWND.Null, null, null, null);
        if (hwnd.IsNull)
            throw new InvalidOperationException("Could not create the overlay window.");
        try
        {
            // Waiting pieces may be forgotten ones: ask before anything joins them.
            overlay = new Overlay(gfx, hwnd, cap)
            {
                Pending = pieces.Count,
                Waiting = pieces.Count == 0 ? null : $"{pieces.Count} appended piece(s) waiting since {piecesSince:HH:mm}",
            };
        }
        catch
        {
            PInvoke.DestroyWindow(hwnd);
            throw;
        }
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOW);
        PInvoke.SetForegroundWindow(hwnd);
        PInvoke.SetFocus(hwnd);
    }

    private static (int W, int H, byte[] Px, byte[] Png)? FinalImage()
    {
        if (overlay is null)
            return null;
        overlay.CommitText();
        if (overlay.Compose(gfx) is not { } piece)
            return null;
        var (w, h, px) = Geom.Stack([.. pieces, piece], settings.BorderOn ? (int)settings.BorderWidth : 0, settings.Color, settings.AppendFill);
        return (w, h, px, gfx.EncodePng(w, h, px));
    }

    /// <summary>Closes the overlay; without <paramref name="keepPieces"/> the appended pieces are dropped too.</summary>
    private static void CloseOverlay(bool keepPieces = false)
    {
        SaveSettings();
        if (!keepPieces && pieces.Count > 0)
        {
            pieces.Clear();
            Sys.TrayAdd(main, add: false);
        }
        if (overlay is null)
            return;
        var o = overlay;
        overlay = null;
        o.Dispose();
        PInvoke.DestroyWindow(o.Hwnd);
        // Hand the screen copy (16 MB+, large object heap) back now instead of at the next collection.
        GC.Collect();
    }

    private static void RunAfter(After after)
    {
        switch (after)
        {
            case After.Close:
                CloseOverlay();
                break;
            case After.Copy when FinalImage() is var (w, h, px, png):
                if (!Sys.SetClipboard(main, w, h, px, png))
                {
                    // Keep the overlay: closing would lose the edited image.
                    PInvoke.MessageBox(overlay!.Hwnd, "The clipboard is busy. Try again.", "Snapus", MESSAGEBOX_STYLE.MB_ICONWARNING);
                    return;
                }
                CloseOverlay();
                break;
            case After.Save when FinalImage() is var (w, h, px, png) && overlay is { } o:
                var path = Sys.SaveDialog(o.Hwnd, settings.LastFolder, $"Snapus_{DateTime.Now:yyyy-MM-dd_HHmmss}.png");
                if (path is null)
                    return;
                try
                {
                    File.WriteAllBytes(path, png);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    PInvoke.MessageBox(o.Hwnd, "Could not write the file.", "Snapus", MESSAGEBOX_STYLE.MB_ICONERROR);
                    return;
                }
                settings.LastFolder = Path.GetDirectoryName(path) ?? settings.LastFolder;
                if (!Sys.SetClipboard(main, w, h, px, png))
                    PInvoke.MessageBox(o.Hwnd, "The file is saved, but the clipboard is busy: the image was not copied.", "Snapus", MESSAGEBOX_STYLE.MB_ICONWARNING);
                CloseOverlay();
                break;
            case After.Append when overlay is { } o:
                o.CommitText();
                if (o.Compose(gfx) is not { } piece)
                    return;
                if (pieces.Count == 0)
                    piecesSince = DateTime.Now;
                pieces.Add(piece);
                CloseOverlay(keepPieces: true);
                Sys.TrayAdd(main, add: false);
                break;
            case After.DropPieces when overlay is { } o:
                pieces.Clear();
                Sys.TrayAdd(main, add: false);
                o.Pending = 0;
                o.Waiting = null;
                PInvoke.InvalidateRect(o.Hwnd, (RECT?)null, false);
                break;
            case After.PickColor when overlay is { } o:
                if (Sys.ChooseColor(o.Hwnd, settings.CustomColor, settings.CustomColors) is { } c)
                {
                    settings.CustomColor = c;
                    settings.Color = c;
                }
                PInvoke.InvalidateRect(o.Hwnd, (RECT?)null, false);
                break;
        }
    }

    private static (int X, int Y) Xy(LPARAM l) => ((short)(l.Value & 0xFFFF), (short)((l.Value >> 16) & 0xFFFF));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    internal static LRESULT OverlayProc(HWND hwnd, uint msg, WPARAM wp, LPARAM lp)
    {
        try
        {
            if (overlay is not { } o || o.Hwnd != hwnd)
                return PInvoke.DefWindowProc(hwnd, msg, wp, lp);
            switch (msg)
            {
                case PInvoke.WM_PAINT:
                    // Validate first: a repaint requested by Paint must survive.
                    PInvoke.ValidateRect(hwnd, (RECT?)null);
                    o.Paint(gfx, settings);
                    return default;
                case PInvoke.WM_LBUTTONDOWN:
                    {
                        // A drag still open here lost its button-up (Win+L, Ctrl+Alt+Del): finish it first.
                        o.MouseUp(gfx);
                        var (x, y) = Xy(lp);
                        RunAfter(o.MouseDown(settings, x, y));
                        return default;
                    }
                case PInvoke.WM_MOUSEMOVE:
                    {
                        const uint MK_LBUTTON = 1;
                        // As above: end the drag where the button was last down, before the pointer moves on.
                        if ((wp.Value & MK_LBUTTON) == 0)
                            o.MouseUp(gfx);
                        var (x, y) = Xy(lp);
                        o.MouseMove(x, y);
                        return default;
                    }
                case PInvoke.WM_LBUTTONUP:
                    o.MouseUp(gfx);
                    return default;
                case PInvoke.WM_RBUTTONUP:
                    RunAfter(o.RightClick());
                    return default;
                case PInvoke.WM_KEYDOWN:
                    RunAfter(o.Key((VIRTUAL_KEY)wp.Value, settings));
                    return default;
                case PInvoke.WM_CHAR:
                    o.Char((char)wp.Value);
                    return default;
                case PInvoke.WM_SETCURSOR:
                    {
                        PInvoke.GetCursorPos(out var p);
                        PInvoke.GetWindowRect(hwnd, out var r);
                        var id = o.OverToolbar(p.X - r.left, p.Y - r.top) ? PInvoke.IDC_ARROW : PInvoke.IDC_CROSS;
                        PInvoke.SetCursor(PInvoke.LoadCursor(HINSTANCE.Null, id));
                        return new LRESULT(1);
                    }
                case PInvoke.WM_ERASEBKGND:
                    return new LRESULT(1);
                case PInvoke.WM_CLOSE:
                    // Alt+F4: the default destroys the window but leaves the overlay set, which blocks every later capture.
                    RunAfter(After.Close);
                    return default;
            }
            return PInvoke.DefWindowProc(hwnd, msg, wp, lp);
        }
        catch (Exception e)
        {
            Fail(e);
            return default;
        }
    }

    private static void Fail(Exception e)
    {
        CloseOverlay();
        PInvoke.MessageBox(HWND.Null, $"Capture failed: {e.Message}", "Snapus", MESSAGEBOX_STYLE.MB_ICONERROR);
    }

    private static void Append(HMENU menu, MENU_ITEM_FLAGS flags, uint id, string? text)
    {
        fixed (char* p = text)
            PInvoke.AppendMenu(menu, flags, id, p);
    }

    private static void TrayMenu(HWND hwnd)
    {
        var menu = PInvoke.CreatePopupMenu();
        var auto = Sys.AutostartEnabled();
        Append(menu, MENU_ITEM_FLAGS.MF_STRING | MENU_ITEM_FLAGS.MF_GRAYED, 0, $"Snapus {VERSION}");
        Append(menu, MENU_ITEM_FLAGS.MF_STRING | MENU_ITEM_FLAGS.MF_GRAYED, 0, HotkeyStatus);
        Append(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
        Append(menu, MENU_ITEM_FLAGS.MF_STRING, CMD_CAPTURE, "Capture");
        Append(menu, MENU_ITEM_FLAGS.MF_STRING, CMD_SETTINGS, "Open settings");
        Append(menu, MENU_ITEM_FLAGS.MF_STRING | (auto ? MENU_ITEM_FLAGS.MF_CHECKED : MENU_ITEM_FLAGS.MF_UNCHECKED), CMD_AUTOSTART, "Start with Windows");
        Append(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
        Append(menu, MENU_ITEM_FLAGS.MF_STRING, CMD_EXIT, "Exit");
        PInvoke.GetCursorPos(out var p);
        PInvoke.SetForegroundWindow(hwnd);
        var cmd = (uint)PInvoke.TrackPopupMenu(menu, TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON, p.X, p.Y, 0, hwnd, null).Value;
        PInvoke.DestroyMenu(menu);
        switch (cmd)
        {
            case CMD_CAPTURE:
                Capture();
                break;
            case CMD_SETTINGS when ini is not null:
                SaveSettings();
                Sys.OpenFile(ini);
                break;
            case CMD_AUTOSTART:
                Sys.SetAutostart(!auto);
                break;
            case CMD_EXIT:
                Exit(hwnd);
                break;
        }
    }

    private static void Exit(HWND hwnd)
    {
        Sys.TrayRemove(hwnd);
        PInvoke.PostQuitMessage(0);
    }

    private static void Capture()
    {
        try
        {
            StartCapture();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    internal static LRESULT MainProc(HWND hwnd, uint msg, WPARAM wp, LPARAM lp)
    {
        try
        {
            switch (msg)
            {
                case PInvoke.WM_HOTKEY or WM_APP_CAPTURE:
                    Capture();
                    return default;
                case Sys.WM_APP_TRAY:
                    switch ((uint)(lp.Value & 0xFFFF))
                    {
                        case PInvoke.WM_LBUTTONUP:
                            Capture();
                            break;
                        case PInvoke.WM_RBUTTONUP or PInvoke.WM_CONTEXTMENU:
                            TrayMenu(hwnd);
                            break;
                    }
                    return default;
                case PInvoke.WM_CLOSE:
                    Exit(hwnd);
                    return default;
            }
            if (msg == taskbarCreated && msg != 0)
            {
                Sys.TrayAdd(hwnd);
                return default;
            }
            return PInvoke.DefWindowProc(hwnd, msg, wp, lp);
        }
        catch (Exception e)
        {
            Fail(e);
            return default;
        }
    }

    internal static void RegisterClass(string name, delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT> proc)
    {
        fixed (char* n = name)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = proc,
                hInstance = PInvoke.GetModuleHandle((PCWSTR)null),
                lpszClassName = n,
            };
            if (PInvoke.RegisterClassEx(&wc) == 0)
                throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");
        }
    }

    /// <summary>Headless check of capture, every drawing step, Append stacking, border and PNG encoding; writes the PNG to <paramref name="output"/>.</summary>
    private static void SelfTest(string output)
    {
        using var g = new Gfx();
        var cap = Gfx.CaptureScreen();
        var (w, h) = (Math.Min(640, cap.W), Math.Min(360, cap.H));
        var area = new Rc((cap.W - w) / 2, (cap.H - h) / 2, (cap.W - w) / 2 + w, (cap.H - h) / 2 + h);
        Pt P(int x, int y) => new(area.L + x, area.T + y);
        var free = new FreeOp(P(20, 260), 0x8E24AA, 2f);
        for (var i = 1; i < 40; i++)
            free.Pts.Add(P(20 + i * 7, 260 + (i % 2 == 0 ? 0 : 40)));
        var ops = new List<Op>
        {
            new TextOp(P(20, 20), "Card 4111 1111 1111 1111", 0x000000, 36f),
            new RectOp(P(10, 100), 0xE53935, 4f, false) { B = P(200, 180) },
            new RectOp(P(220, 100), 0x1E88E5, 4f, true) { B = P(300, 180) },
            new LineOp(P(320, 120), 0x43A047, 4f, false) { B = P(450, 170) },
            new LineOp(P(320, 300), 0xE53935, 4f, true) { B = P(600, 200) },
            free,
            new TextOp(P(20, 310), "Snapus selftest\nsecond line", 0xFB8C00, 16f),
        };
        var hide = new Rc(area.L + 100, area.T + 10, area.L + 520, area.T + 70);
        ops.Add(g.MakePatch(cap, ops, hide, 12345));
        var top = g.Compose(cap, ops, area, 0, 0);
        var below = g.Compose(cap, [], new Rc(area.L, area.T, area.L + w / 2, area.T + h / 3), 0, 0);
        var (fw, fh, px) = Geom.Stack([top, below], 4, 0xE53935, null);
        File.WriteAllBytes(output, g.EncodePng(fw, fh, px));
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
            PInvoke.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).ThrowOnFailure();

        string? selftest = null;
        var options = new OptionSet { { "selftest=", "write a self-test image to {FILE} and exit", v => selftest = v } };
        try
        {
            options.Parse(args);
        }
        catch (OptionException e)
        {
            PInvoke.MessageBox(HWND.Null, e.Message, "Snapus", MESSAGEBOX_STYLE.MB_ICONERROR);
            return 2;
        }
        if (selftest is not null)
        {
            SelfTest(selftest);
            return 0;
        }

        using var mutex = PInvoke.CreateMutex(null, true, "Local\\Snapus.SingleInstance");
        if ((WIN32_ERROR)Marshal.GetLastPInvokeError() == WIN32_ERROR.ERROR_ALREADY_EXISTS)
        {
            var other = PInvoke.FindWindow(MAIN_CLASS, null);
            if (!other.IsNull)
            {
                PInvoke.AllowSetForegroundWindow(unchecked((uint)-1));
                PInvoke.PostMessage(other, WM_APP_CAPTURE, default, default);
            }
            return 0;
        }

        RegisterClass(MAIN_CLASS, &MainProc);
        RegisterClass(OVERLAY_CLASS, &OverlayProc);
        main = PInvoke.CreateWindowEx(0, MAIN_CLASS, "Snapus", WINDOW_STYLE.WS_OVERLAPPED, 0, 0, 0, 0, HWND.Null, null, null, null);
        gfx = new Gfx();
        ini = IniPath();
        taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
        Sys.TrayAdd(main);
        LoadSettings();
        SaveSettings();
        RegisterHotkey();

        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0))
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }
        SaveSettings();
        Sys.TrayRemove(main);
        gfx.Dispose();
        return 0;
    }
}
