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

    /// <summary>Runs <paramref name="body"/> with an overlay over a grey capture, on an STA thread as the app does.</summary>
    private static void WithOverlay(Action<Gfx, Overlay> body, string windowClass = "STATIC", int w = 200, int h = 200)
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
                var px = new byte[w * h * 4];
                px.AsSpan().Fill(0x80);
                using var overlay = new Overlay(gfx, hwnd, new Capture(0, 0, w, h, px));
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

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Toolbar")]
    [InlineData(false, 602, 64)]
    [InlineData(true, 576, 72)]
    public void ToolbarButtons_KeepTheBarCompactAndCloseAwayFromAppend(bool icons, int width, int height)
    {
        var buttons = Overlay.ToolbarButtons(icons);

        var corner = buttons[^1];
        corner.Btn.Kind.Should().Be(Overlay.BtnKind.Copy);
        (corner.Rect.R + 4, corner.Rect.B + 3).Should().Be((width, height));
        var append = buttons.Single(b => b.Btn.Kind == Overlay.BtnKind.Append).Rect;
        append.H.Should().Be(corner.Rect.H, "Append spans both rows");
        var close = buttons.Single(b => b.Btn.Kind == Overlay.BtnKind.Close).Rect;
        (append.L - close.R).Should().BeGreaterThan(40, "a miss on Append must not drop the pieces");
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Toolbar")]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Hit_LeavesNoGapBetweenNeighbours(float scale)
    {
        var buttons = Overlay.ToolbarButtons(false);
        var (append, save) = (buttons[^3].Rect, buttons[^2].Rect);
        // A negative origin: a monitor left of the primary one.
        var (ox, oy) = (-700, 40);
        var y = oy + (int)(append.T * scale) + 5;

        var kinds = Enumerable.Range((int)(append.L * scale) + 1, (int)((save.R - append.L) * scale) - 2)
            .Select(x => Overlay.Hit(buttons, (ox, oy), scale, ox + x, y)?.Btn.Kind).ToList();

        kinds.Distinct().Should().Equal(Overlay.BtnKind.Append, Overlay.BtnKind.Save);
        Overlay.Hit(buttons, (ox, oy), scale, ox - 5, y).Should().BeNull();
    }

    [Theory]
    [Trait("Category", "Integration")]
    [Trait("Area", "Toolbar")]
    [InlineData(false)]
    [InlineData(true)]
    public void Paint_PlacesTheToolbarOnTheScreen(bool icons)
    {
        WithOverlay((gfx, o) =>
        {
            var s = new Settings { ToolbarIcons = icons };
            SelectArea(gfx, o, s);

            o.Paint(gfx, s);
            var hits = Enumerable.Range(0, 200).Count(x => Enumerable.Range(0, 200).Any(y => o.OverToolbar(x, y)));

            hits.Should().BeGreaterThan(0);
        });
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Area", "Toolbar")]
    public void MouseDown_OnAnEmptySpotOfTheToolbar_DoesNotDrawUnderIt()
    {
        // The whole primary monitor is selected: no room above or below, the toolbar goes inside.
        var (w, h) = (PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN), PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN));
        WithOverlay((gfx, o) =>
        {
            var s = new Settings();
            o.MouseDown(s, 0, 0);
            o.MouseMove(w, h);
            o.MouseUp(gfx);
            o.Paint(gfx, s);
            var top = Enumerable.Range(0, h).First(y => o.OverToolbar(0, y));

            o.MouseDown(s, 0, top);

            o.Ops.Should().BeEmpty("the bar's corner has no button and must not start a shape");
            o.MouseDown(s, 20, 20);
            o.Ops.Should().ContainSingle("a click beside the toolbar still draws");
        }, w: w, h: h);
    }
}
