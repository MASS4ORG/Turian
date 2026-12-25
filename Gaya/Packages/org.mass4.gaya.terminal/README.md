# Terminal

Terminals inside the Gaya Studio: a shell behind the operating system's pseudoterminal (a Unix pty or Windows ConPTY), with the screen, scrollback, selection and input encoding kept by `libghostty-vt`.

## Use

Open the panel with `Ctrl+`` ` or "Terminal: Toggle Terminal". Each tab is one shell, started in the workspace folder; `+` opens another and the arrow next to it picks a different shell. "Open Terminal Here" in the menu of a file or folder starts one there. A tab closes by itself when its shell exits with code 0.

Each project has its own tabs. The ones of another project keep running and show again when you open it.

| Action | Keys |
| --- | --- |
| Show or hide the panel | `Ctrl+`` ` |
| Copy | `Ctrl+Shift+C` or `Ctrl+Insert` (`Cmd+C` on macOS) |
| Paste | `Ctrl+Shift+V` or `Shift+Insert` (`Cmd+V` on macOS) |
| Scroll the history | wheel, `Shift+PageUp`, `Shift+PageDown` |
| Open a link or file path | `Ctrl`+click (`Cmd`+click on macOS) |
| Select while a program uses the mouse | `Shift`+drag |

While the terminal has focus, keys go to the program, not to the studio; the toggle and the command palette still work.

The "Terminal" settings page sets the default shell, font size, scrollback lines (applies to new terminals), cursor blinking and whether programs may write the clipboard.

## Build

The sources are under `Brick~/Source/Gaya.Terminal`, the tests under `Brick~/Tests/Gaya.Terminal.Tests`. A build copies the plugin to `Brick~/Precast/studio`, where the studio loads it from.

The native libraries are in `Brick~/Native/<rid>` for Linux, Windows and macOS on x64 and arm64. They are built from a pinned Ghostty commit with `dotnet run tools/ghostty-native.cs -- <ghostty checkout>`.
