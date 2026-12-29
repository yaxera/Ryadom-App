[Русский](README.md) | **English**

# Ryadom

A simple app for Windows and Android that transfers files and folders between devices over the local network — no cloud, accounts, or internet required.

[Download the latest release](https://github.com/yaxera/Ryadom-App/releases/latest) · [Details and all features](DETAILS.en.md) · [Подробности на русском](DETAILS.md)

![Ryadom main window](docs/screenshot-main.png)

> **Details and everything the app can do:** [DETAILS.en.md](DETAILS.en.md) — full description of features, settings, formats, ports, security, building, and verification. The complete Russian original is [DETAILS.md](DETAILS.md).

## Essentials

- **Windows 10/11 x64** — Russian and English interface; language choice on first launch.
- **Android 11+** (`arm64-v8a`, `x86_64`) — the interface is still Russian; the APK is installed manually.
- **New main screen** — only nearby devices: type, name, online status, trust lock, and clipboard badge. Devices that are currently unavailable are hidden from the list. The whole list is a drag-and-drop target (on Android, long-press a device). Transfer progress is shown inside the device row.
- **Device actions** — right-click on Windows and long-press on Android: Send files, Get clipboard, Add/Remove trusted, Details, and Send to all trusted devices.
- **Transfer history** — a separate screen opened by the clock icon: recent transfers, Repeat for outgoing ones, and Open folder for received ones. History persists between launches.
- **Smooth notifications and bottom transfer bar** — messages fade and slide in and out; active sending or receiving shows a rounded status bar at the bottom with the device, file count, and progress.
- **“Retro Wave” notification sounds** — three short cues for a request, sending, and receiving files.
- **First-run wizard** — welcome, name and receive folder, network visibility, optional features, and finish.
- **Advanced features (off by default)** — clipboard sync (text is sent only on request and is never written to disk), broadcast file sending to all trusted devices, and an SMB network folder. On Windows SMB is a separate downloadable module; it requires administrator rights and publishes `\\<computer>\Ryadom` through the built-in Windows SMB server.
- **Local network transfer** — Windows↔Windows and Windows↔Android: device selection, receive confirmation, trusted computers, sounds, opening files from history.
- **Receive from a phone via a link (Windows only)** — a local server in Settings → More settings → Receive from phone; starting the server opens a QR code window. Android or iPhone scans the code or opens the link in a browser and sends files.
- **Cast to TV (alpha)** — a separate **Ryadom.Cast** app for TVs with a Yandex set-top box (YaOS / Android TV) shows the screen with sound or plays video from a Windows computer or Android phone. On Windows the feature is installed as a separate alpha module; on Android it is available after enabling it in Settings (off by default).
- **Modules and features** — the **Modules ▾** drop-down in the Windows main window header lets you download and enable/disable the Cast to TV alpha module and the SMB network folder module, and toggle built-in features (clipboard, broadcast, phone receiving, network visibility).
- **Autonomy and security** — files go directly between devices; SHA-256 is verified before saving; no shared folder access is required.
- **GitHub updates** — three modes: manual GitHub-only installation, automatic download with installation by the Update now button, and fully automatic installation without a button; SHA-256 verification and a configurable check interval in minutes (in Settings → More settings → Advanced settings). After an update the Windows app shows a What's New window in the selected language; it can also be opened with the What's new? button in the Updates section.
- **Beta channel** — `1.x` versions (for example, `1.6`, `1.7`) are main stable releases, while `1.x.x` (for example, `1.6.1`, `1.6.2`) are beta versions marked as pre-release on GitHub. Advanced settings has a **Download beta versions** switch; it is off by default, so only stable versions are offered.

## Platform availability

| Platform | Format | What is available |
|---|---|---|
| Windows 10/11 | App | Full sending and receiving; receiving files from a phone via a browser |
| Android 11+ | App | Sending and receiving between Android and Windows (interface is still Russian) |
| iPhone / iPad | Web access | Sending files only, to a Windows computer with the local server running; there is no separate iOS app |

No app installation is needed on iPhone or iPad: on the Windows computer start the local server in **Settings → Receive from phone**, open the shown link in Safari, and choose files. Receiving files on iPhone and sending from iPhone to Android via the web are not supported yet.

## Quick start

**Windows**

1. Download `Ryadom-1.7-win-x64.zip` or `Ryadom.exe` from [Releases](https://github.com/yaxera/Ryadom-App/releases/latest).
2. Run the app on two or more devices on the same network — .NET does not need to be installed.
3. On first launch allow access for **private networks**, choose a language, and drag files into the window.
4. If devices cannot see each other, run `Allow-Firewall.cmd` (administrator rights required) or allow `Ryadom.exe` through Windows Firewall for private networks.

**Android**

1. Download and install `Ryadom-1.7.2-android.apk` (allow installation from this source).
2. Connect the phone and computer to the same Wi‑Fi network, launch the app, and allow notifications.
3. Long-press a device in the list and choose Send files to open the system file picker. Confirm the transfer on the computer; incoming files are saved to the chosen folder, and history is available via the clock icon.

## Receiving files from a phone

In the Windows app: **Settings → Receive from phone → Start server**. Starting the server opens a window with a QR code and the full link below it. Scan the code with an Android or iPhone camera or open the link in a browser, choose files, and tap Send files — they will be saved to the computer's receive folder. Clicking the link under the QR code copies it; after closing, the window can be reopened by clicking the IP address in the header. The link contains a random token and works while the server is running; stop the server after the transfer. Details and limitations are in [DETAILS.en.md](DETAILS.en.md#receiving-files-from-a-phone).

## Cast to TV (alpha)

- **Status:** the **Ryadom.Cast** app for Yandex TV and the **Cast to TV** module are in alpha. Failures on some set-top boxes and firmware limitations are possible; they will become stable in later releases.
- **TV (YaOS / Android TV):** install the separate `Ryadom.Cast-1.7.2.apk` and open the **Ryadom.Cast** app. It appears on the local network as a TV and waits for a cast. The APK contains both 32-bit and 64-bit ARM builds (`armeabi-v7a`, `arm64-v8a`) plus `x86`/`x86_64`.
- **Windows:** open **Modules ▾** in the main window header, press **Download** in the **Cast to TV** row, then enable the switch. The **Cast to TV** button then appears in the header. If `Ryadom-Cast.zip` is next to `Ryadom.exe`, the module is installed from that file; otherwise the app downloads it from the latest GitHub release (asset `Ryadom-Cast.zip`). The module can also be installed or removed in **Settings → Advanced features → Cast to TV** (including **Install from file**).
- **Android:** enable **Cast to TV** in **Settings → Advanced features** (off by default). The main screen then shows a Cast to TV card with **Show screen** and **Video** buttons. The same actions are available by long-pressing the TV in the device list.
- **How it works:** choose the TV and confirm the cast on the TV with the remote. Video is served over LAN HTTP in its original quality with sound and played by the TV's built-in player. Screen frames are sent in real time as JPEG (up to 1920×1080 on Windows and up to 1280 px on the long side on Android), and system sound is sent as PCM16. Screen audio requires updated senders (Windows 1.7, Android 1.7.2) and **Ryadom.Cast** 1.7.2; an older TV receives video only. The internet is not used.
- **Limitations:** **Ryadom.Cast** is a separate app (package `org.yaxera.ryadom.tv`); the ability to sideload APK files depends on the specific set-top box/TV. Video format support depends on the Android TV player. Android screen capture requires system confirmation and works while the notification service is active; for screen audio Android additionally asks for the “Record audio” permission (the microphone is not used) and captures system playback on Android 11+. Apps that disallow audio capture and DRM-protected audio may play without sound. On Windows, screen audio is captured through WASAPI loopback and is unavailable without an audio output device. Traffic is not encrypted — use a trusted network.

## Modules and features

The **Modules ▾** button in the Windows main window header opens a drop-down panel:

- **Modules.** Cast to TV (`Ryadom-Cast.zip`, alpha) and SMB network folder (`Ryadom-Smb.zip`). An uninstalled module shows a **Download** button; once installed, it shows an enable/disable switch. ZIP packages are looked for next to `Ryadom.exe` (in the `dist` folder), otherwise they are downloaded from the latest GitHub release; add both ZIP assets to a GitHub release for online download. Settings still offers reinstall, remove, and install-from-file.
- **Features.** Clipboard sync, broadcast, receive from phone, and Allow others to find me. These switches change the same settings as the Settings window.
- **SMB network folder.** The first time it is enabled, the app asks whether to keep the standard folder or choose another and requests administrator rights (UAC). Disabling removes the share and the firewall rule. This feature is unavailable without the installed SMB module.

## Language, updates, and data

- **Language:** the Windows app's first launch is in English with an **English / Русский** choice; the choice is saved and can be changed in Settings with an automatic restart. The Android interface is still Russian. More: [DETAILS.en.md](DETAILS.en.md#interface-language).
- **Updates:** the app checks GitHub releases at a configurable interval in minutes (360 by default); after installing a new version it shows a What's New window once in the selected language. Full mode descriptions: [DETAILS.en.md](DETAILS.en.md#updates-and-tray).
- **Data:** received files go to `Downloads\Ryadom` (or the chosen folder), settings to `%LOCALAPPDATA%\Ryadom\config.json`; every folder created by the app has a Latin name. The legacy `Downloads\Рядом` folder is migrated automatically.
- **Security:** transfer happens only over the local network; traffic is not encrypted, so use trusted networks. More: [DETAILS.en.md](DETAILS.en.md#limitations-and-security).

## Documentation

- [DETAILS.en.md](DETAILS.en.md) — detailed features, settings, protocol, ports, building, verification.
- [DETAILS.md](DETAILS.md) — the same in Russian.
- [CHANGELOG.en.md](CHANGELOG.en.md) · [CHANGELOG.md](CHANGELOG.md) — change history.
- [GitHub Releases](https://github.com/yaxera/Ryadom-App/releases/latest) — ready builds.
- [MIT License](LICENSE).

Every GitHub release lists what was actually done and changed.
