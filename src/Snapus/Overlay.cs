using System.Numerics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Snapus;

/// <summary>What the caller must do after an overlay event.</summary>
internal enum After { Nothing, Close, Copy, Save, PickColor, Append, DropPieces }

/// <summary>The capture overlay: frozen screen, area selection, in-place editing and the toolbar.</summary>
internal sealed unsafe class Overlay : IDisposable
{
    public static readonly uint[] Palette = [0x000000, 0xFFFFFF, 0xE53935, 0xFB8C00, 0xFDD835, 0x43A047, 0x1E88E5, 0x8E24AA];
    private const int ROW_H = 28;
    private const int ICON_ROW_H = 32;
    private const int BANNER_W = 420;

    internal enum BtnKind { Tool, Border, Color, Custom, Pick, Size, Append, Undo, Save, Copy, Close, Keep, Drop }

    internal readonly record struct Btn(BtnKind Kind, Tool Tool = default, uint Color = 0, int Size = 0);

    public HWND Hwnd { get; }
    public Capture Cap { get; }
    public List<Op> Ops { get; } = [];
    /// <summary>Pieces already appended in this capture series; the result goes below them.</summary>
    public int Pending { get; set; }
    /// <summary>Question about waiting pieces; while set, selection is blocked until the user keeps or drops them.</summary>
    public string? Waiting { get; set; }

    private ID2D1HwndRenderTarget* hrt;
    private ID2D1Bitmap* shot;
    private IDWriteTextFormat* label;
    private readonly List<Op> redo = [];
    /// <summary>In toolbar units: 1 unit is <see cref="scale"/> capture pixels, 0,0 is <see cref="origin"/>.</summary>
    private readonly List<(Rc Rect, Btn Btn)> buttons = [];
    private (int X, int Y) origin;
    private float scale = 1f;
    private (int W, int H) barSize;
    private Rc? sel;
    private (int X, int Y) mouse = (-1, -1);
    private (int X, int Y)? anchor;
    private bool drawing;
    private bool typing;
    private Tool tool = Tool.Rect;
    private uint seed = (uint)Environment.TickCount;
    private readonly (int X, int Y) start;

    private ID2D1RenderTarget* Rt => (ID2D1RenderTarget*)hrt;

    public Overlay(Gfx gfx, HWND hwnd, Capture cap)
    {
        Hwnd = hwnd;
        Cap = cap;
        PInvoke.GetCursorPos(out var cur);
        start = (cur.X - cap.X0, cur.Y - cap.Y0);
        try
        {
            CreateTarget(gfx);
            label = gfx.TextFormat(13f);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void CreateTarget(Gfx gfx)
    {
        var props = new D2D1_RENDER_TARGET_PROPERTIES { dpiX = 96f, dpiY = 96f };
        var hprops = new D2D1_HWND_RENDER_TARGET_PROPERTIES
        {
            hwnd = Hwnd,
            pixelSize = new D2D_SIZE_U { width = (uint)Cap.W, height = (uint)Cap.H },
            presentOptions = D2D1_PRESENT_OPTIONS.D2D1_PRESENT_OPTIONS_NONE,
        };
        ID2D1HwndRenderTarget* rt;
        gfx.D2d->CreateHwndRenderTarget(&props, &hprops, &rt);
        hrt = rt;
        shot = Gfx.Bitmap(Rt, Cap.Px, Cap.W, new Rc(0, 0, Cap.W, Cap.H));
    }

    private void ReleaseTarget()
    {
        Gfx.Release(shot);
        Gfx.Release(hrt);
        shot = null;
        hrt = null;
    }

    public void Dispose()
    {
        ReleaseTarget();
        Gfx.Release(label);
        label = null;
    }

    /// <summary>After a graphics device loss (driver reset) the target stays dead: replace it and repaint. True when replaced.</summary>
    internal bool RecoverTarget(Gfx gfx, HRESULT endDraw)
    {
        const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);
        if (endDraw.Value != D2DERR_RECREATE_TARGET)
            return false;
        ReleaseTarget();
        CreateTarget(gfx);
        Redraw();
        return true;
    }

    private static bool KeyDown(VIRTUAL_KEY vk) => PInvoke.GetKeyState((int)vk) < 0;

    private Rc? Editing => anchor is null ? sel : null;

    private void Redraw() => PInvoke.InvalidateRect(Hwnd, (RECT?)null, false);

    /// <summary>Finish the text being typed; drop it when empty.</summary>
    public void CommitText()
    {
        if (!typing)
            return;
        typing = false;
        if (Ops.Count > 0 && Ops[^1] is TextOp { Text.Length: 0 })
            Ops.RemoveAt(Ops.Count - 1);
        Redraw();
    }

    private void Push(Op op)
    {
        Ops.Add(op);
        redo.Clear();
    }

    private void Undo()
    {
        CommitText();
        if (Ops.Count > 0)
        {
            redo.Add(Ops[^1]);
            Ops.RemoveAt(Ops.Count - 1);
        }
        Redraw();
    }

    private void Redo()
    {
        CommitText();
        if (redo.Count > 0)
        {
            Ops.Add(redo[^1]);
            redo.RemoveAt(redo.Count - 1);
        }
        Redraw();
    }

    private void Reset()
    {
        sel = null;
        anchor = null;
        Ops.Clear();
        redo.Clear();
        drawing = false;
        typing = false;
        Redraw();
    }

    private After ClickButton(Btn b, Settings s)
    {
        CommitText();
        switch (b.Kind)
        {
            case BtnKind.Tool: tool = b.Tool; break;
            case BtnKind.Border: s.BorderOn = !s.BorderOn; break;
            case BtnKind.Color: s.Color = b.Color; break;
            case BtnKind.Custom: s.Color = s.CustomColor; break;
            case BtnKind.Pick: return After.PickColor;
            case BtnKind.Size: s.Size = b.Size; break;
            case BtnKind.Append: return After.Append;
            case BtnKind.Keep: Waiting = null; break;
            case BtnKind.Drop: return After.DropPieces;
            case BtnKind.Undo: Undo(); break;
            case BtnKind.Save: return After.Save;
            case BtnKind.Copy: return After.Copy;
            case BtnKind.Close: return After.Close;
        }
        Redraw();
        return After.Nothing;
    }

    public After MouseDown(Settings s, int x, int y)
    {
        if (Waiting is not null)
        {
            return ButtonAt(x, y) is { } answer ? ClickButton(answer.Btn, s) : After.Nothing;
        }
        if (Editing is not { } area)
        {
            anchor = (x, y);
            sel = Rc.Span(x, y, x, y);
            PInvoke.SetCapture(Hwnd);
            return After.Nothing;
        }
        if (ButtonAt(x, y) is { } hit)
            return ClickButton(hit.Btn, s);
        CommitText();
        if (!area.Contains(x, y) || OverToolbar(x, y))
            return After.Nothing;
        var p = new Pt(x, y);
        var (color, width) = (s.Color, Settings.LineWidths[s.Size]);
        Op op;
        switch (tool)
        {
            case Tool.Pixelate: op = new PixelDragOp(p); break;
            case Tool.Rect: op = new RectOp(p, color, width, false); break;
            case Tool.Fill: op = new RectOp(p, color, width, true); break;
            case Tool.Line: op = new LineOp(p, color, width, false); break;
            case Tool.Arrow: op = new LineOp(p, color, width, true); break;
            case Tool.Free: op = new FreeOp(p, color, width); break;
            default:
                Push(new TextOp(p, "", color, Settings.TextSizes[s.Size]));
                typing = true;
                Redraw();
                return After.Nothing;
        }
        Push(op);
        drawing = true;
        PInvoke.SetCapture(Hwnd);
        return After.Nothing;
    }

    public void MouseMove(int x, int y)
    {
        mouse = (x, y);
        if (anchor is var (ax, ay))
        {
            var (cx, cy) = new Rc(0, 0, Cap.W, Cap.H).ClampPt(x, y);
            sel = Rc.Span(ax, ay, cx, cy);
        }
        else if (drawing && sel is { } area)
        {
            var (cx, cy) = area.ClampPt(x, y);
            var p = new Pt(cx, cy);
            switch (Ops[^1])
            {
                case RectOp o: o.B = p; break;
                case LineOp o: o.B = p; break;
                case PixelDragOp o: o.B = p; break;
                case FreeOp o:
                    var q = o.Pts[^1];
                    if (Math.Abs(q.X - p.X) + Math.Abs(q.Y - p.Y) >= 2f)
                        o.Pts.Add(p);
                    break;
            }
        }
        Redraw();
    }

    public void MouseUp(Gfx gfx)
    {
        PInvoke.ReleaseCapture();
        if (anchor is not null)
        {
            anchor = null;
            if (sel is { } r && (r.W < 2 || r.H < 2))
                sel = null;
        }
        else if (drawing)
        {
            drawing = false;
            var last = Ops[^1];
            Ops.RemoveAt(Ops.Count - 1);
            switch (last)
            {
                case PixelDragOp o:
                    var area = Rc.Span((int)o.A.X, (int)o.A.Y, (int)o.B.X, (int)o.B.Y);
                    if (area.W > 0 && area.H > 0)
                    {
                        seed = seed * 747796405u + 2891336453u;
                        try
                        {
                            Ops.Add(gfx.MakePatch(Cap, Ops, area, seed));
                        }
                        catch (Exception)
                        {
                            // Never leave the area looking hidden when it is not.
                            Push(new RectOp(o.A, 0, 1f, true) { B = o.B });
                        }
                    }
                    break;
                case RectOp o when o.A == o.B:
                case LineOp l when l.A == l.B:
                    break;
                default:
                    Ops.Add(last);
                    break;
            }
        }
        Redraw();
    }

    public After RightClick()
    {
        if (sel is null)
            return After.Close;
        Reset();
        return After.Nothing;
    }

    public After Key(VIRTUAL_KEY vk, Settings s)
    {
        // AltGr is reported as Ctrl+Alt and types letters (Polish AltGr+C, S, Z): not a shortcut.
        var ctrl = KeyDown(VIRTUAL_KEY.VK_CONTROL) && !KeyDown(VIRTUAL_KEY.VK_MENU);
        if (vk == VIRTUAL_KEY.VK_ESCAPE)
        {
            if (!typing)
                return After.Close;
            CommitText();
            return After.Nothing;
        }
        // Mid-drag the last op is unfinished: undo would break the drag, export would show a pixelation as a grey veil.
        if (drawing)
            return After.Nothing;
        if (Waiting is not null)
        {
            if (vk == VIRTUAL_KEY.VK_RETURN)
            {
                Waiting = null;
                Redraw();
            }
            return vk == VIRTUAL_KEY.VK_DELETE ? After.DropPieces : After.Nothing;
        }
        if (ctrl)
        {
            switch ((char)vk)
            {
                case 'C': return After.Copy;
                case 'S': return After.Save;
                case 'Z': Undo(); return After.Nothing;
                case 'Y': Redo(); return After.Nothing;
            }
            return vk == VIRTUAL_KEY.VK_RETURN ? After.Copy : After.Nothing;
        }
        if (typing)
            return After.Nothing;
        if (vk == VIRTUAL_KEY.VK_RETURN)
            return After.Copy;
        switch ((char)vk)
        {
            case 'P': tool = Tool.Pixelate; break;
            case 'R': tool = KeyDown(VIRTUAL_KEY.VK_SHIFT) ? Tool.Fill : Tool.Rect; break;
            case 'L': tool = Tool.Line; break;
            case 'A': tool = Tool.Arrow; break;
            case 'F': tool = Tool.Free; break;
            case 'T': tool = Tool.Text; break;
            case 'B': s.BorderOn = !s.BorderOn; break;
            case 'N': return After.Append;
            default: return After.Nothing;
        }
        Redraw();
        return After.Nothing;
    }

    public void Char(char c)
    {
        if (!typing || Ops.Count == 0 || Ops[^1] is not TextOp t)
            return;
        if (c == '\b')
        {
            if (t.Text.Length > 0)
                t.Text = t.Text[..^1];
        }
        else if (c == '\r')
            t.Text += "\n";
        else if (c >= ' ' && c != (char)0x7F)
            t.Text += c;
        Redraw();
    }

    public bool OverToolbar(int x, int y) => (Editing is not null || Waiting is not null) && buttons.Count > 0
        && x >= origin.X && x < origin.X + Scaled(barSize.W) && y >= origin.Y && y < origin.Y + Scaled(barSize.H);

    private (Rc Rect, Btn Btn)? ButtonAt(int x, int y) => Hit(buttons, origin, scale, x, y);

    /// <summary>The button at capture pixel (<paramref name="x"/>, <paramref name="y"/>); each one also takes half of the 2 px gap around it, so no click is lost between buttons.</summary>
    internal static (Rc Rect, Btn Btn)? Hit(List<(Rc Rect, Btn Btn)> buttons, (int X, int Y) origin, float scale, int x, int y)
    {
        var (lx, ly) = ((int)MathF.Floor((x - origin.X) / scale), (int)MathF.Floor((y - origin.Y) / scale));
        foreach (var b in buttons)
            if (new Rc(b.Rect.L - 1, b.Rect.T - 1, b.Rect.R + 1, b.Rect.B + 1).Contains(lx, ly))
                return b;
        return null;
    }

    private static int BarHeight(int rowH) => 3 + rowH + 2 + rowH + 3;

    /// <summary>The toolbar's buttons at 100% scaling, relative to its top-left corner.</summary>
    internal static List<(Rc Rect, Btn Btn)> ToolbarButtons(bool icons)
    {
        // Two rows on the left; Append, Save and Copy span both rows on the right, Copy in the far corner.
        // Close stays away from Append: a miss there would drop the pieces. A null button is a spacer between groups.
        var rowH = icons ? ICON_ROW_H : ROW_H;
        var top = new List<(int W, Btn? B)>();
        foreach (var t in new[] { Tool.Pixelate, Tool.Rect, Tool.Fill, Tool.Line, Tool.Arrow, Tool.Free, Tool.Text })
            top.Add((icons ? 42 : 46, new Btn(BtnKind.Tool, Tool: t)));
        var topRight = new List<(int W, Btn? B)> { (28, new Btn(BtnKind.Close)), (icons ? 42 : 44, new Btn(BtnKind.Undo)) };
        var bottom = new List<(int W, Btn? B)>();
        foreach (var c in Palette)
            bottom.Add((22, new Btn(BtnKind.Color, Color: c)));
        bottom.Add((22, new Btn(BtnKind.Custom)));
        bottom.Add((24, new Btn(BtnKind.Pick)));
        bottom.Add((8, null));
        for (var i = 0; i < 3; i++)
            bottom.Add((24, new Btn(BtnKind.Size, Size: i)));
        bottom.Add((8, null));
        bottom.Add((54, new Btn(BtnKind.Border)));
        var tall = new List<(int W, Btn? B)> { (56, new Btn(BtnKind.Append)), (52, new Btn(BtnKind.Save)), (52, new Btn(BtnKind.Copy)) };
        static int Width(List<(int W, Btn? B)> items) => items.Sum(i => i.W + 2);
        var left = Math.Max(Width(top) + 10 + Width(topRight), Width(bottom));
        var result = new List<(Rc Rect, Btn Btn)>();
        void Row(List<(int W, Btn? B)> items, int x, int y, int h)
        {
            foreach (var (w, b) in items)
            {
                if (b is { } btn)
                    result.Add((new Rc(x, y, x + w, y + h), btn));
                x += w + 2;
            }
        }
        // Pixelate first and Copy last: the bar's bounds are taken from them.
        Row(top, 4, 3, rowH);
        Row(topRight, 4 + left - Width(topRight), 3, rowH);
        Row(bottom, 4, 5 + rowH, rowH);
        Row(tall, 4 + left + 8, 3, 2 * rowH + 2);
        return result;
    }

    private void LayoutToolbar(Settings s)
    {
        buttons.Clear();
        if (Waiting is not null)
        {
            // Banner at the cursor: the text row on top, the two answers below.
            var (bm, bk) = MonitorAt(start.X, start.Y);
            barSize = (BANNER_W, BarHeight(ROW_H));
            scale = FitScale(bk, barSize.W, bm);
            origin = Geom.Place(start.X, start.Y, Scaled(barSize.W), Scaled(barSize.H), bm);
            const int RY = 5 + ROW_H;
            buttons.Add((new Rc(4, RY, 4 + 180, RY + ROW_H), new Btn(BtnKind.Keep)));
            buttons.Add((new Rc(4 + 184, RY, 4 + 184 + 150, RY + ROW_H), new Btn(BtnKind.Drop)));
            return;
        }
        if (Editing is not { } area)
            return;
        buttons.AddRange(ToolbarButtons(s.ToolbarIcons));
        var corner = buttons[^1].Rect;
        // Below the selection, else above, else inside, on the monitor under its bottom edge.
        var (m, k) = MonitorAt(area.L + area.W / 2, area.B - 1);
        barSize = (corner.R + 4, corner.B + 3);
        scale = FitScale(k, barSize.W, m);
        var (w, h) = (Scaled(barSize.W), Scaled(barSize.H));
        var bw = s.BorderOn ? (int)s.BorderWidth : 0;
        var y = area.B + bw + 8;
        if (y + h > m.B)
            y = area.T - bw - 8 - h;
        if (y < m.T)
            y = area.B - h - 8;
        origin = (Math.Clamp(area.L, m.L, Math.Max(m.R - w, m.L)), y);
    }

    private int Scaled(int v) => (int)MathF.Ceiling(v * scale);

    /// <summary>The monitor's scaling, reduced where a bar <paramref name="w"/> wide would not fit, but never below 100%.</summary>
    private static float FitScale(float k, int w, Rc monitor) => Math.Max(Math.Min(k, (float)monitor.W / w), 1f);

    /// <summary>The monitor at (<paramref name="x"/>, <paramref name="y"/>) in capture pixels and its scaling (1 = 100%); in a gap between monitors, the nearest one.</summary>
    private (Rc Area, float Scale) MonitorAt(int x, int y)
    {
        var mon = PInvoke.MonitorFromPoint(new System.Drawing.Point(x + Cap.X0, y + Cap.Y0), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var k = OperatingSystem.IsWindowsVersionAtLeast(8, 1) && PInvoke.GetDpiForMonitor(mon, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _).Succeeded ? dpi / 96f : 1f;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(mon, &mi))
            return (new Rc(0, 0, Cap.W, Cap.H), k);
        var r = mi.rcMonitor;
        return (new Rc(r.left - Cap.X0, r.top - Cap.Y0, r.right - Cap.X0, r.bottom - Cap.Y0), k);
    }

    private void Text(string s, D2D_RECT_F r, ID2D1Brush* brush) =>
        Rt->DrawText(s, (uint)s.Length, label, r, brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);

    public void Paint(Gfx gfx, Settings s)
    {
        LayoutToolbar(s);
        var rt = Rt;
        rt->BeginDraw();
        var full = new Rc(0, 0, Cap.W, Cap.H);
        var fullF = Gfx.RcF(full);
        rt->DrawBitmap(shot, &fullF, 1f, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, null);
        var dim = Gfx.ColorF(0, 0.45f);
        ID2D1SolidColorBrush* sb;
        rt->CreateSolidColorBrush(&dim, null, &sb);
        var brush = (ID2D1Brush*)sb;
        try
        {
            if (sel is not { } r)
                rt->FillRectangle(&fullF, brush);
            else
            {
                foreach (var d in new[] { new Rc(0, 0, full.R, r.T), new Rc(0, r.B, full.R, full.B), new Rc(0, r.T, r.L, r.B), new Rc(r.R, r.T, full.R, r.B) })
                {
                    var df = Gfx.RcF(d);
                    rt->FillRectangle(&df, brush);
                }
                var clip = Gfx.RcF(r);
                rt->PushAxisAlignedClip(&clip, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
                gfx.DrawOps(rt, Ops, typing);
                rt->PopAxisAlignedClip();
                float l = r.L, t = r.T, rr = r.R, b = r.B;
                if (s.BorderOn && anchor is null)
                {
                    var h = s.BorderWidth / 2f;
                    sb->SetColor(Gfx.ColorF(s.Color, 1f));
                    var br = Gfx.RectF(l - h, t - h, rr + h, b + h);
                    rt->DrawRectangle(&br, brush, s.BorderWidth, null);
                }
                else
                {
                    sb->SetColor(Gfx.ColorF(s.AccentColor, 1f));
                    var br = Gfx.RectF(l - 0.5f, t - 0.5f, rr + 0.5f, b + 0.5f);
                    rt->DrawRectangle(&br, brush, 1f, null);
                }
                if (anchor is not null)
                {
                    var k = MonitorAt(r.L, r.T).Scale;
                    var at = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(l, r.T >= 22 * k ? t - 20f * k : b + 4f * k);
                    rt->SetTransform((D2D_MATRIX_3X2_F*)&at);
                    sb->SetColor(Gfx.ColorF(0x202020, 0.85f));
                    var size = Pending > 0 ? $"{r.W} × {r.H}  piece {Pending + 1}" : $"{r.W} × {r.H}";
                    var bg = Gfx.RectF(0f, 0f, Pending > 0 ? 150f : 90f, 18f);
                    rt->FillRectangle(&bg, brush);
                    sb->SetColor(Gfx.ColorF(0xFFFFFF, 1f));
                    Text(size, Gfx.RectF(4f, 0f, 200f, 18f), brush);
                }
            }
            var zoom = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(origin.X, origin.Y);
            rt->SetTransform((D2D_MATRIX_3X2_F*)&zoom);
            PaintToolbar(gfx, sb, s);
        }
        finally
        {
            var identity = Matrix3x2.Identity;
            rt->SetTransform((D2D_MATRIX_3X2_F*)&identity);
            Gfx.Release(sb);
        }
        RecoverTarget(gfx, rt->EndDraw(null, null));
    }

    private void PaintToolbar(Gfx gfx, ID2D1SolidColorBrush* sb, Settings s)
    {
        if (buttons.Count == 0)
            return;
        var rt = Rt;
        var brush = (ID2D1Brush*)sb;
        if (Waiting is { } question)
        {
            var (k, d) = (buttons[0].Rect, buttons[1].Rect);
            sb->SetColor(Gfx.ColorF(0x202020, 0.94f));
            var panel = Gfx.RectF(k.L - 4, k.T - 2 - ROW_H - 2, k.L - 4 + BANNER_W, k.B + 3);
            rt->FillRectangle(&panel, brush);
            sb->SetColor(Gfx.ColorF(s.AccentColor, 1f));
            rt->DrawRectangle(&panel, brush, 1f, null);
            sb->SetColor(Gfx.ColorF(0xFFFFFF, 1f));
            label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            Text(question, Gfx.RectF(k.L + 4, k.T - 2 - ROW_H, panel.right - 4, k.T - 2), brush);
            label->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            foreach (var (r, text, color) in new[] { (k, "Append below (Enter)", s.AccentColor), (d, "Start new (Del)", 0x2B2B2Bu) })
            {
                var f = Gfx.RcF(r);
                sb->SetColor(Gfx.ColorF(color, 1f));
                rt->FillRectangle(&f, brush);
                sb->SetColor(Gfx.ColorF(0xFFFFFF, 1f));
                Text(text, f, brush);
            }
            label->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING);
            label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
            return;
        }
        var (first, last) = (buttons[0].Rect, buttons[^1].Rect);
        sb->SetColor(Gfx.ColorF(0x202020, 0.94f));
        var bar = Gfx.RectF(first.L - 4, first.T - 3, last.R + 4, last.B + 3);
        rt->FillRectangle(&bar, brush);
        foreach (var (r, b) in buttons)
        {
            var f = Gfx.RcF(r);
            if (b.Kind is BtnKind.Color or BtnKind.Custom)
            {
                var c = b.Kind == BtnKind.Color ? b.Color : s.CustomColor;
                sb->SetColor(Gfx.ColorF(c, 1f));
                var inner = Gfx.RectF(f.left + 2f, f.top + 2f, f.right - 2f, f.bottom - 2f);
                rt->FillRectangle(&inner, brush);
                uint ring = c == s.Color ? 0xFFFFFFu : 0x606060u;
                sb->SetColor(Gfx.ColorF(ring, 1f));
                var outer = Gfx.RectF(f.left + 1f, f.top + 1f, f.right - 1f, f.bottom - 1f);
                rt->DrawRectangle(&outer, brush, ring == 0x606060 ? 1f : 2f, null);
                continue;
            }
            var active = b.Kind switch
            {
                BtnKind.Tool => b.Tool == tool,
                BtnKind.Border => s.BorderOn,
                BtnKind.Size => b.Size == s.Size,
                _ => false,
            };
            if (active || b.Kind is BtnKind.Append or BtnKind.Save or BtnKind.Copy)
            {
                sb->SetColor(Gfx.ColorF(active ? s.AccentColor : 0x2B2B2Bu, 1f));
                rt->FillRectangle(&f, brush);
            }
            if (s.ToolbarIcons && Icon(b, new Pt((r.L + r.R) / 2f, (r.T + r.B) / 2f)) is { } icon)
            {
                gfx.DrawOps(rt, icon, false);
                continue;
            }
            var text = b.Kind switch
            {
                BtnKind.Tool => b.Tool switch
                {
                    Tool.Pixelate => "Pixel",
                    Tool.Rect => "Rect",
                    Tool.Fill => "Fill",
                    Tool.Line => "Line",
                    Tool.Arrow => "Arrow",
                    Tool.Free => "Free",
                    _ => "Text",
                },
                BtnKind.Border => "Border",
                BtnKind.Pick => "…",
                BtnKind.Size => b.Size switch { 0 => "S", 1 => "M", _ => "L" },
                BtnKind.Append => "Append",
                BtnKind.Undo => "Undo",
                BtnKind.Save => "Save",
                BtnKind.Copy => "Copy",
                _ => "✕",
            };
            sb->SetColor(Gfx.ColorF(0xFFFFFF, 1f));
            label->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            Text(text, f, brush);
            label->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING);
            label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
        }
        if (!drawing && ButtonAt(mouse.X, mouse.Y) is { } hover)
            PaintTip(sb, Tip(hover.Btn), hover.Rect, bar);
    }

    /// <summary>The icon of a tool or Undo centred on <paramref name="c"/>, drawn with the same steps as the markup; null: the button keeps its text.</summary>
    private static List<Op>? Icon(Btn b, Pt c)
    {
        const uint WHITE = 0xFFFFFF;
        Pt P(float x, float y) => new(c.X + x, c.Y + y);
        FreeOp Curve(IEnumerable<Pt> pts) => new(default, WHITE, 2f) { Pts = [.. pts] };
        if (b.Kind == BtnKind.Undo)
            return [Curve(Enumerable.Range(0, 15).Select(i => MathF.PI * (1f + i / 10f)).Select(a => P(6f * MathF.Cos(a), 6f * MathF.Sin(a) + 1f))),
                new LineOp(P(-6, -2), WHITE, 1f, true) { B = P(-6, 6) }];
        if (b.Kind != BtnKind.Tool)
            return null;
        return b.Tool switch
        {
            Tool.Pixelate => [.. Enumerable.Range(0, 9).Select(i => new RectOp(P(i % 3 * 6 - 9, i / 3 * 6 - 9), i % 2 == 0 ? WHITE : 0x808080, 1f, true) { B = P(i % 3 * 6 - 3, i / 3 * 6 - 3) })],
            Tool.Rect => [new RectOp(P(-9, -7), WHITE, 2f, false) { B = P(9, 7) }],
            Tool.Fill => [new RectOp(P(-10, -8), WHITE, 1f, true) { B = P(10, 8) }],
            Tool.Line => [new LineOp(P(-8, 8), WHITE, 2f, false) { B = P(8, -8) }],
            Tool.Arrow => [new LineOp(P(-8, 8), WHITE, 2f, true) { B = P(9, -9) }],
            Tool.Free => [Curve(Enumerable.Range(0, 21).Select(i => P(i - 10, 6f * MathF.Sin(i * MathF.PI / 5f))))],
            _ => [new TextOp(P(-5, -13), "T", WHITE, 19f)],
        };
    }

    private static string Tip(Btn b) => b.Kind switch
    {
        BtnKind.Tool => b.Tool switch
        {
            Tool.Pixelate => "Pixelate (P): hides text such as card numbers",
            Tool.Rect => "Rectangle (R)",
            Tool.Fill => "Filled rectangle (Shift+R)",
            Tool.Line => "Line (L)",
            Tool.Arrow => "Arrow (A)",
            Tool.Free => "Freeform (F)",
            _ => "Text (T): click, type; Enter adds a line; Esc finishes",
        },
        BtnKind.Border => "Border around the image on/off (B)",
        BtnKind.Color => "Drawing colour",
        BtnKind.Custom => "Custom colour",
        BtnKind.Pick => "Choose the custom colour",
        BtnKind.Size => b.Size switch { 0 => "Small", 1 => "Medium", _ => "Large" } + " line and text size",
        BtnKind.Append => "Append (N): keep this piece, capture the next one below it with the hotkey",
        BtnKind.Undo => "Undo (Ctrl+Z), redo (Ctrl+Y)",
        BtnKind.Save => "Save as PNG (Ctrl+S)",
        BtnKind.Copy => "Copy to the clipboard (Enter, Ctrl+C)",
        _ => "Close (Esc), dropping appended pieces too. Right click: select the area again",
    };

    private void PaintTip(ID2D1SolidColorBrush* sb, string tip, Rc btn, D2D_RECT_F bar)
    {
        // shortcut: width estimated from the character count, not measured; switch to IDWriteTextLayout if text clips.
        var w = tip.Length * 7f + 12f;
        // The capture's edges in toolbar units.
        var (left, right, top) = (-origin.X / scale, (Cap.W - origin.X) / scale, -origin.Y / scale);
        var x = Math.Clamp(btn.L, left, Math.Max(right - w, left));
        var y = bar.top - top >= 26f ? bar.top - 24f : bar.bottom + 2f;
        var r = Gfx.RectF(x, y, x + w, y + 22f);
        sb->SetColor(Gfx.ColorF(0x202020, 0.94f));
        Rt->FillRectangle(&r, (ID2D1Brush*)sb);
        sb->SetColor(Gfx.ColorF(0xFFFFFF, 1f));
        label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
        Text(tip, Gfx.RectF(x + 6f, y, x + w + 40f, y + 22f), (ID2D1Brush*)sb);
        label->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
    }

    /// <summary>This piece of the final image: selection and steps; the border is added around all pieces.</summary>
    public (int W, int H, byte[] Px)? Compose(Gfx gfx) => Editing is { } area ? gfx.Compose(Cap, Ops, area, 0, 0) : null;
}
