# Mundaiis

Snow falls across your Windows desktop. It piles up in soft drifts on the top edges of your
windows, on the taskbar and on the Quick Settings panel (Win+A). Move a window quickly and the
snow tumbles off; close or minimise it and its snow drops onto whatever is below. Flakes that hit
the mouse pointer break and drop off it, and swiping through the snowfall bats them away as fast
as the pointer is moving.

Once the snow has piled up a bit, little pine trees sprout now and then, each at a random spot: along
the bottom of any of your screens (one per screen), in front of your windows like the snow there (and
riding up with it when a hidden taskbar pops out), and on top of snowy windows (one per window). Snow
settles on their branches and slides off the tips onto the branches below. Swipe the mouse pointer
through one and it sways and shakes its snow off. A tree on a window rides along when you move the
window (shedding its snow if you move it briskly), and when the window goes away, is shrunk out from
under it or is shaken hard, the tree falls and shrinks away. Press on a tree to pick it up (its snow
falls off) and carry it somewhere else: let go of it just above the taskbar, the bottom of a screen or
the top of a window and it drops there; let go of it too high up, or throw it, and it falls and shrinks
away.

Move the mouse pointer sideways through a pile of snow and it rolls up a snowball. Keep pushing and
the snowball picks up the snow in its way, growing as it rolls (as big as there's snow for) and
leaving a track behind it. Snowballs knock into each other and push each other along. Leave one alone
for 3 seconds (no pointer and no other snowball pushing it) and it falls apart: its snow keeps the
ball's shape for a moment, then gives way under its own weight and sinks into a mound, like the rest
of the pile. Roll it off the end of a window and it drops (a long drop breaks it apart); jerk its
window and it flies off.

Snowy windows get Christmas lights, one string at a time: every 15 seconds each window has a 1 in 5
chance of getting another, until it has all three. One goes on each of its top corners, a string of
cartoon bulbs (red, gold, blue and white) wound round a cap of snow that drapes over the corner, and
one somewhere along the top edge in between, lying on a drift of snow (a narrow window gets only the
corners, or only the left one). The bulbs twinkle slowly, each in its own time, dimming a little and
brightening again with a soft glow. Each string pops out when it's put up, rides along when you move
the window, and falls off when the window goes away. The window's own snow stays down behind the
lights' snow and drifts up against it.

The taskbar is each screen's floor. If yours is set to hide itself, the snow settles along the
bottom of the screen instead, rides up on the taskbar whenever it pops out, and goes back down
with it.

When the floor is buried, a little blue stick figure fades in up in the air (arms flung out,
shovel held high), drops down and clears the floor from one end to the other, tossing each
shovelful over its shoulder. When it is done it crouches, leaps, stretches out in mid-air and
fades away. Then the snow can pile up all over again. It can't shovel up a snowball, though: it stops
and waits beside one until it slumps into a heap, and then shovels that up too.

Works on Windows 10 and 11.

## Using it

- **Download:** get `Mundaiis.exe` from the [latest release](https://github.com/RubDaShen/Mundaiis/releases/latest).
  It's a single file: nothing to install, and nothing else needed. Windows may warn that it comes from an
  unknown publisher (it isn't code-signed): click **More info**, then **Run anyway**.
- **Or build it yourself:** double-click `build.cmd`. It creates `Mundaiis.exe` in the same folder.
  Nothing needs to be installed first.
- **Start:** double-click `Mundaiis.exe`.
- **Options:** right-click the snowflake icon in the system tray. On Windows 11 it may be hidden
  behind the `^` arrow next to the clock; drag it onto the taskbar to keep it handy.
  - Pause snowfall / Let it snow (or double-click the icon)
  - Snowfall: Light, Moderate, Heavy, Blizzard
  - Wind: Calm, Breezy, Gusty
  - Snow piles up on windows / on the taskbar
  - Pine trees: show them or not; on snowy windows too
  - Christmas lights on windows
  - Roll snowballs with the mouse pointer
  - Snow shoveler clears the taskbar, or call the snow shoveler now
  - Hide during full-screen apps (on by default, for games and videos)
  - Hide from screenshots & screen sharing
  - Shake all the snow off
  - Start with Windows
- **Stop:** tray icon → Exit, or run `Mundaiis.exe --exit`.
- **Shovel now:** run `Mundaiis.exe --shovel` while it's running.
- **Uninstall:** untick Start with Windows, Exit, and delete `Mundaiis.exe` (and the `%APPDATA%\Mundaiis`
  folder, which holds your settings).

The snow layer never takes focus, and takes clicks only on a pine tree (to pick it up): everything else
underneath works as usual.
Settings are saved in `%APPDATA%\Mundaiis\settings.ini`. If anything ever goes wrong, Mundaiis notes it in
`error.log` in the same folder and carries on.

## How it's built

`build.cmd` uses the C# compiler that ships with Windows (.NET Framework 4.x) and closes a running
copy first, so you can rebuild while it snows. Rendering uses Direct2D on the GPU; at the default
snowfall the app keeps a few percent of one CPU core busy.

| File | What it does |
| --- | --- |
| `src/Program.cs` | Startup, tray menu, frame loop |
| `src/World.cs` | Flakes, finding windows, landing, shaking snow off |
| `src/Surface.cs` | One snow pile: drift shape, smoothing, drawing the pile |
| `src/Shoveler.cs` | The snow shoveler: its skeleton, poses and shovelling |
| `src/Pointer.cs` | The mouse pointer's outline, which snowflakes bump into and snowballs get pushed by |
| `src/Snowball.cs` | Snowballs: rolling one up, rolling it along and growing it, slumping, and its picture |
| `src/Lights.cs` | Christmas lights on windows: placing them on the corners and in between, their twinkle, and their pictures |
| `src/LightsArt.cs` | The Christmas lights as shapes, traced from `assets/textures-references/christmas-lights.png` (top-left corner), `christmas-lights-2.png` (top-right) and `christmas-lights-3.png` (in between) by `tools/trace-lights.cmd` |
| `src/PineTree.cs` | The pine tree: its picture, and the ledges along its branches that catch snow |
| `src/PineArt.cs` | The cartoon pine tree as shapes, traced from `assets/textures-references/pine-tree.png` by `tools/trace-tree.cmd` |
| `src/Overlay.cs` | The transparent click-through window and Direct2D drawing |
| `src/Art.cs` | Snowflake sprites and the icon |
| `src/Native.cs`, `src/Direct2D.cs` | Windows and Direct2D interop |

## License

MIT. See [LICENSE](LICENSE).
