//! Snapus.ini: parsing, writing, location and hotkey syntax. Pure logic, no Win32 calls.

use std::path::{Path, PathBuf};

pub const FILE_NAME: &str = "Snapus.ini";
pub const LINE_WIDTHS: [f32; 3] = [2.0, 4.0, 8.0];
pub const TEXT_SIZES: [f32; 3] = [16.0, 24.0, 36.0];

#[derive(Clone, Debug, PartialEq)]
pub struct Settings {
    pub hotkey: String,
    pub last_folder: String,
    /// Colours are 0xRRGGBB.
    pub color: u32,
    pub custom_color: u32,
    pub custom_colors: [u32; 16],
    /// Index into LINE_WIDTHS and TEXT_SIZES.
    pub size: usize,
    pub border_on: bool,
    pub border_color: u32,
    pub border_width: u32,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            hotkey: "PrintScreen".into(),
            last_folder: String::new(),
            color: 0xE53935,
            custom_color: 0x808080,
            custom_colors: [0xFFFFFF; 16],
            size: 1,
            border_on: false,
            border_color: 0x000000,
            border_width: 2,
        }
    }
}

fn parse_color(v: &str) -> Option<u32> {
    let h = v.trim().trim_start_matches('#');
    if h.len() != 6 {
        return None;
    }
    u32::from_str_radix(h, 16).ok()
}

fn parse_bool(v: &str) -> Option<bool> {
    match v.trim().to_ascii_lowercase().as_str() {
        "1" | "true" | "yes" | "on" => Some(true),
        "0" | "false" | "no" | "off" => Some(false),
        _ => None,
    }
}

impl Settings {
    /// Unknown keys and invalid values are ignored; the default stays.
    pub fn parse(text: &str) -> Self {
        let mut s = Self::default();
        for line in text.lines() {
            let line = line.trim();
            if line.is_empty() || line.starts_with(';') || line.starts_with('#') || line.starts_with('[') {
                continue;
            }
            let Some((k, v)) = line.split_once('=') else { continue };
            let v = v.trim();
            match k.trim().to_ascii_lowercase().as_str() {
                "hotkey" if parse_hotkey(v).is_some() => s.hotkey = v.to_string(),
                "lastfolder" => s.last_folder = v.to_string(),
                "color" => s.color = parse_color(v).unwrap_or(s.color),
                "customcolor" => s.custom_color = parse_color(v).unwrap_or(s.custom_color),
                "customcolors" => {
                    for (slot, c) in s.custom_colors.iter_mut().zip(v.split(',')) {
                        if let Some(c) = parse_color(c) {
                            *slot = c;
                        }
                    }
                }
                "size" => {
                    if let Ok(n @ 1..=3) = v.parse::<usize>() {
                        s.size = n - 1;
                    }
                }
                "border" => s.border_on = parse_bool(v).unwrap_or(s.border_on),
                "bordercolor" => s.border_color = parse_color(v).unwrap_or(s.border_color),
                "borderwidth" => {
                    if let Ok(n @ 1..=64) = v.parse::<u32>() {
                        s.border_width = n;
                    }
                }
                _ => {}
            }
        }
        s
    }

    pub fn to_ini(&self) -> String {
        let customs: Vec<String> = self.custom_colors.iter().map(|c| format!("#{c:06X}")).collect();
        format!(
            "[Snapus]\r\n\
             ; Modifiers Ctrl, Alt, Shift, Win joined with +; key PrintScreen, Pause, F1-F24, A-Z or 0-9.\r\n\
             Hotkey={}\r\n\
             LastFolder={}\r\n\
             Color=#{:06X}\r\n\
             CustomColor=#{:06X}\r\n\
             CustomColors={}\r\n\
             ; Line width and text size: 1, 2 or 3.\r\n\
             Size={}\r\n\
             Border={}\r\n\
             BorderColor=#{:06X}\r\n\
             BorderWidth={}\r\n",
            self.hotkey,
            self.last_folder,
            self.color,
            self.custom_color,
            customs.join(","),
            self.size + 1,
            self.border_on as u8,
            self.border_color,
            self.border_width,
        )
    }
}

/// `Snapus.ini` next to the exe if it exists or can be created there; otherwise in `%APPDATA%\Snapus`.
pub fn choose_path(
    exe_dir: &Path,
    appdata: Option<&Path>,
    exists: impl Fn(&Path) -> bool,
    can_create: impl Fn(&Path) -> bool,
) -> Option<PathBuf> {
    let local = exe_dir.join(FILE_NAME);
    if exists(&local) || can_create(&local) {
        return Some(local);
    }
    appdata.map(|a| a.join("Snapus").join(FILE_NAME))
}

pub const MOD_ALT: u32 = 1;
pub const MOD_CONTROL: u32 = 2;
pub const MOD_SHIFT: u32 = 4;
pub const MOD_WIN: u32 = 8;

/// "Ctrl+Shift+PrintScreen" -> (modifiers, virtual key).
pub fn parse_hotkey(s: &str) -> Option<(u32, u32)> {
    let mut mods = 0;
    let mut vk = None;
    for part in s.split('+') {
        let p = part.trim().to_ascii_lowercase();
        match p.as_str() {
            "ctrl" | "control" => mods |= MOD_CONTROL,
            "alt" => mods |= MOD_ALT,
            "shift" => mods |= MOD_SHIFT,
            "win" => mods |= MOD_WIN,
            _ if vk.is_some() => return None,
            "printscreen" | "prtsc" | "print" => vk = Some(0x2C),
            "pause" => vk = Some(0x13),
            _ => {
                let b = p.as_bytes();
                vk = if b.len() == 1 && b[0].is_ascii_alphanumeric() {
                    Some(b[0].to_ascii_uppercase() as u32)
                } else if let Some(n) = p.strip_prefix('f').and_then(|n| n.parse::<u32>().ok()) {
                    (1..=24).contains(&n).then_some(0x6F + n)
                } else {
                    return None;
                };
            }
        }
    }
    vk.map(|vk| (mods, vk))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_reads_every_key() {
        let s = Settings::parse(
            "[Snapus]\nHotkey=Ctrl+F9\nLastFolder=C:\\Shots\nColor=#112233\nCustomColor=#445566\n\
             CustomColors=#000001,#000002\nSize=3\nBorder=1\nBorderColor=#ABCDEF\nBorderWidth=5\n",
        );
        assert_eq!(s.hotkey, "Ctrl+F9");
        assert_eq!(s.last_folder, "C:\\Shots");
        assert_eq!(s.color, 0x112233);
        assert_eq!(s.custom_color, 0x445566);
        assert_eq!(&s.custom_colors[..3], &[1, 2, 0xFFFFFF]);
        assert_eq!(s.size, 2);
        assert!(s.border_on);
        assert_eq!(s.border_color, 0xABCDEF);
        assert_eq!(s.border_width, 5);
    }

    #[test]
    fn parse_keeps_defaults_on_bad_values() {
        let s = Settings::parse("Hotkey=Ctrl+Nope\nColor=red\nSize=9\nBorderWidth=0\nBorder=maybe\n");
        assert_eq!(s, Settings::default());
    }

    #[test]
    fn ini_round_trips() {
        let mut s = Settings::default();
        s.hotkey = "Win+Shift+A".into();
        s.last_folder = "D:\\x y".into();
        s.custom_colors[15] = 0x123456;
        s.size = 0;
        s.border_on = true;
        assert_eq!(Settings::parse(&s.to_ini()), s);
    }

    #[test]
    fn path_prefers_existing_file_next_to_exe() {
        let p = choose_path(Path::new("C:\\app"), Some(Path::new("C:\\ad")), |_| true, |_| false);
        assert_eq!(p, Some(PathBuf::from("C:\\app").join(FILE_NAME)));
    }

    #[test]
    fn path_creates_next_to_exe_when_writable() {
        let p = choose_path(Path::new("C:\\app"), Some(Path::new("C:\\ad")), |_| false, |_| true);
        assert_eq!(p, Some(PathBuf::from("C:\\app").join(FILE_NAME)));
    }

    #[test]
    fn path_falls_back_to_appdata() {
        let p = choose_path(Path::new("C:\\app"), Some(Path::new("C:\\ad")), |_| false, |_| false);
        assert_eq!(p, Some(PathBuf::from("C:\\ad").join("Snapus").join(FILE_NAME)));
    }

    #[test]
    fn hotkeys_parse() {
        assert_eq!(parse_hotkey("PrintScreen"), Some((0, 0x2C)));
        assert_eq!(parse_hotkey("ctrl + shift + s"), Some((MOD_CONTROL | MOD_SHIFT, b'S' as u32)));
        assert_eq!(parse_hotkey("Alt+F12"), Some((MOD_ALT, 0x7B)));
        assert_eq!(parse_hotkey("Win+1"), Some((MOD_WIN, b'1' as u32)));
        assert_eq!(parse_hotkey("Ctrl+Shift"), None);
        assert_eq!(parse_hotkey("A+B"), None);
        assert_eq!(parse_hotkey("F25"), None);
    }
}
