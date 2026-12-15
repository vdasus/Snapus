using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Snapus.Tests;

/// <summary>Overlay input handling on a hidden window; needs a desktop session (Windows only).</summary>
public sealed unsafe partial class OverlayTests
{
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKeyboardState(byte* keys);

    /// <summary>Runs <paramref name="body"/> with an overlay over a 200x200 grey capture, on an STA thread as the app does.</summary>
    private static void WithOverlay(Action<Gfx, Overlay> body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).ThrowOnFailure();
                using var gfx = new Gfx();
                var hwnd = PInvoke.CreateWindowEx(0, "STATIC", "SnapusTest", WINDOW_STYLE.WS_POPUP, 0, 0, 200, 200, HWND.Null, null, null, null);
                hwnd.IsNull.Should().BeFalse();
                var px = new byte[200 * 200 * 4];
                px.AsSpan().Fill(0x80);
                using var overlay = new Overlay(gfx, hwnd, new Capture(0, 0, 200, 200, px));
                try
                {
                    body(gfx, overlay);
                }
                finally
                {
                    PInvoke.DestroyWindow(hwnd);
                }
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            ExceptionDispatchInfo.Throw(error);
    }

    private static void SelectArea(Gfx gfx, Overlay o, Settings s)
    {
        o.MouseDown(s, 10, 10);
        o.MouseMove(150, 150);
        o.MouseUp(gfx);
    }

    private static void SetCtrl(bool down)
    {
        var keys = stackalloc byte[256];
        keys[(int)VIRTUAL_KEY.VK_CONTROL] = down ? (byte)0x80 : (byte)0;
        SetKeyboardState(keys).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "Security")]
    [Trait("Area", "Overlay")]
    public void Key_DuringPixelateDrag_DoesNotExportTheUnfinishedArea()
    {
        WithOverlay((gfx, o) =>
        {
            var s = new Settings();
            SelectArea(gfx, o, s);
            o.Key(VIRTUAL_KEY.VK_P, s);
            o.MouseDown(s, 20, 20);
            o.MouseMove(100, 100);

            o.Key(VIRTUAL_KEY.VK_RETURN, s).Should().Be(After.Nothing, "copying now would export a grey veil instead of pixels");
            o.Key((VIRTUAL_KEY)'N', s).Should().Be(After.Nothing);
            o.MouseUp(gfx);

            o.Ops.Should().ContainSingle().Which.Should().BeOfType<PatchOp>();
        });
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "DataIntegrity")]
    [Trait("Area", "Overlay")]
    public void CtrlZ_DuringDrag_KeepsTheShapeAndDoesNotThrow()
    {
        WithOverlay((gfx, o) =>
        {
            var s = new Settings();
            SelectArea(gfx, o, s);
            o.MouseDown(s, 20, 20);
            SetCtrl(true);
            try
            {
                o.Key((VIRTUAL_KEY)'Z', s).Should().Be(After.Nothing);
            }
            finally
            {
                SetCtrl(false);
            }

            o.MouseMove(80, 90);
            o.MouseUp(gfx);

            o.Ops.Should().ContainSingle().Which.Should().BeOfType<RectOp>().Which.B.Should().Be(new Pt(80, 90));
        });
    }
}
