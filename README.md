# Loop for Windows

Keyboard-driven window management for Windows, inspired by [Loop](https://github.com/MrKai77/Loop) for macOS.
Hold a trigger key combo, press a direction, and let go: the focused window snaps into place.

## Installing

Download `LoopForWindows-Setup-<version>.exe` from the releases page and run it. It installs for your
user only (no administrator rights needed) into `%LOCALAPPDATA%\Programs\Loop for Windows`, adds Start
menu entries, and can start Loop when you sign in. Loop lives in the notification area; uninstall it from
*Settings > Apps*. Your settings are kept, so reinstalling keeps your preferences.

The installer bundles the .NET runtime, so nothing else needs to be installed (that's why it's ~65 MB).

## Usage

Hold **Ctrl + Win + Alt** (the trigger; configurable) and press:

| Keys | Result |
|---|---|
| ← / → / ↑ / ↓ | Left / right / top / bottom half |
| Two perpendicular arrows (e.g. ↑ + ←) | That corner (top-left) |
| ← + →, or ↑ + ↓ | Center (keeps current size) |
| All four arrows | Corner-sized window, centered |
| Enter | Maximize / restore, exactly like the window's own maximize button |
| C | Center (keeps current size) |
| M | Minimize |
| Backspace | Undo the last action (including a minimize); press again to go further back |
| ] / [ | Move to the next / previous display |
| 1 – 9 | Move to display *n* (numbered left to right, then top to bottom) |
| Esc | Cancel (while the trigger is held) |

**Preview, then apply.** While you hold the trigger, a translucent preview shows where the window will
go, and the window doesn't move until you release the trigger. Everything combines inside one hold:
press ← three times to step through sizes, or press ] and then ← for the left half of the next display.
Esc cancels. If you prefer the window to move on every key press, choose *Move instantly* in settings.

**Cycling.** While holding the trigger, press the same layout again to cycle its size: ½ → ⅓ → ⅔ → ½
(configurable). Halves cycle along their axis; corners and the centered corner size cycle their width.
Every new press of the trigger starts over at the first size, so trigger + → always gives the right half.

**Chords.** Arrows pressed within 60 ms of each other count as one chord (configurable). Keys also
combine while held: press ← and then ↑ (keeping ← held) to go from the left half to the top-left corner.

**Displays.** Moving a window to another display keeps its layout: a left third stays a left third,
a maximized window stays maximized on the new display (and restores there), and a free-floating window
keeps its relative position and size.

**Maximize.** Enter toggles Windows' real maximized state, the same as the maximize/restore button, so
the app shows its restore icon and remembers its previous size. Arrow layouts on a maximized window start
from that previous size (← + → centers it at the size it had). Windows without a maximize button, such
as fixed-size dialogs, are stretched to fill the screen instead. Gaps don't apply to maximized windows.

**Animation.** Windows glide into place (about 180 ms, easing out), and the preview fades in and out
and glides between targets as you cycle sizes or build a chord. A new key press during a glide jumps it
to its end first. Loop skips the glide when it would look worse than a jump: when Windows' *Animation
effects* setting is off, for maximize/restore/minimize (Windows animates those itself), when a window
first has to come out of maximized or minimized, between displays with different scaling (the window
would rescale mid-flight), and for apps that repaint too slowly to keep up. Optionally, a ring at the
cursor lights up the direction you've chosen, like macOS Loop's radial menu.

**Undo.** Backspace takes back the last thing Loop did, to whichever window it did it to: a layout,
a maximize or restore, a display move, or a minimize (the window comes back and gets focus again).
Press it again to keep stepping back, up to 50 actions. It works right away, even in preview mode; if
a preview is showing, Backspace discards that preview first. While you keep holding the trigger, size
cycling picks up from where you undid to.

**Back to where it was.** To jump a window straight back to where it was before Loop first moved
it, however many layouts you've tried since, bind a key to *Back to where it was before Loop* in
settings (it has no default key). That includes going back to maximized if you had maximized it
yourself. Once you move a window by hand, that becomes the place to return to.

**Apps running as administrator.** Windows keeps normal apps from moving windows of apps that run as
administrator, and from even seeing keys while one has focus. To manage those too, turn on *Run as
administrator* in settings: Loop restarts and Windows asks for permission once. With *Start Loop when I
sign in* also on, Loop then starts through Task Scheduler with administrator rights, without asking at
every sign-in. Turning it off restarts Loop normally and removes the scheduled task.

Without the trigger, every key behaves normally.

## Mouse

Turn on the mouse trigger in settings (*Mouse > Open the menu with*) to snap windows with the mouse, like
macOS Loop's radial menu. **Double-click the middle button** (press the scroll wheel twice quickly) over a
window, and a ring appears at the cursor:

- **Drag:** keep the second press held, move toward a direction, and let go: the window under the
  cursor snaps to that half or corner. The preview shows where it will go before you let go.
- **Click:** let go without moving and the menu stays open; move to a direction and click.
- **The middle** maximizes (a window that's already maximized stays that way). While dragging, it counts only once you
  have moved out and come back, so a quick double-click doesn't maximize.
- **Scroll** to cycle the chosen layout's size (½ → ⅓ → ⅔), like pressing its arrow again.
- **Right-click** or **Esc** cancels.

Loop has to wait a moment after a middle click to see whether a second press follows, so a single
middle click (opening a link in a new tab, closing a tab) reaches apps up to the double-click speed later
(200 ms by default, adjustable). Middle-button drags (panning) start as soon as you move. If you'd rather
not have that delay, open the menu with the back or forward side button instead: a single press opens it.

To use the menu with the keyboard trigger too, turn on *Behavior > Show the radial menu while the trigger
is held*. Then hold the trigger, move the mouse toward a direction, and let go of the trigger to snap the
focused window (clicking applies it right away). The arrow keys still work while the menu is open, and you
can switch back and forth: an arrow overrides what the mouse chose, and moving the mouse into another
direction overrides the arrow. Whichever you used last is applied when you let go.

## Settings

Right-click the tray icon and choose **Settings…** (or double-click the icon). You can change:

- the **trigger** modifiers (any combination of Ctrl, Win, Alt, Shift)
- **preview and apply on release**, or **move instantly**; show or hide the preview, and its color
- **show the radial menu while the trigger is held**, to choose a direction with the mouse
- **cycle sizes** (e.g. `1/2, 1/3, 2/3`), the **gap** between windows, and the **chord window**
- the key for **every action**: click it and press the new key (the window has an action for each half,
  corner, display, and so on, not just the defaults above)
- **animation**: window glides and preview animation on/off, duration, easing, and the direction indicator
- the **mouse trigger** for the radial menu (off, middle double-click, or a side button) and the double-click speed
- **excluded apps**, by process name (e.g. `notepad`)
- **start at sign-in**, and **run as administrator**

Changes apply as soon as you save. Settings live in `%APPDATA%\LoopForWindows\settings.json`. If that
file is broken, Loop starts with the defaults and says why in a tray notification.

## Building

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11.

```powershell
dotnet build
dotnet test                              # unit tests (pure logic, no UI)
dotnet run --project src/Loop.App        # start Loop (tray icon); add -- --settings to open settings
.\tests\smoke\Invoke-SmokeTest.ps1       # end-to-end check against a real window (steals focus ~1 min)
.\tests\gpu\Test-GpuFootprint.ps1       # checks Loop holds nothing on any GPU (see "Notes on hybrid graphics")
.\installer\build.ps1                    # tests, self-contained publish, installer -> artifacts\
```

The installer needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).
The version lives in `Directory.Build.props`. To release, set it, then push a matching tag (e.g. `v0.7.0`):
the *Release* workflow builds the installer and attaches it to a draft GitHub release for you to publish.
The app icon is drawn by `tools\New-LoopIcon.ps1`.

Environment variables:
- `LOOP_SETTINGS`: use a different settings file (the smoke test uses this so it never touches yours).
- `LOOP_LOG`: a file path to log every window action and its geometry (never key presses).

## Project layout

| Project | Purpose |
|---|---|
| `src/Loop.Core` | Pure logic: key state machine, mouse-menu state machine, chords, layout math and gaps, size cycling, gesture and preview planning, display ordering, placement planning, easing and animation policy, settings and their JSON format. No Win32. |
| `src/Loop.Platform` | Win32 interop: low-level keyboard and mouse hooks (on their own thread), input injection, window and monitor APIs, the window animator, startup registration, and the service that wires them together. |
| `src/Loop.App` | WPF app: tray icon, preview overlay and direction indicator (CPU-drawn layered windows), settings window (in its own short-lived process), single instance, Per-Monitor V2 DPI manifest. |
| `tests/Loop.Core.Tests` | xUnit tests for everything in Core. |
| `tests/smoke` | End-to-end smoke test using SendInput against a throwaway DPI-unaware window. |
| `tests/gpu` | Checks the Loop process never holds a Direct3D device, a GPU driver or the D3D9 runtime. |
| `installer` | Inno Setup script and the build script that publishes Loop and makes the installer. |
| `tools` | The icon generator. |

**Threads.** The keyboard and mouse hooks share a dedicated thread that only pumps messages and decides
what each key or click means. Windows skips a low-level hook that doesn't answer quickly and passes the
input through, so the hooks must never wait behind UI work (rendering the preview, finishing an animation, a slow app's
`SetWindowPos`). Window moves and visuals run on the UI thread; animation frames run on a background
thread. With `LOOP_LOG` set, Loop logs whenever UI work waits more than 50 ms or takes more than 30 ms.

## Notes on mixed-DPI setups

A window's outer rectangle includes invisible resize borders, so a window snapped to a screen edge
pokes about 7px past it. When a monitor with a different scale sits past that edge, Windows' DPI
virtualization remaps the position of DPI-unaware windows (many older Win32 apps) using that monitor's
scale, and they land far off target. Loop avoids this by first moving the window with its right and
bottom edges pulled back inside the destination monitor, then growing it to full size without moving it
(see `PlacementPlanner`). If a different-DPI monitor sits directly *left of or above* the destination,
Loop relies on a second, corrective placement pass instead.

DPI-unaware windows on a fractionally scaled display (e.g. 125%) can end up 1px off when moved freely,
because Windows stores their size in scaled units. Loop's layouts (halves, corners, ...) are unaffected
on common resolutions.

## Roadmap

- [x] **Phase 0**: scaffold, tray, single instance, DPI awareness, CI
- [x] **Phase 1**: keyboard hook, halves/corners/maximize/center/minimize, invisible-border fix
- [x] **Phase 2**: chord grace period, size cycling (½, ⅓, ⅔), centering chords
- [x] **Phase 3**: multi-monitor (next/previous/numbered display, layout-preserving moves, mixed DPI, hotplug)
- [x] **Phase 4**: hold-to-preview overlay, apply on trigger release, Esc to cancel
- [x] **Phase 5**: settings UI (trigger, bindings, apply mode, preview, cycle sizes, gaps, exclusions, start at sign-in)
- [x] **Phase 6**: smooth transitions and animations (window glides, preview fades and glides,
  direction indicator, animation settings; keyboard hook moved to its own thread)
- [x] **Phase 7**: run as administrator (with an elevated startup task), undo to the previous position,
  app icon, installer, release workflow
- [x] **Phase 8**: mouse radial menu (middle double-click or a side button; drag or click to choose,
  scroll to cycle sizes), acting on the window under the cursor. The mouse hook is only installed while
  a mouse trigger is set.

## Notes on hybrid graphics

Laptops with integrated and discrete GPUs (NVIDIA Advanced Optimus and similar) can move the built-in
display from one GPU to the other while Windows runs. The driver refuses while a process holds Direct3D
state on the GPU it is leaving, notably any Direct3D 9 app, and Windows lists those processes under
"Applications blocking display mode change".

WPF renders with Direct3D 9. Once a process shows a WPF window, d3d9.dll and the GPU vendor's driver
stay loaded and a device stays open on the display's GPU until the process exits, even if the window is
hidden or closed and even with software rendering. So Loop's long-running process never renders WPF:
the preview and the direction indicator are drawn on the CPU (`ShapeRaster`) into layered windows
(`LayeredWindow`), animated by a DWM-paced `FrameTicker` rather than WPF's clock, and the settings window
runs in a separate process (`LoopForWindows.exe --settings-window <path>`) that exits when it closes.
`tests\gpu\Test-GpuFootprint.ps1` drives Loop through all of these and fails if the Loop process ever
loads a GPU driver or d3d9.dll, or opens a device on any GPU. It needs a real desktop and GPU, so it
can't run in CI or a container.
