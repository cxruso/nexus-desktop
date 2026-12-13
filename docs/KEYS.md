# Nexus Desktop: keys and mouse

## Any time

| Keys | Does |
|---|---|
| **Ctrl + Alt + Shift + Space** | Enter or leave command mode (the room takes keyboard and mouse) |
| **Ctrl + Alt + Shift + Q** | Exit the app and return to the normal Windows desktop |

Use the **left** Alt key. On Nordic keyboards the right Alt key is AltGr, and these shortcuts don't register with it.
Both shortcuts can be changed in `room.json` (`input.commandHotkey`, `input.killHotkey`). The tray menu can also
pause the room or exit the app, and switch **Start with Windows** on or off (installed copy only; off at first).

## In command mode

| Keys | Does |
|---|---|
| **1** to **5** | Central command, Development, System monitoring, Entertainment, Archive |
| **Home** | Back to the default view |
| **Arrow keys** | Hold to turn smoothly (up to 80° a second) |
| **+** / **−** | Zoom in / out |
| **Ctrl+,** | Open the settings window |
| **Esc** | Leave command mode |

## Mouse (on the desktop or in command mode)

| Action | Does |
|---|---|
| Left-click a screen, icon or desk key | Activates it |
| Left or middle drag | Look around |
| Wheel | Zoom |

**Right-drag can't be used:** Explorer handles the right click on the desktop before the room sees it, so it opens
Explorer's context menu instead.

## On the command desk

| Control | Does |
|---|---|
| **Audio dial** (left of the keypad) | Click the middle to switch between headset and speakers; drag the ring for the volume. Uses SteelSeries Sonar if it runs (its master volume), otherwise the Windows volume |
| **Now-playing display** (Spotify) | Click or drag the timeline to jump in the track; drag the volume bar or use the wheel over the display for Spotify's volume |
| **Power key** | Opens Windows' own Shut Down dialog |

## Start-up

The app starts in desktop mode: the room is your wallpaper and the keyboard stays with your programs. To open command
mode on the main monitor at start instead, set `input.startInCommandMode` to `true` in `room.json` (programs that
start at the same time then open behind it).

## Settings window

Open it with **Ctrl+Alt+Shift+S** from anywhere, **Ctrl+,** in command mode, or **Settings…** in the tray menu. Pick a screen, then add apps, files,
folders or websites, rename them (double-click or F2), reorder, remove (Delete) or give them your own PNG icon.
**Save** writes `room.json` (the previous file is kept as `room.json.bak`) and reloads the room.

**Desk keys** (last entry on the left): set what each key does (an app, file, folder, website, a viewpoint or the
lights), pick its symbol from the asset pack's icon-*.png, rename it, swap it with its neighbour (Move up / down) or
clear it. The keys are listed in the order they sit on the desk's keypad: row by row from the far edge, left to right.

**Drawers 1–4** (the archive cabinet, top first): each is a link folder. Give it a name (Folder name…) and
links; in the room, click the drawer to open its list over the cabinet, click a link to open it. The × in the list's
corner closes it, and so does moving to another station.

**Window holograms** (Discord on the left of the window, Twitch on the right):
- click a title bar to fold the list up to its title line, again to open it;
- drag a title bar to move the list along the window;
- drag a bottom corner to resize it (a bigger list shows more rows).
- click a row to open it (the Discord message, or the Twitch channel) in your browser;
- click the line under the title when it says "Click here…" (connect Twitch, try again).
The room remembers where you left them.
