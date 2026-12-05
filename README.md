# DriverPilot

A small Windows app that shows what's inside your PC and tells you when there are driver updates for it.

I got tired of digging through Device Manager and random "driver updater" sites that want to install five toolbars, so I made my own. It only uses Windows Update for drivers, so everything it installs is signed and meant for your exact hardware.

## What it does

- **My PC** – CPU, GPU, RAM, motherboard, BIOS, drives, network and audio, all on one screen. If you have an NVIDIA, AMD or Intel GPU there's a button to that vendor's driver page too (they usually release before Windows Update gets them).
- **Driver updates** – checks Windows Update for drivers you don't have yet. Tick the ones you want and hit install. It tries to make a restore point first in case something goes wrong.
- **Installed drivers** – every driver on your system with version and date. Anything older than 3 years shows up in orange. There's a search box.
- **Notifications** – close the window and it sits in the tray, checking every few hours. You get a Windows notification when something new shows up (only once per update, it won't nag you).
- **Settings** – start with Windows, how often to check, notifications on/off.

## Running it

You need Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
git clone https://github.com/Vavoss123/DriverPilot.git
cd DriverPilot
dotnet run -c Release
```

Or build an exe:

```
dotnet publish -c Release -r win-x64 --self-contained false
```

## Notes

- Checking for updates works without admin. Installing drivers needs admin, so the app will ask to restart itself elevated when you click install.
- The first check can take a minute, that's just Windows Update being slow.
- Settings are saved in `%AppData%\DriverPilot\settings.json`.
- "Start with Windows" adds an entry under `HKCU\...\CurrentVersion\Run`. Untick it to remove it.

## Built with

C# / WPF on .NET 8. Hardware info comes from WMI, updates come from the Windows Update Agent API.

## License

MIT, do whatever you want with it.
