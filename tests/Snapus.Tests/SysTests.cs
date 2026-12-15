using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Snapus.Tests;

public sealed unsafe class SysTests
{
    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "DataIntegrity")]
    [Trait("Area", "Clipboard")]
    public void SetClipboard_WhenAnotherThreadHoldsIt_ReturnsFalse()
    {
        using var opened = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            // Opened with NULL, the clipboard does not block other threads of this process; a window does.
            var hwnd = PInvoke.CreateWindowEx(0, "STATIC", "SnapusClipboardHolder", WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, HWND.Null, null, null, null);
            if (PInvoke.OpenClipboard(hwnd))
            {
                opened.Set();
                release.Wait(TestContext.Current.CancellationToken);
                PInvoke.CloseClipboard();
            }
            else
                opened.Set();
            PInvoke.DestroyWindow(hwnd);
        });
        holder.Start();
        opened.Wait(TestContext.Current.CancellationToken);
        try
        {
            Sys.SetClipboard(HWND.Null, 1, 1, new byte[4], [1]).Should().BeFalse("the caller must not close the editor on a failed copy");
        }
        finally
        {
            release.Set();
            holder.Join();
        }
    }
}
