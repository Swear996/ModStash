<p align="center"><img src="logo.svg" width="96" alt=""></p>

# ModStash – Mod Manager for SPT

A Windows mod manager for **SPT (Single Player Tarkov)** with built-in browsing and installing from
[sp-mod.com](https://sp-mod.com) (SPT Forge public API). Works with SPT 4.1 and 5.0.

- Browse, install, update and uninstall mods and addons; client and server parts go to the right folders
- Enable / disable without deleting, profiles for different mod sets, full undo history with backups
- Looks for mod updates by itself while it is open and downloads the file made for your SPT version
- Problem check: missing dependencies, broken asset bundles, wrong folder layout, mods made for another SPT version, mods that crashed (from the logs)
- Config editor for BepInEx `.cfg` and JSON settings files, support package, themes, self-update from GitHub releases
- Optional [browser extension](#browser-extension-optional): **mod pictures in ModStash**, Install buttons and Installed / Update marks right on sp-mod.com

> **3.8.12 is the last version of ModStash.** It keeps working as it is. New features only come to the [launcher](https://github.com/Swear996/TushonkaLauncher), which has ModStash built in.

## Screenshots

Mod pictures need the [browser extension](#browser-extension-optional). Without it, mods show a coloured tile with their initials.
You can also give installed mods a picture of your own.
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

For Chrome, Edge and Brave. It connects sp-mod.com with ModStash; ModStash has to be running.

**What it does**
- **Mod pictures in ModStash** – see below
- **Install** and **Update** buttons on sp-mod.com: one click and ModStash installs the mod
- **Installed** / **Update** marks on the mods you have, and a number on the extension icon when updates are waiting

### Mod pictures

sp-mod.com does not let programs load its mod pictures, so ModStash alone can only show coloured tiles with initials.
The extension solves this while you browse the site as usual:

1. You open a page on sp-mod.com, for example the mod list. Your browser shows the pictures as always.
2. The extension takes a screenshot of that tab, cuts the mod pictures out of it and hands them to ModStash.
3. ModStash keeps them on your PC and shows them from then on, also without the browser.

Good to know:
- Only pictures you have seen on the site can appear in ModStash. Mods you never scrolled past keep their tile.
- To get many at once, open a list page, click the extension icon and choose **Get all pictures on this page**. It scrolls through the page once. Keep the tab in front.
- A picture looks wrong or cut off? Open its page and choose **Retake**.
- Nothing extra is downloaded from sp-mod.com. Each picture is taken once.

### Install the extension

1. Unzip the release and put the `ModStash-Extension` folder where it can stay.
2. Open `chrome://extensions` (Edge: `edge://extensions`, Brave: `brave://extensions`) and turn on **Developer mode**.
3. Click **Load unpacked** and choose the `ModStash-Extension` folder.
4. Start ModStash and reload sp-mod.com.

**Updating:** ModStash's own update button only replaces `ModStash.exe`. For a new extension, copy the new files over the old
folder and click the reload arrow on `chrome://extensions`.

### Privacy

The extension sends data only to ModStash on your own PC (`localhost`), never to the internet.
Your browser will say that it can "read and change all your data on all websites". Browsers require this permission for
screenshots of a tab. The extension uses it only on sp-mod.com, only while that tab is in front, and throws the rest of the screenshot away.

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
<!-- ModStash 3.8.12 -->
