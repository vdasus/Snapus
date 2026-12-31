# Decisions

## 2026-12-07 Windows 10/11 x64 only

Target Windows 10 (1903+) and 11, x64. **Why:** screen capture and global hotkeys are platform-specific; Linux, macOS and ARM64 would multiply the work.

## 2026-12-07 Rust with windows-rs

Rust + `windows-rs`; Direct2D for drawing, WIC for PNG. **Why:** exe and memory close to C++ (estimated 300–700 KB, 2–4 MB idle) without manual memory management. Rejected: C++ (unsafe memory), C# NativeAOT (WinForms/WPF do not support AOT; larger exe), WinForms (needs the .NET runtime, 30–50 MB RAM).

## 2026-12-07 Resident tray process with a global hotkey

Runs in the tray and registers the hotkey with `RegisterHotKey`; default PrtSc, configurable in the ini; a tray notification on registration failure. Single instance via a mutex: a second launch asks the running instance to capture and exits. Tray menu: Capture, Open settings, Start with Windows (`HKCU\...\Run`, off by default), Exit. **Why:** instant capture; a per-capture launch adds 0.5–1 s. Ctrl+Shift+S as a default would steal "Save as" from every application.

## 2026-12-07 Capture with GDI BitBlt

Capture the whole virtual screen with `BitBlt`; support multiple monitors and Per-Monitor DPI v2. **Why:** simple and sufficient for documents and web pages. Rejected: Windows.Graphics.Capture (handles DRM and HDR, much more code).

## 2026-12-07 Edit in place on the frozen screen

After selection, a toolbar appears next to it and drawing happens over the frozen screen. Right click resets the selection; no resize handles. **Why:** one step and one window fewer than a separate editor.

## 2026-12-07 Obscuring by coarse pixelation, no Gaussian blur

Pixelate with large blocks (at least 12 px, scaled to the area height) plus noise; a filled rectangle for full hiding. Pixelation samples the current composite, including earlier drawings; operations apply in drawing order. **Why:** Gaussian blur and fine pixelation of text are partly reversible (for example with Depix).

## 2026-12-07 Tool set

Pixelate (P), rectangle outline (R) or filled (Shift+R), line (L), arrow (A, single head sized from thickness), freeform (F), text (T: Segoe UI, 3 sizes, multi-line, no background), border toggle (B: added outside the image, width default 2 px). Drawn objects cannot be selected or moved; only Ctrl+Z / Ctrl+Y. **Why:** object editing roughly doubles the editor code.

## 2026-12-07 Colours

Palette of 8 standard colours, a "…" button that opens `ChooseColor`, a 9th swatch with the last custom colour; the border colour is chosen the same way. 3 line thicknesses. **Why:** standard colours cover most cases; the system dialog covers the rest without custom UI.

## 2026-12-07 Clipboard only on confirmation

Enter / Ctrl+Enter / Ctrl+C copies; while typing text, Ctrl+Enter or Ctrl+C. Esc cancels. **Why:** copying the raw capture first would put unredacted data into clipboard history and cloud sync.

## 2026-12-07 Save to PNG with the last folder

Ctrl+S opens `IFileSaveDialog` in the last folder with the name `Snapus_YYYY-MM-DD_HHMMSS.png`; PNG only. A successful save remembers the folder, also copies to the clipboard and closes the overlay; cancelling returns to the editor. **Why:** requested from the start; PNG is smaller and sharper than JPG for screenshots.

## 2026-12-07 Settings in Snapus.ini, portable first

Use `Snapus.ini` next to the exe if it exists; otherwise create it there if the folder is writable; otherwise `%APPDATA%\Snapus\Snapus.ini`. Re-read at each capture; the hotkey is re-registered only when it changes. No settings window. **Why:** portable by default, still works from `Program Files`; a settings window is hundreds of lines for a few fields.

## 2026-12-07 Testing and release

`cargo test` on pure logic (pixelation, ini, settings path, arrow and border geometry, DPI coordinates); the UI by a manual checklist in the README. MIT, author `vdasus`; one portable exe in GitHub Releases built by GitHub Actions, no installer.

## 2026-12-07 Out of scope

Settings window, object selection and moving, selection resize handles, Gaussian blur, double-headed arrow, formats other than PNG, quiet save, capture history, cloud upload, window capture, capture delay, cursor in the image, network access and telemetry.

## 2026-12-07 Version from Conventional Commits in CI

CI computes the next SemVer from the commits since the last `v*` tag (`scripts/next-version.sh`), passes it to the build as `SNAPUS_VERSION`, tags the commit and publishes the exe as a GitHub release (pre-release while 0.x). The version shows in the tray tooltip and menu. `Cargo.toml` is not bumped. **Why:** the user asked for an automatic SemVer version; the tag is the single source, so no release commit is needed.

## 2026-12-07 Prototype rendering and toolbar details

Direct2D `HwndRenderTarget` for the overlay, a software WIC render target for the exported image, DirectWrite for text; the clipboard gets `CF_DIB` and `PNG`. Border colour: Shift+click on a swatch or on "…". If pixelation fails, a filled black rectangle is drawn instead. **Why:** one drawing path for screen and export; a hidden area must never look hidden when it is not.

## 2026-12-07 Local cross-build from WSL

Build in WSL for `x86_64-pc-windows-gnullvm` with llvm-mingw; Zig links host build scripts. **Why:** AppLocker on this machine blocks `rustc_driver-*.dll` in the user profile, and the Windows SDK is not installed for the MSVC target. Circumventing the policy is not an option.

## 2026-12-07 .NET 10 NativeAOT replaces Rust

The app is C# 14 on .NET 10 with NativeAOT: the same Win32, Direct2D, DirectWrite and WIC calls through CsWin32 (`allowMarshaling: false`), Optionus for the command line, xUnit v3 + FluentAssertions 7 + AutoFixture + NSubstitute for tests. The Rust code is kept outside the repository for reference only. This supersedes the Rust, `cargo test` and WSL cross-build decisions above. **Why:** both builds behave the same and the self-test images are byte-identical; the Rust advantages are small for this tool (exe 298 KB vs 1.85 MB, idle private memory 3.3 MB vs 5.2 MB), while the C# code is much easier for the owner to read and maintain in the usual stack. Rejected: keeping Rust as the main version.

## 2026-12-07 Version as a compile-time constant

MSBuild writes `BuildInfo.VERSION` from `$(Version)` before compilation; CI sets it with `-p:Version=X.Y.Z`, local builds get `0.0.0-dev`. **Why:** reading `AssemblyInformationalVersionAttribute` by reflection added about 280 KB to the AOT exe.

## 2026-12-07 Full collection after the overlay closes

`GC.Collect()` runs after the overlay window is destroyed. **Why:** the screen copy is 16 MB or more on the large object heap; without a collection the idle process kept it until the next capture.

## 2026-12-07 Border takes the drawing colour

The border is drawn in the current drawing colour; the separate border colour (Shift+click on a swatch, `BorderColor` in `Snapus.ini`) is removed. An old `BorderColor` line in the ini is ignored. **Why:** users set a colour and saw the border stay black, because only Shift+click changed it; one colour is what users expect.

## 2026-12-11 Toolbar in two rows

The toolbar has two rows: tools, Undo and Close on top; colours, size and Border below. Save and Copy are tall buttons across both rows on the right, Copy in the far right corner. **Why:** the single row was about 920 px wide and looked out of place on a two-monitor setup; Copy is used most and a corner button is the easiest to hit with the mouse. Rejected: Copy and Save in the top row (variant B) and Undo/Save/Copy in the bottom row (variant A).

## 2026-12-11 Accent colour is a setting

`AccentColor` in `Snapus.ini` sets the selection outline and the active toolbar buttons; default `#1E88E5` (the former fixed blue). **Why:** the user prefers dark green and wants to change it without a rebuild; the drawing colour stays a separate setting.

## 2026-12-11 Snapus.ini keeps hand edits

Snapus writes `Snapus.ini` only when its own settings changed, and merges only the changed values into the existing file: comments, commented-out keys, unknown lines and values the file got elsewhere stay; missing keys are appended. A file that cannot be read keeps the settings of the last good read instead of the defaults. **Why:** a full rewrite on exit dropped the user's comments and any edit made after the last capture. Rejected: rewriting the whole file from `ToIni()`.

## 2026-12-12 Release 1.0.0 and the Release-As footer

A `Release-As: X.Y.Z` footer in a commit message makes `scripts/next-version.sh` print that version instead of the computed one; the newest such commit wins. The early-stage warning is gone from the README. **Why:** the user declared the tool ready for 1.0, and the commit rules alone cannot leave 0.x (a breaking change only raises the minor version there). Rejected: tagging and releasing by hand, which would skip the CI NativeAOT build.

## 2026-12-15 Append stacks pieces vertically

Append (button, key N) flattens the current piece with its markup, closes the overlay and keeps the piece in memory; the next capture (hotkey or tray) goes below it. Copy or Save stacks all pieces top to bottom, left-aligned, pads narrower ones with white and draws the border once around the whole. Esc, Close or a failure drops every piece; a cancelled Save keeps them. When pieces are waiting, the next overlay shows a banner with their count and time and blocks selection until the user picks Append below (Enter) or Start new (Del), so a forgotten piece never joins a later capture unnoticed; the question is asked after the screen is frozen, because a dialog before the capture would take focus and close menus the user wants to capture. **Why:** the user captures several screen parts into one image and needs to scroll or switch windows between them. Rejected: recapture right after Append (no scrolling in between), undo into earlier pieces (needs every piece's steps kept and re-rendered), scaling pieces to one width.

## 2026-12-15 Append fills gaps with the edge colour

The space right of a narrower appended piece takes the most frequent colour of that piece's right-most pixel column, measured before the border is added; `AppendFill=#RRGGBB` in `Snapus.ini` fixes the colour, and `auto`, an absent or commented-out key or an invalid value means the edge colour. This replaces the white padding of the Append decision above. **Why:** white gaps looked wrong next to dark-mode captures. Rejected: asking for a colour at each save (an extra step whose answer is usually obvious from the image) and a fill menu in the toolbar (another button for a rare case).

## 2026-12-15 Banner and toolbar stay on one monitor

The Append question banner is centred on the cursor and kept inside the monitor under it; the toolbar is kept inside the monitor under the bottom edge of the selection (`MonitorFromPoint`, nearest monitor in a gap). **Why:** clamping to the virtual screen rectangle could put them in a dead zone between monitors of different size or split them across two screens.

## 2026-12-29 Release in a separate CI job

The `build` job runs with `contents: read`; a `release` job without any build step downloads the artifact and holds the `contents: write` token. **Why:** third-party NuGet code runs during the build and could reach a write token used later in the same job.

## 2026-12-29 Static imports load from System32 only

The exe is linked with `/DEPENDENTLOADFLAG:0x800`. **Why:** a portable exe often runs from Downloads, where a planted `bcrypt.dll` would otherwise load instead of the system one.

## 2026-12-31 Larger toolbar targets, text or icons

Append becomes a tall button next to Save and Copy; Close moves to the left of Undo, away from Append. Rows are 28 px high (602 x 64 in all, before 602 x 56). `Toolbar=icons` in `Snapus.ini` replaces the words on the tools and Undo with drawn icons in 32 px rows (576 x 72); the default is `text`. A click in the 2 px gap between buttons goes to the nearest one, a click on an empty spot of the toolbar does nothing, and the toolbar, the Append banner and the size label scale with the DPI of their monitor. This changes the layout of "Toolbar in two rows" above. **Why:** Append was 56 x 24 px in a tight row and hard to hit, a miss could land near Close, which drops all pieces, and at 150% scaling every button was physically a third smaller. Rejected: only raising the rows (Append stays cramped).

## 2026-12-31 Icons are the default toolbar

`Toolbar` defaults to `icons`; an absent key or an invalid value means icons too, `Toolbar=text` brings the words back. This replaces the `text` default of the decision above. A `Snapus.ini` written by 1.5.0 already holds `Toolbar=text` and keeps it. **Why:** the user prefers the icons; their buttons are larger and the hints give the names and keys.
