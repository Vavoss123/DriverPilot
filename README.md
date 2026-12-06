# DriverPilot

A Windows app that shows what's inside your PC, keeps your drivers up to date, and cleans up the stuff slowing it down.

It started as a driver checker because I was sick of Device Manager and sketchy "driver updater" sites. Then I wanted one place to also kill the junk running in the background, sort out startup apps and flip the usual Windows tweaks, without running a random script off the internet. So that's what this is.

## What's in it

**Dashboard**
Live CPU, memory, disk and uptime, plus a quick health check: driver updates, background apps you don't need, how many things start with Windows, junk files and which tweaks you've applied. There's a **Boost now** button that closes the background stuff in one go.

**My PC**
CPU, GPU, RAM, motherboard, BIOS, drives, network and audio on one screen. If you've got an NVIDIA, AMD or Intel GPU there's a link to their driver page too (they usually beat Windows Update by a bit).

**Drivers**
- Checks Windows Update for newer drivers for your hardware. Tick what you want and install. It makes a restore point first.
- Lists every driver you have with its version and date. Anything older than 3 years is highlighted.
- Sits in the tray and checks every few hours, and pops up a notification when something new shows up (only once per update).

**Optimize**
- **Background apps** – shows what's running and flags the stuff you probably don't need (Steam, Discord, Spotify, OneDrive, Teams, Widgets, launchers, browsers running with no windows open…). Windows processes and security software are never listed.
- **Startup apps** – turn things on or off the same way Task Manager does. Nothing gets uninstalled.
- **Tweaks** – privacy (telemetry, activity history, ad ID, tips and ads, Bing in Start), performance (background Store apps, Game DVR, Ultimate Performance power plan, unneeded services, hibernation) and Windows stuff (file extensions, "End task" on the taskbar, classic right-click menu, mouse acceleration, Widgets).
- **Clean up** – temp files, crash reports, thumbnail cache, DirectX and GPU shader caches, Recycle Bin.

Every tweak saves your original settings before it changes anything, so switching it off puts things back exactly how they were. There's also an "Undo all" button and a "Create restore point" button if you want to be extra safe.

## Download

Grab it from the [Releases](https://github.com/Vavoss123/DriverPilot/releases) page. It's a single file and doesn't need anything installed.

- `DriverPilot.exe` for pretty much every PC (64-bit Intel/AMD)
- `DriverPilot-arm64.exe` for ARM laptops (Snapdragon / Copilot+ PCs)
- `DriverPilot-x86.exe` for old 32-bit Windows 10

Not sure? Settings → System → About → "System type" tells you.

Windows will probably show a blue "Windows protected your PC" screen the first time since the exe isn't signed. Click **More info → Run anyway**.

## Updates

From 2.2.0 on, DriverPilot keeps itself up to date. Once a day it looks at the Releases page here, and if there's a newer version you'll see **Update available** in the sidebar. One click downloads it, checks it against the release's checksums and restarts on the new version. Your settings and tweaks stay as they are. It never updates without asking, and you can turn the daily check off in Settings.

What changed in each version is in [CHANGELOG.md](CHANGELOG.md).

## Will it run on my PC?

| | |
|---|---|
| Windows 11 | Yes |
| Windows 10 (version 1607 or newer) | Yes. Windows 11-only tweaks are hidden, and there's a Windows 10 one for the taskbar news feed instead |
| Windows 10 in S mode | No, S mode only runs Store apps |
| Windows 7 / 8 / 8.1 | No, .NET 8 doesn't support them |
| Work or school PCs | Maybe. A lot of them block unsigned apps, and driver updates may be managed by IT |

Things that can differ from PC to PC:

- **Antivirus** might be suspicious of an unsigned app that changes settings and closes programs. It's a false alarm, but some will quarantine it.
- **System Restore** is turned off on some PCs. If DriverPilot can't make a restore point before installing drivers it tells you and asks before going ahead.
- **Driver updates** only show what Windows Update has for your hardware. If your PC gets updates from a company server, there might be nothing listed.
- Anything that needs admin won't work on an account that isn't an administrator, unless someone types in an admin password when Windows asks.

## Building it yourself

You need Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
git clone https://github.com/Vavoss123/DriverPilot.git
cd DriverPilot
dotnet run --project src/DriverPilot
```

Run the tests (the one that talks to Windows Update is slow, so you can skip it):

```
dotnet test --filter "Category!=Online"
```

To build the single-file exe (swap `win-x64` for `win-arm64` or `win-x86` for the other versions):

```
dotnet publish src/DriverPilot -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
```

### Making a release

1. Add a section for the new version at the top of `CHANGELOG.md` (e.g. `## 2.3.0`) and bump `<Version>` in `src/DriverPilot/DriverPilot.csproj`.
2. Commit, then tag and push:

```
git tag v2.3.0
git push origin main v2.3.0
```

GitHub Actions runs the tests, builds the three exes and a `checksums.txt`, and publishes the release with the changelog section as the notes. Everyone running DriverPilot gets offered the update within a day.

The code is split into `Core` (registry, user/elevation and process helpers), `Services` (one per feature, no UI code) and the window, which is split into one file per page.

## Good to know

- Most things work without admin. Installing drivers, system-wide tweaks and restore points need admin, and the app asks to restart itself elevated when you need it (or hit "Run as administrator" in the sidebar).
- Some tweaks (file extensions, Bing, right-click menu) need Explorer restarted to show up. There's a button for that on the Tweaks tab.
- Ultimate Performance is great on a desktop but eats battery on a laptop.
- Turning off hibernation also turns off Fast Startup.
- Settings and tweak backups live in `%AppData%\DriverPilot`. If something goes wrong, details end up in `error.log` in the same folder.
- If you run it as a different admin account (the "type an admin password" kind of UAC prompt), it still changes things for your account, not the admin's.

## Built with

C# / WPF on .NET 8, [WPF UI](https://github.com/lepoco/wpfui) for the Windows 11 look. Hardware info comes from WMI and driver updates come from the Windows Update Agent API.

## License

MIT, do whatever you want with it.
