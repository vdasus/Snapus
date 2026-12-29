# Gotchas

## dotnet publish (NativeAOT): "Platform linker not found"

**Cause:** AppLocker on this machine blocks the batch files the AOT build runs: `findvcvarsall.bat` from the NuGet cache and the MSBuild `Exec` scripts it writes to `%TEMP%`, which is redirected to `c:\temp`. Scripts under `%LOCALAPPDATA%\Temp` are allowed. **Fix:** in a `.cmd` file under `%LOCALAPPDATA%\Temp`: `set TEMP=%LOCALAPPDATA%\Temp`, `set TMP=%LOCALAPPDATA%\Temp`, `call "<VS>\VC\Auxiliary\Build\vcvarsall.bat" amd64`, then `dotnet publish src\Snapus -c Release -p:IlcUseEnvironmentalTools=true`.

## dotnet test: "MSB4126: The specified solution configuration "Debug|x64" is invalid"

**Cause:** `vcvarsall.bat` sets the environment variable `Platform=x64`, and MSBuild takes it as the solution platform. **Fix:** run `dotnet test --solution Snapus.slnx` in a shell without the vcvars environment, or `set Platform=` first.

## PowerShell FindWindow finds nothing although the window exists

**Cause:** PowerShell turns `$null` into `""` for a `string` parameter, so `FindWindow(class, $null)` looks for an empty title. **Fix:** pass `[NullString]::Value`.

## bash: "command substitution: ignored null byte in input"

**Cause:** a bash variable cannot hold NUL, so `$(git log --format=%B%x00)` loses the separators. **Fix:** read the stream directly: `while IFS= read -r -d '' msg; do ...; done < <(git log --format='%B%x00')`.

## PrintScreen hotkey: no warning, but Snipping Tool opens instead of Snapus

**Cause:** Windows 11 "Use the Print screen key to open screen capture" takes the key with a keyboard hook, so `RegisterHotKey(VK_SNAPSHOT)` still succeeds. The setting is `HKCU\Control Panel\Keyboard\PrintScreenKeyForSnippingEnabled`; when the value is absent, Windows 11 treats it as on. **Fix:** `Sys.SnippingToolOwnsPrintScreen()` reads the value and Snapus shows the hotkey balloon when it is on.

## Screenshot key opens Snipping Tool, Snapus shows no warning

**Cause:** keyboards such as Logitech MX Keys S send Win+Shift+S from the screenshot key, not `VK_SNAPSHOT`; Windows reserves that combination, so Snapus never sees the key and its PrintScreen registration still succeeds. **Fix:** press Fn with the key, remap it to PrintScreen in Logi Options+, or set another `Hotkey` (for example `Ctrl+Shift+F12`).

## Test: OpenClipboard on another thread succeeds although the clipboard is held

**Cause:** a thread that opens the clipboard with `OpenClipboard(NULL)` does not block other threads of the same process. **Fix:** in the holding thread, create a window and call `OpenClipboard(hwnd)`; see `SysTests`.

## Snapus.ini created on first start but left empty

**Cause:** `IniPath` checks that the exe folder is writable by opening `Snapus.ini` with `FileMode.Append`, which creates an empty file; `SaveSettings` then saw an existing file with unchanged settings and skipped the write. **Fix:** `SaveSettings` skips only when the file exists and is not empty (`new FileInfo(ini) is { Exists: true, Length: > 0 }`).

## AltGr+C, S or Z while typing text copies, saves or undoes

**Cause:** Windows reports AltGr as Ctrl+Alt, so `GetKeyState(VK_CONTROL)` is down while a Polish layout types ć, ś or ż. **Fix:** treat Ctrl as a shortcut modifier only when `VK_MENU` is up; see `Overlay.Key`.

## Hotkey does nothing after Alt+F4 on the overlay

**Cause:** `DefWindowProc` answers `WM_CLOSE` with `DestroyWindow`, so the window goes but `Program.overlay` stays set and `StartCapture` returns at once. On the main window it leaves a process without a window that holds the single-instance mutex. **Fix:** both window procedures handle `WM_CLOSE` themselves.

## Pixelated area is exported as a grey veil

**Cause:** the button-up never arrives when the desktop switches during the drag (Win+L, Ctrl+Alt+Del), so the step stays a `PixelDragOp`. **Fix:** `OverlayProc` ends the drag on the first mouse move without `MK_LBUTTON` or on the next button-down.
