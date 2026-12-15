using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.System.Memory;
using Windows.Win32.UI.Controls.Dialogs;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Snapus;

/// <summary>Win32 services: clipboard, file and colour dialogs, autostart, tray icon.</summary>
internal static unsafe class Sys
{
    public const uint WM_APP_TRAY = PInvoke.WM_APP + 1;
    private const uint CF_DIB = 8;
    private const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly Guid CLSID_FILE_SAVE_DIALOG = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");

    private static HANDLE GlobalFrom(ReadOnlySpan<byte> bytes)
    {
        var h = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (h.Value == null)
            throw new OutOfMemoryException();
        bytes.CopyTo(new Span<byte>(PInvoke.GlobalLock(h), bytes.Length));
        PInvoke.GlobalUnlock(h);
        return new HANDLE((nint)h.Value);
    }

    /// <summary>Put the image on the clipboard as CF_DIB (bottom-up 32-bit) and as "PNG"; false when the clipboard stays busy or refuses the data.</summary>
    public static bool SetClipboard(HWND owner, int w, int h, byte[] bgra, byte[] png)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = w,
            biHeight = h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0u, // BI_RGB
            biSizeImage = (uint)(w * h * 4),
        };
        var dib = new byte[sizeof(BITMAPINFOHEADER) + bgra.Length];
        MemoryMarshal.Write(dib, in header);
        var stride = w * 4;
        for (var y = 0; y < h; y++)
            bgra.AsSpan((h - 1 - y) * stride, stride).CopyTo(dib.AsSpan(sizeof(BITMAPINFOHEADER) + y * stride));

        // The clipboard may be held by another process for a moment.
        var opened = false;
        for (var i = 0; i < 10 && !(opened = PInvoke.OpenClipboard(owner)); i++)
            Thread.Sleep(30);
        if (!opened)
            return false;
        try
        {
            // The clipboard owns the memory only when SetClipboardData succeeds.
            static bool Put(uint format, HANDLE data)
            {
                if (!PInvoke.SetClipboardData(format, data).IsNull)
                    return true;
                PInvoke.GlobalFree(new HGLOBAL((void*)data.Value));
                return false;
            }
            return PInvoke.EmptyClipboard() && Put(CF_DIB, GlobalFrom(dib)) && Put(PInvoke.RegisterClipboardFormat("PNG"), GlobalFrom(png));
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    /// <summary>Standard Save dialog; null when cancelled.</summary>
    public static string? SaveDialog(HWND owner, string folder, string name)
    {
        IFileSaveDialog* dlg = null;
        IShellItem* item = null;
        try
        {
            var clsid = CLSID_FILE_SAVE_DIALOG;
            var iid = IFileSaveDialog.IID_Guid;
            void* p;
            if (PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, &p).Failed)
                return null;
            dlg = (IFileSaveDialog*)p;
            fixed (char* n = "PNG image")
            fixed (char* s = "*.png")
            {
                var spec = new COMDLG_FILTERSPEC { pszName = n, pszSpec = s };
                dlg->SetFileTypes(1, &spec);
            }
            // Without it a phone or other shell folder can be picked, and SIGDN_FILESYSPATH then fails.
            FILEOPENDIALOGOPTIONS opts;
            dlg->GetOptions(&opts);
            dlg->SetOptions(opts | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM);
            dlg->SetDefaultExtension("png");
            dlg->SetFileName(name);
            if (folder.Length > 0)
            {
                var iidItem = IShellItem.IID_Guid;
                fixed (char* f = folder)
                {
                    if (PInvoke.SHCreateItemFromParsingName(f, null, &iidItem, &p).Succeeded)
                    {
                        dlg->SetFolder((IShellItem*)p);
                        Gfx.Release(p);
                    }
                }
            }
            try
            {
                dlg->Show(owner);
            }
            catch (COMException)
            {
                return null; // cancelled
            }
            dlg->GetResult(&item);
            PWSTR path;
            item->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &path);
            var result = path.ToString();
            PInvoke.CoTaskMemFree(path.Value);
            return result;
        }
        finally
        {
            Gfx.Release(item);
            Gfx.Release(dlg);
        }
    }

    private static uint Swap(uint c) => ((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF);

    /// <summary>System colour dialog; updates the 16 custom colours; null when cancelled.</summary>
    public static uint? ChooseColor(HWND owner, uint initial, uint[] custom)
    {
        var cust = stackalloc COLORREF[16];
        for (var i = 0; i < 16; i++)
            cust[i] = new COLORREF(Swap(custom[i]));
        var cc = new CHOOSECOLORW
        {
            lStructSize = (uint)sizeof(CHOOSECOLORW),
            hwndOwner = owner,
            rgbResult = new COLORREF(Swap(initial)),
            lpCustColors = cust,
            Flags = CHOOSECOLOR_FLAGS.CC_RGBINIT | CHOOSECOLOR_FLAGS.CC_FULLOPEN,
        };
        bool ok = PInvoke.ChooseColor(&cc);
        for (var i = 0; i < 16; i++)
            custom[i] = Swap(cust[i].Value);
        return ok ? Swap(cc.rgbResult.Value) : null;
    }

    /// <summary>Windows 11 "Use the Print screen key to open screen capture"; an absent value means on (off on Windows 10).</summary>
    public static bool SnippingToolOwnsPrintScreen()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
        return key?.GetValue("PrintScreenKeyForSnippingEnabled") is int v ? v != 0 : Environment.OSVersion.Version.Build >= 22000;
    }

    public static bool AutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RUN_KEY);
        return key?.GetValue("Snapus") is not null;
    }

    public static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RUN_KEY, writable: true);
        if (key is null)
            return;
        if (on)
            key.SetValue("Snapus", $"\"{Environment.ProcessPath}\"");
        else
            key.DeleteValue("Snapus", throwOnMissingValue: false);
    }

    public static void OpenFile(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    private static void CopyWide(Span<char> dst, string s)
    {
        dst.Clear();
        s.AsSpan(0, Math.Min(s.Length, dst.Length - 1)).CopyTo(dst);
    }

    private static NOTIFYICONDATAW TrayData(HWND hwnd) => new() { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = hwnd, uID = 1 };

    /// <summary>Adds the tray icon, or with <paramref name="add"/> false refreshes its tooltip.</summary>
    public static void TrayAdd(HWND hwnd, bool add = true)
    {
        var d = TrayData(hwnd);
        d.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
        d.uCallbackMessage = WM_APP_TRAY;
        d.hIcon = TrayIcon();
        var pending = Program.Pending > 0 ? $"\n{Program.Pending} appended, capture the next piece" : "";
        CopyWide(d.szTip.AsSpan(), $"Snapus {Program.VERSION}\n{Program.HotkeyStatus}{pending}");
        PInvoke.Shell_NotifyIcon(add ? NOTIFY_ICON_MESSAGE.NIM_ADD : NOTIFY_ICON_MESSAGE.NIM_MODIFY, &d);
    }

    /// <summary>The exe's own icon at the small-icon size; the SDK stores ApplicationIcon as group 32512.</summary>
    private static HICON TrayIcon()
    {
        const int APP_ICON_ID = 32512;
        var h = PInvoke.LoadImage((HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null).Value, (PCWSTR)(char*)APP_ICON_ID, GDI_IMAGE_TYPE.IMAGE_ICON,
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSMICON), IMAGE_FLAGS.LR_DEFAULTCOLOR);
        return h.IsNull ? PInvoke.LoadIcon(HINSTANCE.Null, PInvoke.IDI_APPLICATION) : (HICON)h.Value;
    }

    public static void TrayRemove(HWND hwnd)
    {
        var d = TrayData(hwnd);
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &d);
    }

    public static void TrayBalloon(HWND hwnd, string title, string text)
    {
        var d = TrayData(hwnd);
        d.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_INFO;
        d.dwInfoFlags = NOTIFY_ICON_INFOTIP_FLAGS.NIIF_WARNING;
        CopyWide(d.szInfoTitle.AsSpan(), title);
        CopyWide(d.szInfo.AsSpan(), text);
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &d);
    }
}
