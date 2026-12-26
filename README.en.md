[Русский](README.md) | **English**

# Ryadom

A simple app for Windows and Android that transfers files and folders between devices over the local network — no cloud, accounts, or internet required.

[Download the latest release](https://github.com/yaxera/Ryadom-App/releases/latest) · [Details and all features](DETAILS.en.md) · [Подробности на русском](DETAILS.md)

![Ryadom main window](docs/screenshot-main.png)

> **Details and everything the app can do:** [DETAILS.en.md](DETAILS.en.md) — full description of features, settings, formats, ports, security, building, and verification. The complete Russian original is [DETAILS.md](DETAILS.md).

## Essentials

- **Windows 10/11 x64** — Russian and English interface; language choice on first launch.
- **Android 11+** (`arm64-v8a`, `x86_64`) — the interface is still Russian; the APK is installed manually.
- **Local network transfer** — Windows↔Windows and Windows↔Android: device selection, receive confirmation, trusted computers, sounds, opening files from history.
- **Receive from a phone via a link (Windows only)** — a local server in Settings and a start button with status in the header next to the IP; starting the server opens a QR code window. Android or iPhone scans the code or opens the link in a browser and sends files. A closed window can be reopened by clicking the IP address; clicking the full link under the QR code copies it.
- **Autonomy and security** — files go directly between devices; SHA-256 is verified before saving; no shared folder access is required.
- **GitHub updates** — three modes: manual GitHub-only installation, automatic download with installation by the Update now button, and fully automatic installation without a button; SHA-256 verification and a configurable check interval in minutes (in Advanced settings). After an update the Windows app shows a What's New window in the selected language; it can also be opened with the What's new? button in the header.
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

1. Download `Ryadom-1.6-win-x64.zip` or `Ryadom.exe` from [Releases](https://github.com/yaxera/Ryadom-App/releases/latest).
2. Run the app on two or more devices on the same network — .NET does not need to be installed.
3. On first launch allow access for **private networks**, choose a language, and drag files into the window.
4. If devices cannot see each other, run `Allow-Firewall.cmd` (administrator rights required) or allow `Ryadom.exe` through Windows Firewall for private networks.

**Android**

1. Download and install `Ryadom-1.5.5-android.apk` (allow installation from this source).
2. Connect the phone and computer to the same Wi‑Fi network, launch the app, and allow notifications.
3. Choose files or a folder, select a recipient, and tap Send; confirm the transfer on the computer. Incoming files are saved to Downloads / Ryadom and can be opened from the transfer card.

## Receiving files from a phone

In the Windows app: **Settings → Receive from phone → Start server**. Starting the server opens a window with a QR code and the full link below it. Scan the code with an Android or iPhone camera or open the link in a browser, choose files, and tap Send files — they will be saved to the computer's receive folder. Clicking the link under the QR code copies it; after closing, the window can be reopened by clicking the IP address in the header. The link contains a random token and works while the server is running; stop the server after the transfer. Details and limitations are in [DETAILS.en.md](DETAILS.en.md#receiving-files-from-a-phone).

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
