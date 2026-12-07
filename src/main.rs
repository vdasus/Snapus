#![cfg_attr(not(test), windows_subsystem = "windows")]

mod geom;
mod gfx;
mod overlay;
mod settings;
mod sys;

use geom::{Pt, Rc};
use gfx::{Gfx, Op};
use overlay::{After, Overlay};
use settings::Settings;
use std::cell::RefCell;
use std::path::PathBuf;
use windows::Win32::Foundation::*;
use windows::Win32::Graphics::Gdi::{InvalidateRect, ValidateRect};
use windows::Win32::System::Com::*;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Threading::CreateMutexW;
use windows::Win32::UI::HiDpi::*;
use windows::Win32::UI::Input::KeyboardAndMouse::*;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{PCWSTR, Result, w};

/// Release builds get SNAPUS_VERSION from CI (next SemVer from the commits); local builds are marked -dev.
pub const VERSION: &str = match option_env!("SNAPUS_VERSION") {
    Some(v) if !v.is_empty() => v,
    _ => concat!(env!("CARGO_PKG_VERSION"), "-dev"),
};
const MAIN_CLASS: PCWSTR = w!("SnapusMain");
const OVERLAY_CLASS: PCWSTR = w!("SnapusOverlay");
const WM_APP_CAPTURE: u32 = WM_APP + 2;
const HOTKEY_ID: i32 = 1;
const CMD_CAPTURE: usize = 1;
const CMD_SETTINGS: usize = 2;
const CMD_AUTOSTART: usize = 3;
const CMD_EXIT: usize = 4;

struct App {
    gfx: Gfx,
    main: HWND,
    ini: Option<PathBuf>,
    settings: Settings,
    hotkey: Option<String>,
    overlay: Option<Overlay>,
    taskbar_created: u32,
}

thread_local! {
    static APP: RefCell<Option<App>> = const { RefCell::new(None) };
}

/// Run `f` on the app state; None when it is already in use (a dialog re-entered the window procedure).
fn with_app<R>(f: impl FnOnce(&mut App) -> R) -> Option<R> {
    APP.with(|a| a.try_borrow_mut().ok().and_then(|mut a| a.as_mut().map(f)))
}

fn ini_path() -> Option<PathBuf> {
    let exe = sys::exe_path();
    let appdata = std::env::var_os("APPDATA").map(PathBuf::from);
    settings::choose_path(exe.parent()?, appdata.as_deref(), |p| p.exists(), |p| {
        std::fs::OpenOptions::new().append(true).create(true).open(p).is_ok()
    })
}

impl App {
    fn load_settings(&mut self) {
        let text = self.ini.as_ref().and_then(|p| std::fs::read_to_string(p).ok()).unwrap_or_default();
        self.settings = Settings::parse(&text);
    }

    fn save_settings(&self) {
        if let Some(p) = &self.ini {
            if let Some(dir) = p.parent() {
                let _ = std::fs::create_dir_all(dir);
            }
            let _ = std::fs::write(p, self.settings.to_ini());
        }
    }

    fn register_hotkey(&mut self) {
        if self.hotkey.as_deref() == Some(self.settings.hotkey.as_str()) {
            return;
        }
        unsafe {
            let _ = UnregisterHotKey(Some(self.main), HOTKEY_ID);
        }
        self.hotkey = Some(self.settings.hotkey.clone());
        let (mods, vk) = settings::parse_hotkey(&self.settings.hotkey).unwrap_or((0, 0x2C));
        let ok = unsafe { RegisterHotKey(Some(self.main), HOTKEY_ID, HOT_KEY_MODIFIERS(mods) | MOD_NOREPEAT, vk) }.is_ok();
        if !ok {
            let tip = if vk == 0x2C {
                "PrintScreen is taken, usually by Snipping Tool. Turn off Settings > Accessibility > Keyboard > \
                 \"Use the Print screen key to open screen capture\", or set another Hotkey in Snapus.ini."
            } else {
                "Another program uses this key. Set another Hotkey in Snapus.ini."
            };
            sys::tray_balloon(self.main, &format!("Snapus: hotkey {} is not available", self.settings.hotkey), tip);
        }
    }

    fn start_capture(&mut self) -> Result<()> {
        if self.overlay.is_some() {
            return Ok(());
        }
        self.load_settings();
        self.register_hotkey();
        let cap = gfx::capture_screen()?;
        unsafe {
            let hwnd = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                OVERLAY_CLASS,
                w!("Snapus"),
                WS_POPUP,
                cap.x0,
                cap.y0,
                cap.w,
                cap.h,
                None,
                None,
                Some(GetModuleHandleW(None)?.into()),
                None,
            )?;
            match Overlay::new(&self.gfx, hwnd, cap) {
                Ok(o) => self.overlay = Some(o),
                Err(e) => {
                    let _ = DestroyWindow(hwnd);
                    return Err(e);
                }
            }
            let _ = ShowWindow(hwnd, SW_SHOW);
            let _ = SetForegroundWindow(hwnd);
            let _ = SetFocus(Some(hwnd));
        }
        Ok(())
    }

    /// The final image as (width, height, BGRA, PNG).
    fn final_image(&mut self) -> Option<(i32, i32, Vec<u8>, Vec<u8>)> {
        let o = self.overlay.as_mut()?;
        o.commit_text();
        let (w, h, px) = o.compose(&self.gfx, &self.settings)?;
        let png = self.gfx.encode_png(w, h, &px).ok()?;
        Some((w, h, px, png))
    }

    /// Hide the overlay now; the window is destroyed once the app state is released.
    fn close_overlay(&mut self) -> Option<HWND> {
        self.save_settings();
        self.overlay.take().map(|o| o.hwnd)
    }
}

fn destroy(hwnd: Option<HWND>) {
    if let Some(h) = hwnd {
        unsafe {
            let _ = DestroyWindow(h);
        }
    }
}

/// Run what the overlay asked for. Dialogs run with the app state released, so painting goes on.
fn run_after(after: After) {
    match after {
        After::Nothing => {}
        After::Close => destroy(with_app(|a| a.close_overlay()).flatten()),
        After::Copy => {
            let hwnd = with_app(|a| {
                let (w, h, px, png) = a.final_image()?;
                let _ = sys::set_clipboard(a.main, w, h, &px, &png);
                a.close_overlay()
            });
            destroy(hwnd.flatten());
        }
        After::Save => {
            let Some(Some((owner, folder, w, h, px, png))) = with_app(|a| {
                let (w, h, px, png) = a.final_image()?;
                let owner = a.overlay.as_ref()?.hwnd;
                Some((owner, a.settings.last_folder.clone(), w, h, px, png))
            }) else {
                return;
            };
            let name = format!("Snapus_{}.png", local_timestamp());
            let Some(path) = sys::save_dialog(owner, &folder, &name) else { return };
            if std::fs::write(&path, &png).is_err() {
                unsafe {
                    MessageBoxW(Some(owner), w!("Could not write the file."), w!("Snapus"), MB_ICONERROR);
                }
                return;
            }
            let hwnd = with_app(|a| {
                if let Some(dir) = path.parent() {
                    a.settings.last_folder = dir.display().to_string();
                }
                let _ = sys::set_clipboard(a.main, w, h, &px, &png);
                a.close_overlay()
            });
            destroy(hwnd.flatten());
        }
        After::PickColor { border } => {
            let Some(Some((owner, init, mut custom))) = with_app(|a| {
                let o = a.overlay.as_ref()?;
                let s = &a.settings;
                Some((o.hwnd, if border { s.border_color } else { s.custom_color }, s.custom_colors))
            }) else {
                return;
            };
            let picked = sys::choose_color(owner, init, &mut custom);
            with_app(|a| {
                let s = &mut a.settings;
                s.custom_colors = custom;
                if let Some(c) = picked {
                    if border {
                        s.border_color = c;
                        s.border_on = true;
                    } else {
                        s.custom_color = c;
                        s.color = c;
                    }
                }
            });
            unsafe {
                let _ = InvalidateRect(Some(owner), None, false);
            }
        }
    }
}

fn local_timestamp() -> String {
    let t = unsafe { windows::Win32::System::SystemInformation::GetLocalTime() };
    format!("{:04}-{:02}-{:02}_{:02}{:02}{:02}", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond)
}

fn xy(l: LPARAM) -> (i32, i32) {
    ((l.0 & 0xFFFF) as i16 as i32, ((l.0 >> 16) & 0xFFFF) as i16 as i32)
}

extern "system" fn overlay_proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    let handled = with_app(|a| {
        let gfx = &a.gfx;
        let s = &mut a.settings;
        let o = a.overlay.as_mut().filter(|o| o.hwnd == hwnd)?;
        let after = match msg {
            WM_PAINT => {
                let _ = o.paint(gfx, s);
                unsafe {
                    let _ = ValidateRect(Some(hwnd), None);
                }
                After::Nothing
            }
            WM_LBUTTONDOWN => {
                let (x, y) = xy(lp);
                o.mouse_down(gfx, s, x, y)
            }
            WM_MOUSEMOVE => {
                let (x, y) = xy(lp);
                o.mouse_move(x, y);
                After::Nothing
            }
            WM_LBUTTONUP => {
                o.mouse_up(gfx);
                After::Nothing
            }
            WM_RBUTTONUP => o.right_click(),
            WM_KEYDOWN => o.key(wp.0 as u16, s),
            WM_CHAR => {
                o.char(wp.0 as u16);
                After::Nothing
            }
            WM_SETCURSOR => {
                let (mut p, mut r) = (POINT::default(), RECT::default());
                unsafe {
                    let _ = GetCursorPos(&mut p);
                    let _ = GetWindowRect(hwnd, &mut r);
                }
                let id = if o.over_toolbar(p.x - r.left, p.y - r.top) { IDC_ARROW } else { IDC_CROSS };
                unsafe {
                    SetCursor(LoadCursorW(None, id).ok());
                }
                After::Nothing
            }
            WM_ERASEBKGND => After::Nothing,
            _ => return None,
        };
        Some(after)
    })
    .flatten();
    match handled {
        Some(after) => {
            run_after(after);
            LRESULT(if msg == WM_ERASEBKGND || msg == WM_SETCURSOR { 1 } else { 0 })
        }
        None => {
            if msg == WM_PAINT {
                // Busy (a dialog is open): keep the old image instead of repainting in a loop.
                unsafe {
                    let _ = ValidateRect(Some(hwnd), None);
                }
                return LRESULT(0);
            }
            unsafe { DefWindowProcW(hwnd, msg, wp, lp) }
        }
    }
}

fn tray_menu(hwnd: HWND) {
    unsafe {
        let Ok(menu) = CreatePopupMenu() else { return };
        let auto = sys::autostart_enabled();
        let title = windows::core::HSTRING::from(format!("Snapus {VERSION}"));
        let _ = AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, &title);
        let _ = AppendMenuW(menu, MF_SEPARATOR, 0, PCWSTR::null());
        let _ = AppendMenuW(menu, MF_STRING, CMD_CAPTURE, w!("Capture"));
        let _ = AppendMenuW(menu, MF_STRING, CMD_SETTINGS, w!("Open settings"));
        let _ = AppendMenuW(menu, MF_STRING | if auto { MF_CHECKED } else { MF_UNCHECKED }, CMD_AUTOSTART, w!("Start with Windows"));
        let _ = AppendMenuW(menu, MF_SEPARATOR, 0, PCWSTR::null());
        let _ = AppendMenuW(menu, MF_STRING, CMD_EXIT, w!("Exit"));
        let mut p = POINT::default();
        let _ = GetCursorPos(&mut p);
        let _ = SetForegroundWindow(hwnd);
        let cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.x, p.y, None, hwnd, None).0 as usize;
        let _ = DestroyMenu(menu);
        match cmd {
            CMD_CAPTURE => capture(),
            CMD_SETTINGS => {
                if let Some(Some(p)) = with_app(|a| {
                    a.save_settings();
                    a.ini.clone()
                }) {
                    sys::open_file(&p);
                }
            }
            CMD_AUTOSTART => sys::set_autostart(!auto),
            CMD_EXIT => {
                sys::tray_remove(hwnd);
                PostQuitMessage(0);
            }
            _ => {}
        }
    }
}

fn capture() {
    if let Some(Err(e)) = with_app(|a| a.start_capture()) {
        let text = format!("Capture failed: {e}");
        unsafe {
            MessageBoxW(None, &windows::core::HSTRING::from(text), w!("Snapus"), MB_ICONERROR);
        }
    }
}

extern "system" fn main_proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    match msg {
        WM_HOTKEY | WM_APP_CAPTURE => capture(),
        sys::WM_APP_TRAY => match (lp.0 & 0xFFFF) as u32 {
            WM_LBUTTONUP => capture(),
            WM_RBUTTONUP | WM_CONTEXTMENU => tray_menu(hwnd),
            _ => {}
        },
        _ if Some(msg) == with_app(|a| a.taskbar_created) => sys::tray_add(hwnd),
        _ => return unsafe { DefWindowProcW(hwnd, msg, wp, lp) },
    }
    LRESULT(0)
}

fn register_class(name: PCWSTR, proc_: WNDPROC) -> Result<()> {
    unsafe {
        let wc = WNDCLASSW {
            lpfnWndProc: proc_,
            hInstance: GetModuleHandleW(None)?.into(),
            lpszClassName: name,
            ..Default::default()
        };
        if RegisterClassW(&wc) == 0 {
            return Err(windows::core::Error::from_thread());
        }
    }
    Ok(())
}

/// Headless check of capture, every drawing step, border and PNG encoding; writes the PNG to `out`.
fn selftest(out: &str) -> Result<()> {
    let gfx = Gfx::new()?;
    let cap = gfx::capture_screen()?;
    let (w, h) = (640.min(cap.w), 360.min(cap.h));
    let area = Rc { l: (cap.w - w) / 2, t: (cap.h - h) / 2, r: (cap.w - w) / 2 + w, b: (cap.h - h) / 2 + h };
    let p = |x: i32, y: i32| Pt::new((area.l + x) as f32, (area.t + y) as f32);
    let mut ops = vec![
        Op::Text { at: p(20, 20), text: "Card 4111 1111 1111 1111".into(), color: 0x000000, size: 36.0 },
        Op::Rect { a: p(10, 100), b: p(200, 180), color: 0xE53935, width: 4.0, fill: false },
        Op::Rect { a: p(220, 100), b: p(300, 180), color: 0x1E88E5, width: 4.0, fill: true },
        Op::Line { a: p(320, 120), b: p(450, 170), color: 0x43A047, width: 4.0, arrow: false },
        Op::Line { a: p(320, 300), b: p(600, 200), color: 0xE53935, width: 4.0, arrow: true },
        Op::Free { pts: (0..40).map(|i| p(20 + i * 7, 260 + if i % 2 == 0 { 0 } else { 40 })).collect(), color: 0x8E24AA, width: 2.0 },
        Op::Text { at: p(20, 310), text: "Snapus selftest\nsecond line".into(), color: 0xFB8C00, size: 16.0 },
    ];
    let hide = Rc { l: area.l + 100, t: area.t + 10, r: area.l + 520, b: area.t + 70 };
    let patch = gfx.make_patch(&cap, &ops, &hide, 12345)?;
    ops.push(patch);
    let (fw, fh, px) = gfx.compose(&cap, &ops, &area, 4, 0xE53935)?;
    let png = gfx.encode_png(fw, fh, &px)?;
    std::fs::write(out, png).map_err(|_| windows::core::Error::from_thread())
}

fn main() -> Result<()> {
    unsafe {
        let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
    }
    let args: Vec<String> = std::env::args().collect();
    if args.len() == 3 && args[1] == "--selftest" {
        return selftest(&args[2]);
    }
    unsafe {
        let _mutex = CreateMutexW(None, true, w!("Local\\Snapus.SingleInstance"))?;
        if GetLastError() == ERROR_ALREADY_EXISTS {
            if let Ok(other) = FindWindowW(MAIN_CLASS, PCWSTR::null()) {
                let _ = AllowSetForegroundWindow(ASFW_ANY);
                let _ = PostMessageW(Some(other), WM_APP_CAPTURE, WPARAM(0), LPARAM(0));
            }
            return Ok(());
        }
        register_class(MAIN_CLASS, Some(main_proc))?;
        register_class(OVERLAY_CLASS, Some(overlay_proc))?;
        let main = CreateWindowExW(
            WINDOW_EX_STYLE(0),
            MAIN_CLASS,
            w!("Snapus"),
            WS_OVERLAPPED,
            0,
            0,
            0,
            0,
            None,
            None,
            Some(GetModuleHandleW(None)?.into()),
            None,
        )?;
        let mut app = App {
            gfx: Gfx::new()?,
            main,
            ini: ini_path(),
            settings: Settings::default(),
            hotkey: None,
            overlay: None,
            taskbar_created: RegisterWindowMessageW(w!("TaskbarCreated")),
        };
        sys::tray_add(main);
        app.load_settings();
        app.save_settings();
        app.register_hotkey();
        APP.with(|a| *a.borrow_mut() = Some(app));
        let mut msg = MSG::default();
        while GetMessageW(&mut msg, None, 0, 0).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        with_app(|a| {
            a.save_settings();
            sys::tray_remove(a.main);
        });
    }
    Ok(())
}
