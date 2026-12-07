//! The capture overlay: frozen screen, area selection, in-place editing and the toolbar.

use crate::geom::{Pt, Rc};
use crate::gfx::{Capture, Gfx, Op, Tool, color_f, rc_f, rect_f};
use crate::settings::{LINE_WIDTHS, Settings, TEXT_SIZES};
use windows::Win32::Foundation::*;
use windows::Win32::Graphics::Direct2D::Common::*;
use windows::Win32::Graphics::Direct2D::*;
use windows::Win32::Graphics::DirectWrite::*;
use windows::Win32::UI::Input::KeyboardAndMouse::*;
use windows::Win32::Graphics::Gdi::InvalidateRect;
use windows::Win32::System::SystemInformation::GetTickCount;
use windows::core::Result;

pub const PALETTE: [u32; 8] = [0x000000, 0xFFFFFF, 0xE53935, 0xFB8C00, 0xFDD835, 0x43A047, 0x1E88E5, 0x8E24AA];
const BAR_H: i32 = 30;

#[derive(Clone, Copy, PartialEq)]
enum Btn {
    Tool(Tool),
    Border,
    Color(u32),
    Custom,
    Pick,
    Size(usize),
    Undo,
    Save,
    Copy,
    Close,
}

/// What the window procedure must do after releasing the app state (dialogs re-enter it).
pub enum After {
    Nothing,
    Close,
    Copy,
    Save,
    PickColor { border: bool },
}

pub struct Overlay {
    pub hwnd: HWND,
    rt: ID2D1HwndRenderTarget,
    shot: ID2D1Bitmap,
    pub cap: Capture,
    sel: Option<Rc>,
    anchor: Option<(i32, i32)>,
    mouse: (i32, i32),
    pub ops: Vec<Op>,
    redo: Vec<Op>,
    drawing: bool,
    typing: bool,
    tool: Tool,
    buttons: Vec<(Rc, Btn)>,
    label: IDWriteTextFormat,
    seed: u32,
}

fn key_down(vk: VIRTUAL_KEY) -> bool {
    unsafe { GetKeyState(vk.0 as i32) < 0 }
}

impl Overlay {
    pub fn new(gfx: &Gfx, hwnd: HWND, cap: Capture) -> Result<Self> {
        unsafe {
            let rt = gfx.d2d.CreateHwndRenderTarget(
                &D2D1_RENDER_TARGET_PROPERTIES { dpiX: 96.0, dpiY: 96.0, ..Default::default() },
                &D2D1_HWND_RENDER_TARGET_PROPERTIES {
                    hwnd,
                    pixelSize: D2D_SIZE_U { width: cap.w as u32, height: cap.h as u32 },
                    presentOptions: D2D1_PRESENT_OPTIONS_NONE,
                },
            )?;
            let shot = Gfx::bitmap(&rt, &cap.px, cap.w, &Rc { l: 0, t: 0, r: cap.w, b: cap.h })?;
            Ok(Self {
                hwnd,
                rt,
                shot,
                cap,
                sel: None,
                anchor: None,
                mouse: (0, 0),
                ops: Vec::new(),
                redo: Vec::new(),
                drawing: false,
                typing: false,
                tool: Tool::Rect,
                buttons: Vec::new(),
                label: gfx.text_format(13.0)?,
                seed: GetTickCount(),
            })
        }
    }

    fn editing(&self) -> Option<Rc> {
        if self.anchor.is_none() { self.sel } else { None }
    }

    fn redraw(&self) {
        unsafe {
            let _ = InvalidateRect(Some(self.hwnd), None, false);
        }
    }

    /// Finish the text being typed; drop it when empty.
    pub fn commit_text(&mut self) {
        if self.typing {
            self.typing = false;
            if matches!(self.ops.last(), Some(Op::Text { text, .. }) if text.is_empty()) {
                self.ops.pop();
            }
            self.redraw();
        }
    }

    fn push(&mut self, op: Op) {
        self.ops.push(op);
        self.redo.clear();
    }

    fn undo(&mut self) {
        self.commit_text();
        if let Some(op) = self.ops.pop() {
            self.redo.push(op);
        }
        self.redraw();
    }

    fn redo(&mut self) {
        self.commit_text();
        if let Some(op) = self.redo.pop() {
            self.ops.push(op);
        }
        self.redraw();
    }

    fn reset(&mut self) {
        self.sel = None;
        self.anchor = None;
        self.ops.clear();
        self.redo.clear();
        self.drawing = false;
        self.typing = false;
        self.redraw();
    }

    fn click_button(&mut self, b: Btn, s: &mut Settings) -> After {
        self.commit_text();
        let shift = key_down(VK_SHIFT);
        match b {
            Btn::Tool(t) => self.tool = t,
            Btn::Border => s.border_on = !s.border_on,
            Btn::Color(c) if shift => {
                s.border_color = c;
                s.border_on = true;
            }
            Btn::Color(c) => s.color = c,
            Btn::Custom if shift => {
                s.border_color = s.custom_color;
                s.border_on = true;
            }
            Btn::Custom => s.color = s.custom_color,
            Btn::Pick => return After::PickColor { border: shift },
            Btn::Size(i) => s.size = i,
            Btn::Undo => self.undo(),
            Btn::Save => return After::Save,
            Btn::Copy => return After::Copy,
            Btn::Close => return After::Close,
        }
        self.redraw();
        After::Nothing
    }

    pub fn mouse_down(&mut self, gfx: &Gfx, s: &mut Settings, x: i32, y: i32) -> After {
        let _ = gfx;
        let Some(sel) = self.editing() else {
            self.anchor = Some((x, y));
            self.sel = Some(Rc::span(x, y, x, y));
            unsafe { SetCapture(self.hwnd) };
            return After::Nothing;
        };
        if let Some(&(_, b)) = self.buttons.iter().find(|(r, _)| r.contains(x, y)) {
            return self.click_button(b, s);
        }
        self.commit_text();
        if !sel.contains(x, y) {
            return After::Nothing;
        }
        let p = Pt::new(x as f32, y as f32);
        let (color, width) = (s.color, LINE_WIDTHS[s.size]);
        let op = match self.tool {
            Tool::Pixelate => Op::PixelDrag { a: p, b: p },
            Tool::Rect => Op::Rect { a: p, b: p, color, width, fill: false },
            Tool::Fill => Op::Rect { a: p, b: p, color, width, fill: true },
            Tool::Line => Op::Line { a: p, b: p, color, width, arrow: false },
            Tool::Arrow => Op::Line { a: p, b: p, color, width, arrow: true },
            Tool::Free => Op::Free { pts: vec![p], color, width },
            Tool::Text => {
                self.push(Op::Text { at: p, text: String::new(), color, size: TEXT_SIZES[s.size] });
                self.typing = true;
                self.redraw();
                return After::Nothing;
            }
        };
        self.push(op);
        self.drawing = true;
        unsafe { SetCapture(self.hwnd) };
        After::Nothing
    }

    pub fn mouse_move(&mut self, x: i32, y: i32) {
        self.mouse = (x, y);
        if let Some((ax, ay)) = self.anchor {
            let (x, y) = Rc { l: 0, t: 0, r: self.cap.w, b: self.cap.h }.clamp_pt(x, y);
            self.sel = Some(Rc::span(ax, ay, x, y));
        } else if self.drawing && let Some(sel) = self.sel {
            let (cx, cy) = sel.clamp_pt(x, y);
            let p = Pt::new(cx as f32, cy as f32);
            match self.ops.last_mut() {
                Some(Op::Rect { b, .. } | Op::Line { b, .. } | Op::PixelDrag { b, .. }) => *b = p,
                Some(Op::Free { pts, .. }) => {
                    if pts.last().is_none_or(|q| (q.x - p.x).abs() + (q.y - p.y).abs() >= 2.0) {
                        pts.push(p);
                    }
                }
                _ => {}
            }
        }
        self.redraw();
    }

    pub fn mouse_up(&mut self, gfx: &Gfx) {
        unsafe {
            let _ = ReleaseCapture();
        }
        if self.anchor.take().is_some() {
            if self.sel.is_some_and(|r| r.w() < 2 || r.h() < 2) {
                self.sel = None;
            }
        } else if self.drawing {
            self.drawing = false;
            match self.ops.pop() {
                Some(Op::PixelDrag { a, b }) => {
                    let area = Rc::span(a.x as i32, a.y as i32, b.x as i32, b.y as i32);
                    if area.w() > 0 && area.h() > 0 {
                        self.seed = self.seed.wrapping_mul(747796405).wrapping_add(2891336453);
                        match gfx.make_patch(&self.cap, &self.ops, &area, self.seed) {
                            Ok(patch) => self.ops.push(patch),
                            // Never leave the area looking hidden when it is not.
                            Err(_) => self.push(Op::Rect { a, b, color: 0, width: 1.0, fill: true }),
                        }
                    }
                }
                Some(op @ (Op::Rect { a, b, .. } | Op::Line { a, b, .. })) if a == b => drop(op),
                Some(op) => self.ops.push(op),
                None => {}
            }
        }
        self.redraw();
    }

    pub fn right_click(&mut self) -> After {
        if self.sel.is_some() {
            self.reset();
            After::Nothing
        } else {
            After::Close
        }
    }

    pub fn key(&mut self, vk: u16, s: &mut Settings) -> After {
        let ctrl = key_down(VK_CONTROL);
        let vk = VIRTUAL_KEY(vk);
        if vk == VK_ESCAPE {
            if self.typing {
                self.commit_text();
                return After::Nothing;
            }
            return After::Close;
        }
        if ctrl {
            return match vk.0 as u8 {
                b'C' => After::Copy,
                b'S' => After::Save,
                b'Z' => {
                    self.undo();
                    After::Nothing
                }
                b'Y' => {
                    self.redo();
                    After::Nothing
                }
                _ if vk == VK_RETURN => After::Copy,
                _ => After::Nothing,
            };
        }
        if self.typing {
            return After::Nothing;
        }
        if vk == VK_RETURN {
            return After::Copy;
        }
        let tool = match vk.0 as u8 {
            b'P' => Tool::Pixelate,
            b'R' if key_down(VK_SHIFT) => Tool::Fill,
            b'R' => Tool::Rect,
            b'L' => Tool::Line,
            b'A' => Tool::Arrow,
            b'F' => Tool::Free,
            b'T' => Tool::Text,
            b'B' => {
                s.border_on = !s.border_on;
                self.redraw();
                return After::Nothing;
            }
            _ => return After::Nothing,
        };
        self.tool = tool;
        self.redraw();
        After::Nothing
    }

    pub fn char(&mut self, c: u16) {
        if !self.typing {
            return;
        }
        if let Some(Op::Text { text, .. }) = self.ops.last_mut() {
            match c {
                0x08 => {
                    text.pop();
                }
                0x0D => text.push('\n'),
                c if c >= 0x20 && c != 0x7F => {
                    if let Some(ch) = char::from_u32(c as u32) {
                        text.push(ch);
                    }
                }
                _ => {}
            }
        }
        self.redraw();
    }

    pub fn over_toolbar(&self, x: i32, y: i32) -> bool {
        self.editing().is_some() && self.buttons.iter().any(|(r, _)| r.contains(x, y))
    }

    fn layout_toolbar(&mut self, s: &Settings) {
        self.buttons.clear();
        let Some(sel) = self.editing() else { return };
        // None is a spacer between groups.
        let mut items: Vec<(i32, Option<Btn>)> = Vec::new();
        for t in [Tool::Pixelate, Tool::Rect, Tool::Fill, Tool::Line, Tool::Arrow, Tool::Free, Tool::Text] {
            items.push((46, Some(Btn::Tool(t))));
        }
        items.push((54, Some(Btn::Border)));
        items.push((8, None));
        for c in PALETTE {
            items.push((22, Some(Btn::Color(c))));
        }
        items.push((22, Some(Btn::Custom)));
        items.push((24, Some(Btn::Pick)));
        items.push((8, None));
        for i in 0..3 {
            items.push((24, Some(Btn::Size(i))));
        }
        items.push((8, None));
        for b in [Btn::Undo, Btn::Save, Btn::Copy] {
            items.push((44, Some(b)));
        }
        items.push((28, Some(Btn::Close)));
        let total: i32 = items.iter().map(|(w, _)| w + 2).sum::<i32>() + 4;
        let bw = if s.border_on { s.border_width as i32 } else { 0 };
        let mut y = sel.b + bw + 8;
        if y + BAR_H > self.cap.h {
            y = sel.t - bw - 8 - BAR_H;
        }
        if y < 0 {
            y = sel.b - BAR_H - 8;
        }
        // shortcut: clamps to the virtual screen bounds only; a gap between monitors can hide the bar.
        let mut x = sel.l.clamp(0, (self.cap.w - total).max(0)) + 4;
        for (w, b) in items {
            if let Some(b) = b {
                self.buttons.push((Rc { l: x, t: y + 3, r: x + w, b: y + BAR_H - 3 }, b));
            }
            x += w + 2;
        }
    }

    pub fn paint(&mut self, gfx: &Gfx, s: &Settings) -> Result<()> {
        self.layout_toolbar(s);
        let rt: &ID2D1RenderTarget = &self.rt;
        unsafe {
            rt.BeginDraw();
            let full = Rc { l: 0, t: 0, r: self.cap.w, b: self.cap.h };
            rt.DrawBitmap(&self.shot, Some(&rc_f(&full)), 1.0, D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, None);
            let brush = rt.CreateSolidColorBrush(&color_f(0, 0.45), None)?;
            match self.sel {
                None => rt.FillRectangle(&rc_f(&full), &brush),
                Some(r) => {
                    for d in [
                        Rc { l: 0, t: 0, r: full.r, b: r.t },
                        Rc { l: 0, t: r.b, r: full.r, b: full.b },
                        Rc { l: 0, t: r.t, r: r.l, b: r.b },
                        Rc { l: r.r, t: r.t, r: full.r, b: r.b },
                    ] {
                        rt.FillRectangle(&rc_f(&d), &brush);
                    }
                    rt.PushAxisAlignedClip(&rc_f(&r), D2D1_ANTIALIAS_MODE_ALIASED);
                    gfx.draw_ops(rt, &self.ops, self.typing)?;
                    rt.PopAxisAlignedClip();
                    let (l, t, rr, b) = (r.l as f32, r.t as f32, r.r as f32, r.b as f32);
                    if s.border_on && self.anchor.is_none() {
                        let h = s.border_width as f32 / 2.0;
                        brush.SetColor(&color_f(s.border_color, 1.0));
                        rt.DrawRectangle(&rect_f(l - h, t - h, rr + h, b + h), &brush, s.border_width as f32, None);
                    } else {
                        brush.SetColor(&color_f(0x1E88E5, 1.0));
                        rt.DrawRectangle(&rect_f(l - 0.5, t - 0.5, rr + 0.5, b + 0.5), &brush, 1.0, None);
                    }
                    if self.anchor.is_some() {
                        let txt: Vec<u16> = format!("{} × {}", r.w(), r.h()).encode_utf16().collect();
                        let ty = if r.t >= 22 { t - 20.0 } else { b + 4.0 };
                        brush.SetColor(&color_f(0x202020, 0.85));
                        rt.FillRectangle(&rect_f(l, ty, l + 90.0, ty + 18.0), &brush);
                        brush.SetColor(&color_f(0xFFFFFF, 1.0));
                        rt.DrawText(&txt, &self.label, &rect_f(l + 4.0, ty, l + 200.0, ty + 18.0), &brush, D2D1_DRAW_TEXT_OPTIONS_NONE, DWRITE_MEASURING_MODE_NATURAL);
                    }
                }
            }
            self.paint_toolbar(rt, &brush, s)?;
            let _ = rt.EndDraw(None, None);
        }
        Ok(())
    }

    fn paint_toolbar(&self, rt: &ID2D1RenderTarget, brush: &ID2D1SolidColorBrush, s: &Settings) -> Result<()> {
        let (Some(first), Some(last)) = (self.buttons.first(), self.buttons.last()) else { return Ok(()) };
        unsafe {
            brush.SetColor(&color_f(0x202020, 0.94));
            rt.FillRectangle(&rect_f((first.0.l - 4) as f32, (first.0.t - 3) as f32, (last.0.r + 4) as f32, (last.0.b + 3) as f32), brush);
            for (r, b) in &self.buttons {
                let active = match b {
                    Btn::Tool(t) => *t == self.tool,
                    Btn::Border => s.border_on,
                    Btn::Size(i) => *i == s.size,
                    _ => false,
                };
                let f = rc_f(r);
                match b {
                    Btn::Color(_) | Btn::Custom => {
                        let c = if let Btn::Color(c) = b { *c } else { s.custom_color };
                        brush.SetColor(&color_f(c, 1.0));
                        rt.FillRectangle(&rect_f(f.left + 2.0, f.top + 2.0, f.right - 2.0, f.bottom - 2.0), brush);
                        let ring = if c == s.color { 0xFFFFFF } else if c == s.border_color && s.border_on { 0x1E88E5 } else { 0x606060 };
                        brush.SetColor(&color_f(ring, 1.0));
                        rt.DrawRectangle(&rect_f(f.left + 1.0, f.top + 1.0, f.right - 1.0, f.bottom - 1.0), brush, if ring == 0x606060 { 1.0 } else { 2.0 }, None);
                    }
                    _ => {
                        if active {
                            brush.SetColor(&color_f(0x1E88E5, 1.0));
                            rt.FillRectangle(&f, brush);
                        }
                        let text = match b {
                            Btn::Tool(Tool::Pixelate) => "Pixel",
                            Btn::Tool(Tool::Rect) => "Rect",
                            Btn::Tool(Tool::Fill) => "Fill",
                            Btn::Tool(Tool::Line) => "Line",
                            Btn::Tool(Tool::Arrow) => "Arrow",
                            Btn::Tool(Tool::Free) => "Free",
                            Btn::Tool(Tool::Text) => "Text",
                            Btn::Border => "Border",
                            Btn::Pick => "…",
                            Btn::Size(0) => "S",
                            Btn::Size(1) => "M",
                            Btn::Size(_) => "L",
                            Btn::Undo => "Undo",
                            Btn::Save => "Save",
                            Btn::Copy => "Copy",
                            _ => "✕",
                        };
                        let t: Vec<u16> = text.encode_utf16().collect();
                        brush.SetColor(&color_f(0xFFFFFF, 1.0));
                        self.label.SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER)?;
                        self.label.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER)?;
                        rt.DrawText(&t, &self.label, &f, brush, D2D1_DRAW_TEXT_OPTIONS_NONE, DWRITE_MEASURING_MODE_NATURAL);
                        self.label.SetTextAlignment(DWRITE_TEXT_ALIGNMENT_LEADING)?;
                        self.label.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_NEAR)?;
                    }
                }
            }
        }
        Ok(())
    }

    /// Final image: selection, steps and border.
    pub fn compose(&self, gfx: &Gfx, s: &Settings) -> Option<(i32, i32, Vec<u8>)> {
        let sel = self.editing()?;
        let border = if s.border_on { s.border_width as i32 } else { 0 };
        gfx.compose(&self.cap, &self.ops, &sel, border, s.border_color).ok()
    }
}
