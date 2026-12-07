# Snapus

Small screen-capture utility for Windows 10/11 x64: hotkey, select an area, mark it up in place (pixelate, text, shapes, arrow, border), copy to the clipboard or save as PNG. Working prototype; see the README for keys and settings.

## Build, test, run

The .NET SDK is on the Windows side, not in WSL; run `dotnet` through `cmd.exe` with `TEMP`/`TMP` set to `%LOCALAPPDATA%\Temp` (AppLocker, see `docs/GOTCHAS.md`).

```
dotnet test --solution Snapus.slnx
dotnet publish src\Snapus -c Release -p:IlcUseEnvironmentalTools=true -o temp\publish
temp\publish\Snapus.exe --selftest=C:\REPO\vdasus\Snapus\temp\selftest.png
bash scripts/test-next-version.sh
```

Publish locally only after `vcvarsall.bat amd64`, from a `.cmd` file under `%LOCALAPPDATA%\Temp`; run the tests without vcvars. CI (`.github/workflows/build.yml`) tests and publishes on `windows-latest` and releases on push to `main`; versioning is in the README.

## Environment

- **Runtime / SDK**: .NET 10 SDK (Windows), `net10.0-windows`, `win-x64`, NativeAOT (`PublishAot`, size-optimized). CsWin32 0.3.371 (`NativeMethods.txt`, `allowMarshaling: false`) for Win32, Direct2D, DirectWrite, WIC; Optionus for the command line. Tests: xUnit v3 on Microsoft.Testing.Platform (`global.json`), FluentAssertions 7, AutoFixture, NSubstitute.
- **Tools**: Visual Studio 18 with *Desktop development with C++* (AOT linker). GitHub Actions for releases; `gh` for the repo. The former Rust version lives in git-ignored `temp/SnapusRust` for reference only.
- **Services**: none. The app makes no network calls.
- **Configuration**: `Snapus.ini` next to the exe if present or if the exe folder is writable, otherwise `%APPDATA%\Snapus\Snapus.ini`. No secrets. Version: `-p:Version` at publish time (set by CI), else `0.0.0-dev`.
- **Deploy target**: portable `Snapus.exe` from GitHub Releases, no installer; optional autostart via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

## Project wiki

This repo keeps its own small wiki so that a fresh session can continue without the old chat.
Read this section first; follow it without being asked.

| File | Holds |
|------|-------|
| `CLAUDE.md` (this file) | What the project is, how to build, test and run it, environment, this section |
| `docs/DECISIONS.md` | Decisions that shape the code: what, why, date. Newest last |
| `docs/GOTCHAS.md` | Traps already hit: symptom, cause, fix. One entry per trap |
| `docs/<yyyy-mm-dd>-handoff-<slug>.md` | State for the next session. Only the newest one is current |
| `temp/` (repo root, always git-ignored) | Unresolved sensitive matters: open security holes, exploitable bugs, incident details. Never committed |

At the start of a session: if a `docs/*-handoff-*.md` exists, read the newest one before anything else,
then every file in `temp/`.

### Commands

Each command also works as a phrase. The slash commands are in `.claude/commands/`.

| Command | Also said as | Do |
|---------|--------------|----|
| `/stash` | `/dev-wiki stash`, `/vhandoff`, "подготовься к запуску с пустым контекстом", "prepare for a fresh session" | First do `/decisions` and `/gotcha` for this session, and `/env` if build files, services or settings changed. Then write `docs/<yyyy-mm-dd>-handoff-<slug>.md`: **Goal**, **State** (done, file paths, branch, last commit), **Decisions** (agreed in this session, with why; link to `docs/DECISIONS.md`), **Dead ends** (tried, failed, why), **Next steps** (numbered; the first one concrete enough to start at once). Delete older handoff files. Anything unresolved and sensitive goes to `temp/<yyyy-mm-dd>-<slug>.md` with the same headings, not to the handoff; the handoff does not mention it. Reply with the path and the line `Read <path> and continue from Next steps.` |
| `/decisions` | "запиши важные решения", "record the decisions" | Add every decision of this session that is not in `docs/DECISIONS.md` yet |
| `/gotcha [what]` | "сохрани gotcha", "запомни грабли", "save this gotcha" | Add the trap to `docs/GOTCHAS.md`; no argument: the last trap hit in this session |
| `/env` | "обнови окружение", "update the environment" | Update **Environment** in this file from the repo (SDKs, tools, services, config) |
| "продолжай" | `/vresume`, "continue", "дальше" — in a session that has not done any work yet | Read the newest handoff and the files it points to; compare its **State** with `git status` and `git log -1` and say in one line what differs. Then start on **Next steps** from the first one not done. No handoff: say so and ask what to do |

Without being asked, at the end of a task: a non-obvious fix after debugging → add a gotcha;
a design choice the user made or confirmed → add a decision. Say so in one line.

### Entry formats

```markdown
## <yyyy-mm-dd> <Decision in a few words>

<What was decided.> **Why:** <reason, constraint, rejected alternative.>
```

```markdown
## <Symptom as seen: error text, wrong behaviour>

**Cause:** <why it happens.> **Fix:** <what to do; command or code verbatim.>
```

### Rules

- Generated files in English, neutral register; chat in the user's language.
- No secrets in any file: name the setting and where it lives, never its value.
- `docs/` holds only what is safe to publish. An open security hole, an exploitable bug or an
  incident in progress goes to `temp/`, never to `docs/`, a commit message or `CLAUDE.md`, not even
  as "security issue, being fixed". Before writing to `temp/`, check `git check-ignore -q temp/`;
  not ignored: add `/temp/` to `.gitignore` first. Once fixed, move to `docs/` only what is safe to
  publish (for example a gotcha without the exploit), then delete the `temp/` file.
- Link, don't copy: the README, `docs/DECISIONS.md` and the code are the sources; a handoff points to them.
- Keep `CLAUDE.md` short: details belong in `docs/`.
