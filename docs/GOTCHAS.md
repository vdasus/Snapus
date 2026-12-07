# Gotchas

## rustc.exe: "The application was unable to start correctly (0xc0000364)"

**Cause:** AppLocker blocks `rustc_driver-*.dll` under `%USERPROFILE%\.rustup` (event 8004 in *Microsoft-Windows-AppLocker/EXE and DLL*); EXE files there are allowed. **Fix:** build in WSL (see `CLAUDE.md`); do not run the Windows toolchain. Snapus.exe links no DLLs of its own, so the policy does not affect it.

## cargo in WSL: "linker `cc` not found"

**Cause:** WSL has no C toolchain or `libc6-dev`, and `sudo` needs a password. **Fix:** `export CARGO_TARGET_X86_64_UNKNOWN_LINUX_GNU_LINKER=$HOME/opt/zigcc` (Zig as the host linker; the wrapper drops `-fuse-ld=*` and `-B*`).

## PowerShell FindWindow finds nothing although the window exists

**Cause:** PowerShell turns `$null` into `""` for a `string` parameter, so `FindWindow(class, $null)` looks for an empty title. **Fix:** pass `[NullString]::Value`.

## bash: "command substitution: ignored null byte in input"

**Cause:** a bash variable cannot hold NUL, so `$(git log --format=%B%x00)` loses the separators. **Fix:** read the stream directly: `while IFS= read -r -d '' msg; do ...; done < <(git log --format='%B%x00')`.
