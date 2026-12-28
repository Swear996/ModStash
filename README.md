<p align="center"><img src="logo.svg" width="96" alt=""></p>

# ModStash – Mod Manager for SPT

A Windows mod manager for **SPT (Single Player Tarkov)** with built-in browsing and installing from
[sp-mod.com](https://sp-mod.com) (SPT Forge public API). Works with SPT 4.1 and 5.0.

- Browse, install, update and uninstall mods and addons; client and server parts go to the right folders
- Enable / disable without deleting, profiles for different mod sets, full undo history with backups
- Looks for mod updates by itself while it is open and downloads the file made for your SPT version
- Problem check: missing dependencies, broken asset bundles, wrong folder layout, mods made for another SPT version, mods that crashed (from the logs)
- Config editor for BepInEx `.cfg` and JSON settings files, support package, themes, self-update from GitHub releases
- Optional browser extension: Install buttons and Installed / Update marks right on sp-mod.com

## Screenshots

sp-mod.com no longer lets programs load its mod pictures, so mods show a coloured tile with their initials. You can give installed mods a picture of your own.
The Installed, Config editor and Settings pictures are from an earlier version.

**Browse sp-mod.com** – install, update and see dependencies right on the card
![Browse](docs/browse.png)

**Installed mods** – enable/disable, problem check, client/server folders, profiles
![Installed](docs/installed.png)

**Config editor** – BepInEx settings as a form, JSON as text, with backups
![Config editor](docs/config-editor.png)

**Settings** – game folder, themes, display size, backups
![Settings](docs/settings.png)

## Download

Get `ModStash-x.y.z.zip` from **[Releases](../../releases/latest)**, unzip it anywhere (ideally into your SPT folder) and run `ModStash.exe`.

**Requires** Windows 10/11 x64 and the **.NET 10 Desktop Runtime (x64)**:
https://dotnet.microsoft.com/download/dotnet/10.0 → ".NET Desktop Runtime 10.x".

## Browser extension (optional)

The release zip has a `ModStash-Extension` folder for Chrome, Edge and Brave. It adds an **Install** button to the mods on
sp-mod.com and marks the ones you have as **Installed** or **Update**. ModStash has to be running.

1. Open `chrome://extensions` (Edge: `edge://extensions`) and turn on **Developer mode**.
2. Click **Load unpacked** and choose the `ModStash-Extension` folder. Keep the folder where it is.

The extension only talks to ModStash on your own PC.

## Network access

ModStash talks to:
- `sp-mod.com` – mod list, versions, dependencies (public API, no account)
- the download hosts the mod authors use (GitHub, Google Drive, …) – only when you install something
- `api.github.com` – checks for a new ModStash release at start (can be switched off in Settings)

No personal data, statistics or telemetry are sent.

## Building

```
dotnet publish App/App.csproj -c Release -r win-x64 --self-contained false ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
```
Needs the .NET 10 SDK. The UI is plain HTML/JS/CSS in `Core/wwwroot` (embedded, shown in WebView2).
The browser extension is in `Extension`.

The C# files were restored from the finished 3.8.1 program, so most comments are missing for now.

## About this project

ModStash was written with heavy help from an AI coding assistant (Claude by Anthropic).

## License

MIT – see [LICENSE](LICENSE). Third-party parts: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
<!-- ModStash 3.8.5 -->
