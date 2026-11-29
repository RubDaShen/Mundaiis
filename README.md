# Mundaiis

Snow falls across your Windows desktop. It piles up in soft drifts on the top edges of your
windows and on the taskbar. Move a window quickly and the snow tumbles off; close or minimise it
and its snow drops onto whatever is below.

Works on Windows 10 and 11.

## Using it

- **Build:** double-click `build.cmd`. It creates `Mundaiis.exe` in the same folder. Nothing needs
  to be installed first.
- **Start:** double-click `Mundaiis.exe`.
- **Options:** right-click the snowflake icon in the system tray. On Windows 11 it may be hidden
  behind the `^` arrow next to the clock; drag it onto the taskbar to keep it handy.
  - Pause snowfall / Let it snow (or double-click the icon)
  - Snowfall: Light, Moderate, Heavy, Blizzard
  - Wind: Calm, Breezy, Gusty
  - Snow piles up on windows / on the taskbar
  - Hide during full-screen apps (on by default, for games and videos)
  - Hide from screenshots & screen sharing
  - Shake all the snow off
  - Start with Windows
- **Stop:** tray icon → Exit, or run `Mundaiis.exe --exit`.

The snow layer never takes clicks or focus: everything underneath works as usual.
Settings are saved in `%APPDATA%\Mundaiis\settings.ini`.

## How it's built

`build.cmd` uses the C# compiler that ships with Windows (.NET Framework 4.x) and closes a running
copy first, so you can rebuild while it snows. Rendering uses Direct2D on the GPU; the app
typically uses well under 1% of the CPU.

| File | What it does |
| --- | --- |
| `src/Program.cs` | Startup, tray menu, frame loop |
| `src/World.cs` | Flakes, finding windows, landing, shaking snow off |
| `src/Surface.cs` | One snow pile: drift shape, smoothing, drawing the pile |
| `src/Overlay.cs` | The transparent click-through window and Direct2D drawing |
| `src/Art.cs` | Snowflake sprites and the icon |
| `src/Native.cs`, `src/Direct2D.cs` | Windows and Direct2D interop |

## License

MIT. See [LICENSE](LICENSE).
