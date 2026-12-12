# Nexus Desktop

A 3D sci-fi command room that replaces the Windows desktop wallpaper. The room is drawn behind your desktop icons
and windows on every monitor; one hotkey turns the main monitor into the room itself, where you look around, open
your apps, files and websites from screens and desk keys, and watch live system and media displays.

- Five stations: central command, development, system monitoring, entertainment, archive.
- Live displays: CPU, GPU (NVIDIA), memory, disk, network, and Spotify's now playing (with seek and volume).
- Desk keypad, audio dial (headset/speakers and volume, SteelSeries Sonar aware), power key.
- Optional feeds on the window glass: a Discord channel (through your own bot) and your followed live Twitch channels.
- Steps aside for fullscreen games and pauses when it can't be seen; **Ctrl+Alt+Shift+Q** always returns you to the
  normal Windows desktop.

Keys and mouse: [docs/KEYS.md](docs/KEYS.md).

## Requirements

- Windows 11 (built and tested on build 26300); Windows 10 2004 or newer may work but is untested.
- The Microsoft Edge WebView2 runtime (part of Windows 11).
- A dedicated graphics card is recommended. Tested on an RTX 3060 Ti at 1920×1080 (two monitors): idle in the room
  costs about 15 % GPU and 1.7 GB of graphics memory. GPU readouts need an NVIDIA card; elsewhere they show as
  unavailable.

## Install the ready-made build

1. From the [latest release](../../releases/latest), download `NexusDesktop-win-x64.zip`.
2. Unzip it to a folder of your own, for example `C:\NexusDesktop`.
3. Run `NexusDesktop.exe`. It brings its own .NET runtime; nothing is installed system-wide and no admin rights
   are needed.

The tray icon has the menu: settings, pause, **Start with Windows** (off at first) and exit.

To remove it: switch **Start with Windows** off in the tray menu, exit, and delete the folder. Your settings are in
`%APPDATA%\NexusDesktop` and `%LOCALAPPDATA%\NexusDesktop`; delete those too for a clean slate.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone <this repository>
cd <the clone>
# the room's 3D models and light maps are not in the repository: download NexusDesktop-assets.zip from the
# latest release and unzip it so that assets\command-manifest.json exists
dotnet build NexusDesktop.sln
dotnet run --project tests\NexusDesktop.Core.Tests   # the unit tests
```

- `tools\install.ps1` builds a Release copy with its own runtime and installs it into `C:\NexusDesktop`
  (`-Target` for elsewhere); `tools\uninstall.ps1` removes it and its start-with-Windows task.
  Run them with `powershell -ExecutionPolicy Bypass -File tools\install.ps1`.
- `tools\start-dev.cmd` runs the Debug build with its own settings in `devdata\` (never your real ones); put the
  assets in `devdata\data\assets` for it. Only one room runs per user, so exit the installed one first.

## Settings

The settings window (**Ctrl+Alt+Shift+S**, or the tray menu) edits screens, desk keys and drawers. Everything is
stored in `%APPDATA%\NexusDesktop\room.json`; the previous version is kept as `room.json.bak`.

Optional feeds, in `room.json` under `feeds`:
- **Discord:** `botConfigFile` points to a JSON file of your own bot that holds its token (`tokenField`, read only
  when needed and never copied), `channelId` is the channel to show. The bot must be in that server.
- **Twitch:** `clientId` of a Twitch application you register yourself (public client, device-code sign-in); then
  click the Twitch list in the room to sign in.

## License

No license has been chosen: all rights are reserved by the author. Ask before reusing or redistributing the code. The bundled three.js is MIT-licensed (`src/NexusDesktop.Host/renderer/vendor/three/LICENSE`).
