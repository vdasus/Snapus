//! Screen capture, drawing operations rendered with Direct2D, export to pixels and PNG.

use crate::geom::{self, Pt, Rc};
use windows::Win32::Foundation::HGLOBAL;
use windows::Win32::Graphics::Direct2D::Common::*;
use windows::Win32::Graphics::Direct2D::*;
use windows::Win32::Graphics::DirectWrite::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::Graphics::Imaging::*;
use windows::Win32::System::Com::StructuredStorage::CreateStreamOnHGlobal;
use windows::Win32::System::Com::*;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{Result, w};
use windows_numerics::{Matrix3x2, Vector2};

/// The frozen screen: BGRA pixels of the whole virtual screen, top-down.
pub struct Capture {
    pub x0: i32,
    pub y0: i32,
    pub w: i32,
    pub h: i32,
    pub px: Vec<u8>,
}

pub fn capture_screen() -> Result<Capture> {
    unsafe {
        let x0 = GetSystemMetrics(SM_XVIRTUALSCREEN);
        let y0 = GetSystemMetrics(SM_YVIRTUALSCREEN);
        let w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        let h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        let screen = GetDC(None);
        let mem = CreateCompatibleDC(Some(screen));
        let bmp = CreateCompatibleBitmap(screen, w, h);
        let old = SelectObject(mem, bmp.into());
        let blt = BitBlt(mem, 0, 0, w, h, Some(screen), x0, y0, SRCCOPY | CAPTUREBLT);
        SelectObject(mem, old);
        let mut bi = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: w,
                biHeight: -h,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut px = vec![0u8; (w * h * 4) as usize];
        let lines = GetDIBits(mem, bmp, 0, h as u32, Some(px.as_mut_ptr().cast()), &mut bi, DIB_RGB_COLORS);
        let _ = DeleteObject(bmp.into());
        let _ = DeleteDC(mem);
        ReleaseDC(None, screen);
        blt?;
        if lines != h {
            return Err(windows::core::Error::from_thread());
        }
        for a in px.iter_mut().skip(3).step_by(4) {
            *a = 255;
        }
        Ok(Capture { x0, y0, w, h, px })
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Tool {
    Pixelate,
    Rect,
    Fill,
    Line,
    Arrow,
    Free,
    Text,
}

/// One drawing step, in capture pixel coordinates.
pub enum Op {
    Rect { a: Pt, b: Pt, color: u32, width: f32, fill: bool },
    Line { a: Pt, b: Pt, color: u32, width: f32, arrow: bool },
    Free { pts: Vec<Pt>, color: u32, width: f32 },
    Text { at: Pt, text: String, color: u32, size: f32 },
    /// Pixelated pixels of `area`, computed once from what was visible when the step was made.
    Patch { area: Rc, px: Vec<u8> },
    /// A pixelation being dragged; becomes a Patch on release.
    PixelDrag { a: Pt, b: Pt },
}

pub fn color_f(rgb: u32, a: f32) -> D2D1_COLOR_F {
    D2D1_COLOR_F {
        r: ((rgb >> 16) & 0xFF) as f32 / 255.0,
        g: ((rgb >> 8) & 0xFF) as f32 / 255.0,
        b: (rgb & 0xFF) as f32 / 255.0,
        a,
    }
}

pub fn rect_f(l: f32, t: f32, r: f32, b: f32) -> D2D_RECT_F {
    D2D_RECT_F { left: l, top: t, right: r, bottom: b }
}

pub fn rc_f(r: &Rc) -> D2D_RECT_F {
    rect_f(r.l as f32, r.t as f32, r.r as f32, r.b as f32)
}

fn v2(p: Pt) -> Vector2 {
    Vector2 { x: p.x, y: p.y }
}

fn bitmap_props() -> D2D1_BITMAP_PROPERTIES {
    D2D1_BITMAP_PROPERTIES {
        pixelFormat: D2D1_PIXEL_FORMAT { format: DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED },
        dpiX: 96.0,
        dpiY: 96.0,
    }
}

pub struct Gfx {
    pub d2d: ID2D1Factory,
    pub dw: IDWriteFactory,
    pub wic: IWICImagingFactory,
    round: ID2D1StrokeStyle,
}

impl Gfx {
    pub fn new() -> Result<Self> {
        unsafe {
            let d2d: ID2D1Factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
            let dw: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
            let wic: IWICImagingFactory = CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
            let round = d2d.CreateStrokeStyle(
                &D2D1_STROKE_STYLE_PROPERTIES {
                    startCap: D2D1_CAP_STYLE_ROUND,
                    endCap: D2D1_CAP_STYLE_ROUND,
                    dashCap: D2D1_CAP_STYLE_ROUND,
                    lineJoin: D2D1_LINE_JOIN_ROUND,
                    miterLimit: 10.0,
                    dashStyle: D2D1_DASH_STYLE_SOLID,
                    dashOffset: 0.0,
                },
                None,
            )?;
            Ok(Self { d2d, dw, wic, round })
        }
    }

    pub fn text_format(&self, size: f32) -> Result<IDWriteTextFormat> {
        unsafe {
            self.dw.CreateTextFormat(
                w!("Segoe UI"),
                None,
                DWRITE_FONT_WEIGHT_SEMI_BOLD,
                DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH_NORMAL,
                size,
                w!("en-us"),
            )
        }
    }

    /// A Direct2D bitmap of `area` of a BGRA buffer `buf_w` pixels wide.
    pub fn bitmap(rt: &ID2D1RenderTarget, px: &[u8], buf_w: i32, area: &Rc) -> Result<ID2D1Bitmap> {
        let off = ((area.t * buf_w + area.l) * 4) as usize;
        unsafe {
            rt.CreateBitmap(
                D2D_SIZE_U { width: area.w() as u32, height: area.h() as u32 },
                Some(px[off..].as_ptr().cast()),
                (buf_w * 4) as u32,
                &bitmap_props(),
            )
        }
    }

    /// Draw the steps; `caret` appends a text cursor to the last Text step.
    pub fn draw_ops(&self, rt: &ID2D1RenderTarget, ops: &[Op], caret: bool) -> Result<()> {
        unsafe {
            let brush = rt.CreateSolidColorBrush(&color_f(0, 1.0), None)?;
            for (i, op) in ops.iter().enumerate() {
                match op {
                    Op::Rect { a, b, color, width, fill } => {
                        brush.SetColor(&color_f(*color, 1.0));
                        let r = rect_f(a.x.min(b.x), a.y.min(b.y), a.x.max(b.x), a.y.max(b.y));
                        if *fill {
                            rt.FillRectangle(&r, &brush);
                        } else {
                            rt.DrawRectangle(&r, &brush, *width, None);
                        }
                    }
                    Op::Line { a, b, color, width, arrow } => {
                        brush.SetColor(&color_f(*color, 1.0));
                        rt.DrawLine(v2(*a), v2(*b), &brush, *width, &self.round);
                        if *arrow && let Some((h1, h2)) = geom::arrow_head(*a, *b, *width) {
                            self.fill_triangle(rt, &brush, *b, h1, h2)?;
                        }
                    }
                    Op::Free { pts, color, width } => {
                        brush.SetColor(&color_f(*color, 1.0));
                        for s in pts.windows(2) {
                            rt.DrawLine(v2(s[0]), v2(s[1]), &brush, *width, &self.round);
                        }
                        if pts.len() == 1 {
                            rt.DrawLine(v2(pts[0]), v2(pts[0]), &brush, *width, &self.round);
                        }
                    }
                    Op::Text { at, text, color, size } => {
                        brush.SetColor(&color_f(*color, 1.0));
                        let fmt = self.text_format(*size)?;
                        let mut s: Vec<u16> = text.encode_utf16().collect();
                        if caret && i + 1 == ops.len() {
                            s.push('|' as u16);
                        }
                        rt.DrawText(
                            &s,
                            &fmt,
                            &rect_f(at.x, at.y, at.x + 100_000.0, at.y + 100_000.0),
                            &brush,
                            D2D1_DRAW_TEXT_OPTIONS_NONE,
                            DWRITE_MEASURING_MODE_NATURAL,
                        );
                    }
                    Op::Patch { area, px } => {
                        let bmp = Self::bitmap(rt, px, area.w(), &Rc { l: 0, t: 0, r: area.w(), b: area.h() })?;
                        rt.DrawBitmap(&bmp, Some(&rc_f(area)), 1.0, D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, None);
                    }
                    Op::PixelDrag { a, b } => {
                        brush.SetColor(&color_f(0x808080, 0.5));
                        let r = rect_f(a.x.min(b.x), a.y.min(b.y), a.x.max(b.x), a.y.max(b.y));
                        rt.FillRectangle(&r, &brush);
                    }
                }
            }
            Ok(())
        }
    }

    fn fill_triangle(&self, rt: &ID2D1RenderTarget, brush: &ID2D1SolidColorBrush, a: Pt, b: Pt, c: Pt) -> Result<()> {
        unsafe {
            let geo = self.d2d.CreatePathGeometry()?;
            let sink = geo.Open()?;
            sink.BeginFigure(v2(a), D2D1_FIGURE_BEGIN_FILLED);
            sink.AddLine(v2(b));
            sink.AddLine(v2(c));
            sink.EndFigure(D2D1_FIGURE_END_CLOSED);
            sink.Close()?;
            rt.FillGeometry(&geo, brush, None);
            Ok(())
        }
    }

    /// Render `area` of the capture with the steps into BGRA pixels, adding a border if `border` > 0.
    pub fn compose(&self, cap: &Capture, ops: &[Op], area: &Rc, border: i32, border_color: u32) -> Result<(i32, i32, Vec<u8>)> {
        let (w, h) = geom::with_border(area.w(), area.h(), border);
        unsafe {
            let bmp = self.wic.CreateBitmap(w as u32, h as u32, &GUID_WICPixelFormat32bppPBGRA, WICBitmapCacheOnLoad)?;
            let props = D2D1_RENDER_TARGET_PROPERTIES {
                r#type: D2D1_RENDER_TARGET_TYPE_SOFTWARE,
                pixelFormat: bitmap_props().pixelFormat,
                dpiX: 96.0,
                dpiY: 96.0,
                ..Default::default()
            };
            let rt = self.d2d.CreateWicBitmapRenderTarget(&bmp, &props)?;
            rt.BeginDraw();
            rt.Clear(Some(&color_f(border_color, 1.0)));
            let dx = (border - area.l) as f32;
            let dy = (border - area.t) as f32;
            rt.SetTransform(&Matrix3x2::translation(dx, dy));
            rt.PushAxisAlignedClip(&rc_f(area), D2D1_ANTIALIAS_MODE_ALIASED);
            let shot = Self::bitmap(&rt, &cap.px, cap.w, area)?;
            rt.DrawBitmap(&shot, Some(&rc_f(area)), 1.0, D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, None);
            self.draw_ops(&rt, ops, false)?;
            rt.PopAxisAlignedClip();
            rt.EndDraw(None, None)?;
            let mut px = vec![0u8; (w * h * 4) as usize];
            bmp.CopyPixels(std::ptr::null(), (w * 4) as u32, &mut px)?;
            Ok((w, h, px))
        }
    }

    /// Pixelate what is visible in `area` now; the result becomes a Patch step.
    pub fn make_patch(&self, cap: &Capture, ops: &[Op], area: &Rc, seed: u32) -> Result<Op> {
        let (w, h, mut px) = self.compose(cap, ops, area, 0, 0)?;
        geom::pixelate(&mut px, w, h, seed);
        Ok(Op::Patch { area: *area, px })
    }

    pub fn encode_png(&self, w: i32, h: i32, px: &[u8]) -> Result<Vec<u8>> {
        unsafe {
            let src = self.wic.CreateBitmapFromMemory(w as u32, h as u32, &GUID_WICPixelFormat32bppBGRA, (w * 4) as u32, px)?;
            let stream = CreateStreamOnHGlobal(HGLOBAL::default(), true)?;
            let enc = self.wic.CreateEncoder(&GUID_ContainerFormatPng, std::ptr::null())?;
            enc.Initialize(&stream, WICBitmapEncoderNoCache)?;
            let mut frame = None;
            enc.CreateNewFrame(&mut frame, std::ptr::null_mut())?;
            let frame = frame.ok_or_else(windows::core::Error::empty)?;
            frame.Initialize(None)?;
            frame.SetSize(w as u32, h as u32)?;
            let mut fmt = GUID_WICPixelFormat24bppBGR;
            frame.SetPixelFormat(&mut fmt)?;
            frame.WriteSource(&src, std::ptr::null())?;
            frame.Commit()?;
            enc.Commit()?;
            let mut len = 0u64;
            stream.Seek(0, STREAM_SEEK_END, Some(&mut len))?;
            stream.Seek(0, STREAM_SEEK_SET, None)?;
            let mut out = vec![0u8; len as usize];
            stream.Read(out.as_mut_ptr().cast(), len as u32, None).ok()?;
            Ok(out)
        }
    }
}
