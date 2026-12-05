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

Grab `DriverPilot.exe` from the [Releases](https://github.com/Vavoss123/DriverPilot/releases) page. It's a single file and doesn't need anything installed.

Windows will probably show a blue "Windows protected your PC" screen the first time since the exe isn't signed. Click **More info → Run anyway**.

## Building it yourself

You need Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
git clone https://github.com/Vavoss123/DriverPilot.git
cd DriverPilot
dotnet run
```

To build the single-file exe:

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

## Good to know

- Most things work without admin. Installing drivers, system-wide tweaks and restore points need admin, and the app asks to restart itself elevated when you need it (or hit "Run as administrator" in the sidebar).
- Some tweaks (file extensions, Bing, right-click menu) need Explorer restarted to show up. There's a button for that on the Tweaks tab.
- Ultimate Performance is great on a desktop but eats battery on a laptop.
- Turning off hibernation also turns off Fast Startup.
- Settings and tweak backups live in `%AppData%\DriverPilot`.

## Built with

C# / WPF on .NET 8, [WPF UI](https://github.com/lepoco/wpfui) for the Windows 11 look. Hardware info comes from WMI and driver updates come from the Windows Update Agent API.

## License

MIT, do whatever you want with it.
