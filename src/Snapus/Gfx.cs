using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Snapus;

/// <summary>The frozen screen: BGRA pixels of the whole virtual screen, top-down.</summary>
internal sealed class Capture(int x0, int y0, int w, int h, byte[] px)
{
    public int X0 { get; } = x0;
    public int Y0 { get; } = y0;
    public int W { get; } = w;
    public int H { get; } = h;
    public byte[] Px { get; } = px;
}

internal enum Tool { Pixelate, Rect, Fill, Line, Arrow, Free, Text }

/// <summary>One drawing step, in capture pixel coordinates.</summary>
internal abstract class Op;

internal sealed class RectOp(Pt a, uint color, float width, bool fill) : Op
{
    public Pt A = a, B = a;
    public uint Color = color;
    public float Width = width;
    public bool Fill = fill;
}

internal sealed class LineOp(Pt a, uint color, float width, bool arrow) : Op
{
    public Pt A = a, B = a;
    public uint Color = color;
    public float Width = width;
    public bool Arrow = arrow;
}

internal sealed class FreeOp(Pt a, uint color, float width) : Op
{
    public List<Pt> Pts = [a];
    public uint Color = color;
    public float Width = width;
}

internal sealed class TextOp(Pt at, string text, uint color, float size) : Op
{
    public Pt At = at;
    public string Text = text;
    public uint Color = color;
    public float Size = size;
}

/// <summary>Pixelated pixels of Area, computed once from what was visible when the step was made.</summary>
internal sealed class PatchOp(Rc area, byte[] px) : Op
{
    public Rc Area = area;
    public byte[] Px = px;
}

/// <summary>A pixelation being dragged; becomes a PatchOp on release.</summary>
internal sealed class PixelDragOp(Pt a) : Op
{
    public Pt A = a, B = a;
}

internal sealed unsafe class Gfx : IDisposable
{
    public ID2D1Factory* D2d;
    public IDWriteFactory* Dw;
    public IWICImagingFactory* Wic;
    private ID2D1StrokeStyle* round;

    public static void Release(void* p)
    {
        if (p != null)
            ((IUnknown*)p)->Release();
    }

    public Gfx()
    {
        try
        {
            void* f;
            PInvoke.D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED, ID2D1Factory.IID_Guid, null, out f).ThrowOnFailure();
            D2d = (ID2D1Factory*)f;
            var iidDw = IDWriteFactory.IID_Guid;
            PInvoke.DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, &iidDw, &f).ThrowOnFailure();
            Dw = (IDWriteFactory*)f;
            var clsid = PInvoke.CLSID_WICImagingFactory;
            var iidWic = IWICImagingFactory.IID_Guid;
            PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iidWic, &f).ThrowOnFailure();
            Wic = (IWICImagingFactory*)f;
            var props = new D2D1_STROKE_STYLE_PROPERTIES
            {
                startCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
                endCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
                dashCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
                lineJoin = D2D1_LINE_JOIN.D2D1_LINE_JOIN_ROUND,
                miterLimit = 10f,
                dashStyle = D2D1_DASH_STYLE.D2D1_DASH_STYLE_SOLID,
            };
            ID2D1StrokeStyle* s;
            D2d->CreateStrokeStyle(&props, null, 0, &s);
            round = s;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Release(round);
        Release(Wic);
        Release(Dw);
        Release(D2d);
        round = null;
        Wic = null;
        Dw = null;
        D2d = null;
    }

    public static Capture CaptureScreen()
    {
        var x0 = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN);
        var y0 = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN);
        var w = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN);
        var h = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN);
        var screen = PInvoke.GetDC(HWND.Null);
        var mem = PInvoke.CreateCompatibleDC(screen);
        var bmp = PInvoke.CreateCompatibleBitmap(screen, w, h);
        var old = PInvoke.SelectObject(mem, (HGDIOBJ)bmp.Value);
        var blt = PInvoke.BitBlt(mem, 0, 0, w, h, screen, x0, y0, ROP_CODE.SRCCOPY | ROP_CODE.CAPTUREBLT);
        PInvoke.SelectObject(mem, old);
        var bi = new BITMAPINFO();
        bi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bi.bmiHeader.biWidth = w;
        bi.bmiHeader.biHeight = -h;
        bi.bmiHeader.biPlanes = 1;
        bi.bmiHeader.biBitCount = 32;
        bi.bmiHeader.biCompression = 0u; // BI_RGB
        var px = new byte[w * h * 4];
        int lines;
        fixed (byte* p = px)
            lines = PInvoke.GetDIBits(mem, bmp, 0, (uint)h, p, &bi, DIB_USAGE.DIB_RGB_COLORS);
        PInvoke.DeleteObject((HGDIOBJ)bmp.Value);
        PInvoke.DeleteDC(mem);
        _ = PInvoke.ReleaseDC(HWND.Null, screen);
        if (!blt || lines != h)
            throw new InvalidOperationException($"Screen capture failed: BitBlt={(bool)blt}, lines={lines}/{h}, size={w}x{h}, error={Marshal.GetLastPInvokeError()}.");
        for (var i = 3; i < px.Length; i += 4)
            px[i] = 255;
        return new Capture(x0, y0, w, h, px);
    }

    public static D2D1_COLOR_F ColorF(uint rgb, float a) => new()
    {
        r = ((rgb >> 16) & 0xFF) / 255f,
        g = ((rgb >> 8) & 0xFF) / 255f,
        b = (rgb & 0xFF) / 255f,
        a = a,
    };

    public static D2D_RECT_F RectF(float l, float t, float r, float b) => new() { left = l, top = t, right = r, bottom = b };

    public static D2D_RECT_F RcF(Rc r) => RectF(r.L, r.T, r.R, r.B);

    private static D2D_POINT_2F P2(Pt p) => new() { x = p.X, y = p.Y };

    private static D2D1_PIXEL_FORMAT PixelFormat => new()
    {
        format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
        alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED,
    };

    public IDWriteTextFormat* TextFormat(float size)
    {
        IDWriteTextFormat* f;
        Dw->CreateTextFormat("Segoe UI", null, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, size, "en-us", &f);
        return f;
    }

    /// <summary>A Direct2D bitmap of <paramref name="area"/> of a BGRA buffer <paramref name="bufW"/> pixels wide.</summary>
    public static ID2D1Bitmap* Bitmap(ID2D1RenderTarget* rt, byte[] px, int bufW, Rc area)
    {
        var props = new D2D1_BITMAP_PROPERTIES { pixelFormat = PixelFormat, dpiX = 96f, dpiY = 96f };
        ID2D1Bitmap* bmp;
        fixed (byte* p = px)
            rt->CreateBitmap(new D2D_SIZE_U { width = (uint)area.W, height = (uint)area.H }, p + (area.T * bufW + area.L) * 4, (uint)(bufW * 4), &props, &bmp);
        return bmp;
    }

    /// <summary>Draw the steps; <paramref name="caret"/> appends a text cursor to the last TextOp.</summary>
    public void DrawOps(ID2D1RenderTarget* rt, List<Op> ops, bool caret)
    {
        var black = ColorF(0, 1f);
        ID2D1SolidColorBrush* sb;
        rt->CreateSolidColorBrush(&black, null, &sb);
        var brush = (ID2D1Brush*)sb;
        try
        {
            for (var i = 0; i < ops.Count; i++)
            {
                switch (ops[i])
                {
                    case RectOp o:
                        {
                            sb->SetColor(ColorF(o.Color, 1f));
                            var r = RectF(Math.Min(o.A.X, o.B.X), Math.Min(o.A.Y, o.B.Y), Math.Max(o.A.X, o.B.X), Math.Max(o.A.Y, o.B.Y));
                            if (o.Fill)
                                rt->FillRectangle(&r, brush);
                            else
                                rt->DrawRectangle(&r, brush, o.Width, null);
                            break;
                        }
                    case LineOp o:
                        sb->SetColor(ColorF(o.Color, 1f));
                        rt->DrawLine(P2(o.A), P2(o.B), brush, o.Width, round);
                        if (o.Arrow && Geom.ArrowHead(o.A, o.B, o.Width) is var (h1, h2))
                            FillTriangle(rt, brush, o.B, h1, h2);
                        break;
                    case FreeOp o:
                        sb->SetColor(ColorF(o.Color, 1f));
                        for (var k = 1; k < o.Pts.Count; k++)
                            rt->DrawLine(P2(o.Pts[k - 1]), P2(o.Pts[k]), brush, o.Width, round);
                        if (o.Pts.Count == 1)
                            rt->DrawLine(P2(o.Pts[0]), P2(o.Pts[0]), brush, o.Width, round);
                        break;
                    case TextOp o:
                        {
                            sb->SetColor(ColorF(o.Color, 1f));
                            var fmt = TextFormat(o.Size);
                            var s = caret && i + 1 == ops.Count ? o.Text + "|" : o.Text;
                            var r = RectF(o.At.X, o.At.Y, o.At.X + 100_000f, o.At.Y + 100_000f);
                            rt->DrawText(s, (uint)s.Length, fmt, r, brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);
                            Release(fmt);
                            break;
                        }
                    case PatchOp o:
                        {
                            var bmp = Bitmap(rt, o.Px, o.Area.W, new Rc(0, 0, o.Area.W, o.Area.H));
                            var dst = RcF(o.Area);
                            rt->DrawBitmap(bmp, &dst, 1f, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, null);
                            Release(bmp);
                            break;
                        }
                    case PixelDragOp o:
                        {
                            sb->SetColor(ColorF(0x808080, 0.5f));
                            var r = RectF(Math.Min(o.A.X, o.B.X), Math.Min(o.A.Y, o.B.Y), Math.Max(o.A.X, o.B.X), Math.Max(o.A.Y, o.B.Y));
                            rt->FillRectangle(&r, brush);
                            break;
                        }
                }
            }
        }
        finally
        {
            Release(sb);
        }
    }

    private void FillTriangle(ID2D1RenderTarget* rt, ID2D1Brush* brush, Pt a, Pt b, Pt c)
    {
        ID2D1PathGeometry* geo;
        D2d->CreatePathGeometry(&geo);
        ID2D1GeometrySink* sink;
        geo->Open(&sink);
        sink->BeginFigure(P2(a), D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_FILLED);
        sink->AddLine(P2(b));
        sink->AddLine(P2(c));
        sink->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED);
        sink->Close();
        rt->FillGeometry((ID2D1Geometry*)geo, brush, null);
        Release(sink);
        Release(geo);
    }

    /// <summary>Render <paramref name="area"/> of the capture with the steps into BGRA pixels, adding a border if <paramref name="border"/> &gt; 0.</summary>
    public (int W, int H, byte[] Px) Compose(Capture cap, List<Op> ops, Rc area, int border, uint borderColor)
    {
        var (w, h) = Geom.WithBorder(area.W, area.H, border);
        IWICBitmap* bmp;
        var fmt = PInvoke.GUID_WICPixelFormat32bppPBGRA;
        Wic->CreateBitmap((uint)w, (uint)h, &fmt, WICBitmapCreateCacheOption.WICBitmapCacheOnLoad, &bmp);
        ID2D1RenderTarget* rt = null;
        ID2D1Bitmap* shot = null;
        try
        {
            var props = new D2D1_RENDER_TARGET_PROPERTIES
            {
                type = D2D1_RENDER_TARGET_TYPE.D2D1_RENDER_TARGET_TYPE_SOFTWARE,
                pixelFormat = PixelFormat,
                dpiX = 96f,
                dpiY = 96f,
            };
            D2d->CreateWicBitmapRenderTarget(bmp, &props, &rt);
            rt->BeginDraw();
            var bc = ColorF(borderColor, 1f);
            rt->Clear(&bc);
            float* m = stackalloc float[6] { 1f, 0f, 0f, 1f, border - area.L, border - area.T };
            rt->SetTransform((D2D_MATRIX_3X2_F*)m);
            var clip = RcF(area);
            rt->PushAxisAlignedClip(&clip, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
            shot = Bitmap(rt, cap.Px, cap.W, area);
            rt->DrawBitmap(shot, &clip, 1f, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, null);
            DrawOps(rt, ops, false);
            rt->PopAxisAlignedClip();
            rt->EndDraw(null, null).ThrowOnFailure();
            var px = new byte[w * h * 4];
            fixed (byte* p = px)
                bmp->CopyPixels(null, (uint)(w * 4), (uint)px.Length, p);
            return (w, h, px);
        }
        finally
        {
            Release(shot);
            Release(rt);
            Release(bmp);
        }
    }

    /// <summary>Pixelate what is visible in <paramref name="area"/> now; the result becomes a PatchOp.</summary>
    public PatchOp MakePatch(Capture cap, List<Op> ops, Rc area, uint seed)
    {
        var (w, h, px) = Compose(cap, ops, area, 0, 0);
        Geom.Pixelate(px, w, h, seed);
        return new PatchOp(area, px);
    }

    public byte[] EncodePng(int w, int h, byte[] px)
    {
        IWICBitmap* src = null;
        IStream* stream = null;
        IWICBitmapEncoder* enc = null;
        IWICBitmapFrameEncode* frame = null;
        try
        {
            var bgra = PInvoke.GUID_WICPixelFormat32bppBGRA;
            fixed (byte* p = px)
                Wic->CreateBitmapFromMemory((uint)w, (uint)h, &bgra, (uint)(w * 4), (uint)px.Length, p, &src);
            stream = PInvoke.SHCreateMemStream(null, 0);
            var png = PInvoke.GUID_ContainerFormatPng;
            enc = Wic->CreateEncoder(&png, null);
            enc->Initialize(stream, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);
            enc->CreateNewFrame(&frame, null);
            frame->Initialize(null);
            frame->SetSize((uint)w, (uint)h);
            var bgr = PInvoke.GUID_WICPixelFormat24bppBGR;
            frame->SetPixelFormat(&bgr);
            frame->WriteSource((IWICBitmapSource*)src, null);
            frame->Commit();
            enc->Commit();
            ulong len;
            stream->Seek(0, SeekOrigin.End, &len);
            stream->Seek(0, SeekOrigin.Begin, null);
            var output = new byte[len];
            fixed (byte* o = output)
                stream->Read(o, (uint)len, null).ThrowOnFailure();
            return output;
        }
        finally
        {
            Release(frame);
            Release(enc);
            Release(stream);
            Release(src);
        }
    }
}
