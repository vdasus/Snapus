# Snapus

Snapus is a small screen-capture utility for Windows 10/11 (x64). Press a hotkey, select an area, mark it up in place and copy the result to the clipboard or save it as PNG. One portable exe of about 2 MB (.NET NativeAOT, no runtime needed), no installer, no network access.

![Snapus toolbar with icons; pointing at a button shows its name and key](docs/demo-icons.gif)

With `Toolbar=text` in `Snapus.ini`, the same toolbar shows words. A whole capture with it:

![Snapus: select an area, pixelate the card number, add an arrow, text and a border, copy](docs/demo.gif)

*Drawn illustrations, not screen recordings; rebuild them with `uv run --no-project --with Pillow python scripts/make-demo-gif.py`.*

## Use

1. Run `Snapus.exe`. It stays in the tray; the tray tooltip and menu show the version.
2. Press **PrintScreen** (or click the tray icon, or run `Snapus.exe` again) and drag over an area.
3. Mark it up with the toolbar or the keys below.
4. **Enter**, **Ctrl+Enter** or **Ctrl+C** copies the image and closes; **Ctrl+S** saves a PNG (and copies it); **Esc** cancels.

On Windows 11, PrintScreen opens Snipping Tool by default. If Snapus reports the hotkey as taken, turn off *Settings > Accessibility > Keyboard > Use the Print screen key to open screen capture*, or set another `Hotkey` in `Snapus.ini`. The tray menu and tooltip show whether the hotkey is registered.

Win+Shift+S always opens Snipping Tool: Windows takes it before any application, so Snapus cannot register it as `Hotkey`. To start Snapus with Win+Shift+S:

- Use [PowerToys](https://learn.microsoft.com/windows/powertoys/) Keyboard Manager: *Remap a shortcut* from Win+Shift+S to the Snapus `Hotkey` (PrintScreen by default).
- Or set another `Hotkey` in `Snapus.ini`, for example `Ctrl+Shift+F12`.

Some keyboards (for example Logitech MX Keys S) send Win+Shift+S from their screenshot key instead of PrintScreen. Remap that combination with PowerToys as above, press Fn with the key, or remap the key to PrintScreen in the keyboard software.

| Key | Action |
|-----|--------|
| P | Pixelate (hides text such as card numbers) |
| R / Shift+R | Rectangle / filled rectangle |
| L | Line |
| A | Arrow |
| F | Freeform |
| T | Text: click, type; Enter adds a line; Esc or a click elsewhere finishes |
| B | Border around the image on/off |
| N | Append: keep this piece and add the next capture below it |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Right click | Select the area again |

Toolbar: a colour swatch sets the drawing colour, which the border uses too. **…** opens the system colour dialog. **S / M / L** set the line width and text size. Point at a button for its name and key. `Toolbar=text` in `Snapus.ini` shows words instead of icons on the tools. The toolbar follows the scaling of its monitor.

**Append** (N) keeps the marked-up piece and closes the overlay. Scroll or switch windows, press the hotkey again and select the next piece: Copy or Save gives one image with the pieces stacked top to bottom, left-aligned, the space right of a narrower piece filled with the colour of that piece's right edge (dark for a dark-mode screen; see `AppendFill`), and the border around the whole. The tray tooltip shows how many pieces are waiting. The next capture first asks whether to append below them (Enter) or start a new image (Del); Esc or Close drops all of them.

The raw capture never reaches the clipboard: only the edited image does, and only when you confirm.

## Settings

`Snapus.ini` lives next to `Snapus.exe` when that folder is writable, otherwise in `%APPDATA%\Snapus\`. Open it from the tray menu (**Open settings**); changes apply at the next capture.

| Key | Example | Meaning |
|-----|---------|---------|
| `Hotkey` | `PrintScreen` | Modifiers `Ctrl`, `Alt`, `Shift`, `Win`; key `PrintScreen`, `Pause`, `F1`-`F24`, `A`-`Z`, `0`-`9` |
| `LastFolder` | `C:\Shots` | Folder of the last save |
| `Color`, `CustomColor` | `#E53935` | Drawing colour, last custom colour |
| `AccentColor` | `#1E88E5` | Selection outline and active toolbar buttons, for example `#2E7D32` for dark green |
| `CustomColors` | `#FFFFFF,...` | The 16 custom colours of the colour dialog |
| `Size` | `2` | Line width and text size: 1, 2 or 3 |
| `Border`, `BorderWidth` | `1`, `2` | Border on/off, width in pixels; the border takes the drawing colour |
| `AppendFill` | `auto` | Append: colour of the space right of a narrower piece. `auto`, an absent or commented-out key, or an invalid value takes the most frequent colour of the piece's right-most pixel column (the border is not part of the piece); `#RRGGBB`, for example `#FFFFFF`, always uses that colour |
| `Toolbar` | `icons` | `icons` (default): icons on the tool buttons, the name and key in the hint; `text`: words |

The tray menu also has **Start with Windows** (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).

## Build

Needs the .NET 10 SDK and, for the NativeAOT publish, Visual Studio 2022+ or Build Tools with *Desktop development with C++*.

```
dotnet test --solution Snapus.slnx
dotnet publish src/Snapus -c Release -o out
```

`out\Snapus.exe` is the single-file native build. Headless check of capture, drawing, border and PNG encoding: `Snapus.exe --selftest=out.png`.

## Versions and releases

Every push to `main` runs [build.yml](.github/workflows/build.yml). It computes the next version from the [Conventional Commits](https://www.conventionalcommits.org/) since the last `v*` tag ([scripts/next-version.sh](scripts/next-version.sh)): `feat` raises the minor version, `fix`, `perf` and `refactor` the patch version, `BREAKING CHANGE` or `type!:` the major version (the minor one while the version is 0.x). It then tags the commit and publishes `Snapus.exe` and `Snapus-<version>.zip` (the same exe, for browsers that block exe downloads) as a GitHub release. Commits of other types (`docs`, `chore`, `ci`, `test`) make no release. A `Release-As: X.Y.Z` footer in a commit message sets the version outright. CI passes the version to `dotnet publish` as `-p:Version`; local builds show `0.0.0-dev`.

## Manual test checklist

- Capture on each monitor and across two monitors with different scaling.
- Toolbar with `Toolbar=text` and `Toolbar=icons`, on monitors with different scaling.
- Each tool, undo/redo, text with several lines, pixelate over text.
- Copy into Paint and into a chat app; save, then save again (opens the same folder).
- Border on/off and colour; colour dialog keeps custom colours after a restart.
- Hotkey taken: balloon appears; a new hotkey in `Snapus.ini` works at the next capture.
- Second start of `Snapus.exe` opens a capture instead of a second tray icon.

## License

[MIT](LICENSE)
