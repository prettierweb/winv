# AGENTS.md

WinV is a single-process, zero-dependency WPF app for Windows 11 (~1,500 lines across 7 C# files). It is designed to be easy to read, fork, and customize.

## File Map

| File | Responsibility |
|---|---|
| `src/WinV/Program.cs` | Entry point, single-instance mutex (`WinV.single`), tray icon/menu, `--render` and `--peek` dev modes, sample clips |
| `src/WinV/ClipPanel.cs` | The `Win+V` WPF window: search, kind tabs, 1-9 paste, pin/forget, `Ctrl+H` secret masking, link `<title>` fetching, DWM acrylic/mica backdrop |
| `src/WinV/ClipboardHistory.cs` | Hidden message-only window (`WM_CLIPBOARDUPDATE`), password-manager exclusion, atomic `clips.json` + PNG persistence, `PasteInto` via `SendInput` |
| `src/WinV/KeyHook.cs` | Dedicated-thread `WH_KEYBOARD_LL` hook that intercepts `Win+V` only (leaving `Ctrl/Shift/Alt+Win+V` to Windows) |
| `src/WinV/Kit.cs` | `Store` (`%APPDATA%\WinV` or `WINV_DATA`), `Theme` (`theme.json`), `Kit` design tokens/brushes, `Log` (`log.txt`) |
| `src/WinV/Screens.cs` | Cursor position, monitor work area, and per-monitor DPI scaling |
| `src/WinV/ShellImages.cs` | Background STA worker for Windows shell thumbnails/icons (`IShellItemImageFactory`) |

## Build & Run

Requires Windows 11 and the .NET 10 SDK.

```powershell
dotnet build src/WinV -c Release
src\WinV\bin\Release\net10.0-windows10.0.19041.0\WinV.exe
```

## Visual Testing (No Real Clipboard Touched)

Both flags set `Program.Rendering = true`, load fake sample clips in memory, and never hook the keyboard or write to `%APPDATA%\WinV`:

```powershell
# Headless render to PNG
WinV.exe --render out.png

# Real window on screen with glass backdrop (optionally save screenshot)
WinV.exe --peek out.png

# Optional: place a background image behind the panel for --peek
$env:WINV_BEHIND = "path\to\wallpaper.jpg"
WinV.exe --peek out.png
```

To test with an isolated data folder instead of `%APPDATA%\WinV`:

```powershell
$env:WINV_DATA = "$env:TEMP\winv-dev"
```

## Conventions

- **Zero NuGet packages**: stick to .NET 10 + WPF + WinForms + Win32 P/Invoke.
- **No installer, no registry**: everything lives in `Store.Dir` (`%APPDATA%\WinV`).
- **Keep it small and direct**: prefer simple, readable code over abstractions.
- **Respect privacy**: never persist clips marked with `ExcludeClipboardContentFromMonitorProcessing` or `CanIncludeInClipboardHistory = 0`, and never fetch URLs matching `ClipPanel.OneTime`.
