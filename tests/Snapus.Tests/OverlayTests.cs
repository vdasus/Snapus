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

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hwnd, uint msg, nint wp, nint lp);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessage(MSG* msg, nint hwnd, uint min, uint max, uint remove);

    static OverlayTests()
    {
        Program.RegisterClass(Program.MAIN_CLASS, &Program.MainProc);
        Program.RegisterClass(Program.OVERLAY_CLASS, &Program.OverlayProc);
    }

    /// <summary>Runs <paramref name="body"/> with an overlay over a 200x200 grey capture, on an STA thread as the app does.</summary>
    private static void WithOverlay(Action<Gfx, Overlay> body, string windowClass = "STATIC")
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).ThrowOnFailure();
                using var gfx = new Gfx();
                var hwnd = PInvoke.CreateWindowEx(0, windowClass, "SnapusTest", WINDOW_STYLE.WS_POPUP, 0, 0, 200, 200, HWND.Null, null, null, null);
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

    /// <summary>As <see cref="WithOverlay"/>, with the overlay driven by window messages through the app's own window procedure.</summary>
    private static void WithAppOverlay(Action<Gfx, Overlay> body) => WithOverlay((gfx, o) =>
    {
        (Program.gfx, Program.overlay) = (gfx, o);
        try
        {
            body(gfx, o);
        }
        finally
        {
            (Program.gfx, Program.overlay) = (null!, null);
        }
    }, Program.OVERLAY_CLASS);

    private static void Send(Overlay o, uint msg, nint wp = 0, int x = 0, int y = 0) => SendMessage((nint)o.Hwnd.Value, msg, wp, (y << 16) | x);

    private static void SelectArea(Gfx gfx, Overlay o, Settings s)
    {
        o.MouseDown(s, 10, 10);
        o.MouseMove(150, 150);
        o.MouseUp(gfx);
    }

    private static void SetCtrl(bool down, bool alt = false)
    {
        var keys = stackalloc byte[256];
        keys[(int)VIRTUAL_KEY.VK_CONTROL] = down ? (byte)0x80 : (byte)0;
        keys[(int)VIRTUAL_KEY.VK_MENU] = alt ? (byte)0x80 : (byte)0;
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

    [Theory]
    [Trait("Category", "Integration")]
    [Trait("Category", "DataIntegrity")]
    [Trait("Area", "Overlay")]
    [InlineData('C')]
    [InlineData('S')]
    [InlineData('Z')]
    public void AltGrLetter_WhileTyping_IsTextNotAShortcut(char key)
    {
        // Windows reports AltGr as Ctrl+Alt; on a Polish keyboard AltGr+C, S and Z type letters.
        WithOverlay((gfx, o) =>
        {
            var s = new Settings();
            SelectArea(gfx, o, s);
            o.Key((VIRTUAL_KEY)'T', s);
            o.MouseDown(s, 20, 20);
            o.Char('a');
            SetCtrl(true, alt: true);
            try
            {
                o.Key((VIRTUAL_KEY)key, s).Should().Be(After.Nothing);
            }
            finally
            {
                SetCtrl(false);
            }

            o.Char('b');

            o.Ops.Should().ContainSingle().Which.Should().BeOfType<TextOp>().Which.Text.Should().Be("ab");
        });
    }

    [Theory]
    [Trait("Category", "Integration")]
    [Trait("Category", "Security")]
    [Trait("Area", "Overlay")]
    [InlineData(PInvoke.WM_MOUSEMOVE, 0)]
    [InlineData(PInvoke.WM_LBUTTONDOWN, 1)]
    public void LostButtonUp_PixelatesTheDraggedArea(uint nextMessage, int buttons)
    {
        // Win+L or Ctrl+Alt+Del during the drag: the button-up goes elsewhere.
        WithAppOverlay((gfx, o) =>
        {
            var s = new Settings();
            SelectArea(gfx, o, s);
            o.Key(VIRTUAL_KEY.VK_P, s);
            Send(o, PInvoke.WM_LBUTTONDOWN, 1, 20, 20);
            Send(o, PInvoke.WM_MOUSEMOVE, 1, 100, 60);

            Send(o, nextMessage, buttons, 30, 30);

            o.Ops[0].Should().BeOfType<PatchOp>("a drag left open is exported as a see-through veil")
                .Which.Area.Should().Be(new Rc(20, 20, 100, 60));
        });
    }

    [Theory]
    [Trait("Category", "Integration")]
    [Trait("Area", "Overlay")]
    [InlineData(0x8899000C, true)]
    [InlineData(0u, false)]
    public void RecoverTarget_ReplacesTheTargetOnlyAfterDeviceLoss(uint endDraw, bool replaced)
    {
        WithOverlay((gfx, o) =>
        {
            o.RecoverTarget(gfx, new HRESULT(unchecked((int)endDraw))).Should().Be(replaced);

            o.Invoking(x => x.Paint(gfx, new Settings())).Should().NotThrow();
        });
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Area", "Overlay")]
    public void WmClose_OnTheOverlay_LetsTheNextCaptureStart()
    {
        // Alt+F4 arrives as WM_CLOSE.
        WithAppOverlay((_, o) =>
        {
            Send(o, PInvoke.WM_CLOSE);

            Program.overlay.Should().BeNull("StartCapture does nothing while an overlay is set");
        });
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Area", "Tray")]
    public void WmClose_OnTheMainWindow_EndsTheMessageLoop()
    {
        WithOverlay((_, o) =>
        {
            Send(o, PInvoke.WM_CLOSE);

            MSG msg;
            PeekMessage(&msg, 0, PInvoke.WM_QUIT, PInvoke.WM_QUIT, 1).Should().BeTrue("without a window the process would only block new starts");
        }, Program.MAIN_CLASS);
    }
}
