<h1 align="center">WinV</h1>

<p align="center">A better Win+V for Windows 11.<br>Everything you copy, kept, searchable, and one key away from being pasted again.</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows%2011-x64-0078D4?style=flat-square" alt="Windows 11 x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" alt=".NET 10">
  <img src="https://img.shields.io/badge/dependencies-0-2ea44f?style=flat-square" alt="Zero dependencies">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-FSL--1.1--MIT-blue?style=flat-square" alt="FSL-1.1-MIT License"></a>
</p>

<p align="center"><img src="docs/panel.png" alt="The WinV panel over a wallpaper: pinned clips and today's clips on the left, the picked clip large on the right"></p>

## What it does

Press **Win+V**. A panel opens at your mouse with everything you have copied: text, links, pictures and files. Pick one and it is pasted into the window you were in.

- **1 to 9** paste the nine newest clips without touching the arrows.
- **Type** to search (a search that starts with a digit needs a letter first, since 1 to 9 paste). **Tab** switches between All, Text, Links, Pictures and Files.
- **Ctrl+P** pins a clip so it stays at the top and is never trimmed.
- **Shift+Enter** pastes as plain text. **Shift+Del** forgets a clip.
- **Ctrl+H** masks anything that looks like a password, key or token, for when you share your screen.
- Links show the page's own title. Pictures show large. Files can be dragged straight out of the list.
- History survives a restart: the newest 300 clips, and the newest 60 pictures up to 150 MB.

## What it leaves alone

- Anything a password manager marks as private is never kept.
- Ctrl+Win+V, Shift+Win+V and Alt+Win+V stay with Windows.
- Quit from the tray icon and Win+V is Windows' own again. Nothing is installed, nothing in the registry.

## What you should know

- **Your history is plain files on your PC.** Clips are kept unencrypted in `%APPDATA%\WinV` (`clips.json` and a `clips` folder of pictures). A password you copy from anywhere other than a password manager is kept like any other text. Ctrl+H hides it on screen, not on disk. Shift+Del forgets one clip; the tray's Clear history forgets everything unpinned.
- **One kind of network request.** When a copied link is the picked clip, WinV fetches that page once to show its title, as an ordinary browser request from your PC. That includes the link you just copied when you press Win+V, and links to your own network. Links that look like a one-time sign-in (a token, code or key in the address, or a reset, invite or sign-in path) are not fetched. There is no telemetry and nothing else leaves your PC.
- **It uses a keyboard hook.** That is how Win+V is taken before Windows sees it. The hook acts on Win+V only and records nothing. Pasting works by putting the clip on the clipboard and sending Ctrl+V to the window you were in. Some antivirus tools flag any program that does either.
- **A log** of errors is kept in the same folder (`log.txt`, at most 1 MB).

## Make it yours

The tray icon has **Edit theme**, which opens `%APPDATA%\WinV\theme.json`. Change it, then quit and start WinV again.

```json
{
  "Backdrop": "acrylic",
  "Ground": "#B8141517",
  "Bright": "#F4F6F2",
  "Soft": "#CDD2CB",
  "Quiet": "#8E948D",
  "Off": "#5E645D",
  "Rule": "#12FFFFFF",
  "Hover": "#0AFFFFFF",
  "Picked": "#14FFFFFF",
  "Edge": "#393A3D",
  "Font": "Segoe UI Variable Text, Segoe UI",
  "CodeFont": "Cascadia Mono, Consolas",
  "Width": 760,
  "Height": 460,
  "Dark": true,
  "Square": false
}
```

| | |
|---|---|
| `Backdrop` | `acrylic` is blurred glass, `mica` is a soft wash of your wallpaper, `solid` is no glass at all. |
| `Ground` | The panel's colour. Over glass, the first two digits say how much of it covers the glass: `00` is clear, `FF` hides it. |
| `Bright`, `Soft`, `Quiet`, `Off` | The four text colours, loudest to faintest. |
| `Rule`, `Hover`, `Picked` | The hairlines, the row under the mouse, the picked row. |
| `Edge` | The window's one-pixel border. |
| `Font`, `CodeFont` | The typeface, and the one used for clips that look like code. |
| `Width`, `Height` | The panel's size. |
| `Dark` | `false` tells Windows to draw the glass and edge for a light theme. |
| `Square` | `true` for square corners. |

Colours are `#RRGGBB` or `#AARRGGBB`. A colour WinV cannot read falls back to the default.

## Build and run

Needs Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build src/WinV -c Release
src/WinV/bin/Release/net10.0-windows10.0.19041.0/WinV.exe
```

To start it with Windows, press Win+R, open `shell:startup`, and put a shortcut to `WinV.exe` there.

Your clips live in `%APPDATA%\WinV`. Delete that folder to start over.

`WinV.exe --render out.png` and `WinV.exe --peek out.png` draw the panel with made-up clips; they are how the picture above is made.

## How it works

One small WPF process. A keyboard hook takes Win+V, a hidden window listens for clipboard changes, and the history is a JSON file plus a folder of PNGs. About 1,500 lines across 7 files, zero packages.

## Fork it, mod it

WinV is intentionally small enough to read in one sitting or hand straight to your favorite coding agent. See [AGENTS.md](AGENTS.md) for the file map, build commands, and `--render` / `--peek` visual test levers.

Fork it and bend it into your own clipboard — and if it replaces your Win+V, consider leaving a star.

## License

[FSL-1.1-MIT](LICENSE): free to use, change and share for anything except a competing product, and it becomes plain MIT two years after each release.
