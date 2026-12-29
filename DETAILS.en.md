[Русский](DETAILS.md) | [English](DETAILS.en.md)

[← Short overview](README.en.md) · [Русский](README.md)

# Ryadom — detailed documentation

A simple app for Windows and Android that transfers files and folders between devices over your local network — no cloud, accounts, or internet required.

[Download the latest release](https://github.com/yaxera/Ryadom-App/releases/latest) · [Source code](https://github.com/yaxera/Ryadom-App)

![Ryadom main window](docs/screenshot-main.png)

## Features

- **Local network discovery** — the app finds other running Ryadom instances on Windows and Android. Only devices that are currently online are listed; unavailable devices are hidden.
- **Device icons** — the Windows app distinguishes phones from computers: an Android device gets a smartphone icon, and a Windows device keeps the laptop icon.
- **Receive files from a phone via a browser** — Windows Settings can start a local server, after which a window with a QR code and the full link opens. The files you choose on the phone are saved to the computer's receive folder. The server button and status are also in the header next to the IP address; after closing, the QR window can be reopened by clicking the IP address, and clicking the link under the QR code copies it.
- **“What's new” window after an update** — after a new version is installed, the Windows app shows the list of changes once in the selected interface language. The same current-version history can be opened at any time with the “What's new?” button after the app name in the header.
- **Drag-and-drop sending** — drag files or folders into the window or choose them with buttons. Folder nesting is preserved.
- **Recipient selection** — computer cards with availability indicators; you can send only to a computer that is online.
- **Receive confirmation** — the recipient sees the sender, file list, and total size, then chooses **Accept** or **Decline**.
- **Trusted computers** — a checkbox in the incoming-transfer window or a switch in Settings. Files from a selected computer are accepted immediately without questions; trust can be revoked at any time.
- **Receive folder** — defaults to `Downloads\Ryadom` and can be changed in the main window and Settings. Every folder created by the app has a Latin name (`Ryadom`), so paths work the same on any language version of Windows.
- **Progress and cancellation** — percentage, progress bar, and completion time for sending and receiving; an active transfer can be canceled. During an active transfer a rounded status bar with the device and progress slides up from the bottom.
- **No overwrites** — when names collide, the new file gets a name like `Photo (1).jpg`, while the original remains untouched.
- **Integrity checks** — SHA-256 of every file is verified before saving. Corrupted data never reaches the receive folder, and temporary files are removed.
- **Local settings** — computer name, receive folder, device key, and trusted list stay only on this computer.
- **GitHub updates** — the app checks `yaxera/Ryadom-App` releases at startup and then at the chosen interval (360 minutes by default; the interval in minutes is changed in Settings). When a new version is available, an **Update** button appears in the main window. Clicking it opens a choice: **Always automatic** (download, verify SHA-256, install) or **Manual** (open the GitHub release). The choice is saved and can be changed in Settings.
- **System tray** — on close, the app asks whether to keep running in the tray or exit. The “Always minimize to tray when clicking X” checkbox turns off this prompt; the tray menu contains **Open Ryadom** / **Exit**. While in the tray, the app keeps receiving files.
- **“Retro Wave” sound notifications** — separate short cues for an incoming request, successful sending, and successful saving on the recipient's computer. Sounds can be turned off with a switch in Settings.
- **Smooth notifications** — messages about actions and modules fade and slide in and out: from the top on Windows, and in a shared bottom overlay across screens on Android.
- **Open files from transfer history** — file names in completed transfers become links: click a file and it opens in the default app. On Windows, long lists show the first six files and an **Open folder** link; on Android there is an **All files** button.
- **Two Windows interface languages** — Russian and English. On first launch the app opens in English and shows a language chooser: **English** or **Русский**. The choice is saved permanently and can be changed later in Settings. The Android interface remains Russian for now.
- **Android version** — sending, confirmation, trust, sounds, and tap-to-open files work on the phone too, with background operation and notifications. See [Android](#android) (documentation in Russian).

## Platform availability

| Platform | Format | What is available |
|---|---|---|
| Windows 10/11 | App | Full sending and receiving; receiving files from a phone via a browser |
| Android 11+ | App | Sending and receiving between Android and Windows (interface is still Russian) |
| iPhone / iPad | Web access | Sending files only, to a Windows computer with the local server running; there is no separate iOS app |

No app installation is needed on iPhone or iPad: on the Windows computer start the local server in **Settings → Receive from phone**, open the shown link in Safari, and choose files. Receiving files on iPhone and sending from iPhone to Android via the web are not supported yet.

## Quick start

1. Download a build from [GitHub Releases](https://github.com/yaxera/Ryadom-App/releases/latest): `Ryadom-1.7-win-x64.zip` or the standalone `Ryadom.exe` for Windows; for Android use `Ryadom-1.7.2-android.apk`.
2. Run `Ryadom.exe` on two or more computers on the same local network. No installer extraction is needed: `Ryadom.exe` is self-contained and does not require .NET to be installed.
3. On first launch Windows may ask for network access. Allow access for **private networks**.
4. Drag files or folders into the send area, choose the computer that appears, and click **Send**.
5. Confirm the transfer on the other computer. Optionally tick **Accept from this computer without confirmation**.

![Incoming transfer confirmation window](docs/screenshot-offer.png)

If the computers cannot see each other, run `Allow-Firewall.cmd` from the program folder (administrator rights required) or allow `Ryadom.exe` through Windows Firewall for private networks manually. Also check that the network is marked as private and client isolation is disabled on the router.

### Android

The APK targets Android 11 and newer (API 30+), architectures `arm64-v8a` and `x86_64`.

1. Download `Ryadom-1.7.2-android.apk` from the release, open it on the phone, and confirm installation (Android may ask to allow installation from this source).
2. Connect the phone and computer to the same Wi-Fi network and launch Ryadom on both. On first launch allow notifications — without them background status and requests are not visible while the app is minimized.
3. On the phone tap **Choose files** or **Choose folder**, select the computer under **Send to**, and tap **Send**. Confirm the transfer on the computer as usual.
4. Incoming files on Android are saved to **Downloads / Ryadom** (copies in public Downloads) and can be opened directly from the transfer card. Tap a file name to open it in the Android app assigned to that file type.
5. **Ryadom runs in the background** until you tap **Stop** in the notification or **Остановить приём и выйти** (Stop receiving and exit) in Settings. The app then stops receiving files until the next launch.

On Android the save folder is chosen anew for every accepted transfer: after tapping **Accept**, the Android system file picker opens, where you select a folder (create a new one such as `Ryadom` if needed). Android 11+ does not allow selecting the root of `Downloads` or internal storage itself — choose a folder inside it. Files are received and verified in the app's internal folder, then copied to the selected folder; afterwards they can be opened from the transfer card. Updates on Android are installed manually only: the app checks GitHub and shows a **Download** button that opens the release page; silent APK installation is not allowed without user confirmation.

## How it works

![Sending files with progress](docs/screenshot-progress.png)

Every app instance:

- generates a persistent ECDSA P-256 key; the device ID is the public-key fingerprint;
- broadcasts a UDP beacon to the local network every 2 seconds (port `47820`) and listens for the same beacons;
- accepts TCP connections on port `47821` (or a free port if it is busy, announced in the beacon);
- considers a computer offline after 8 seconds without beacons.

A transfer begins with a signed offer: sender, file list, sizes, and transfer ID. The recipient verifies the signature and that the public key matches the device ID. If the computer is not trusted, a confirmation window is shown; otherwise the transfer is accepted automatically. Files stream over TCP, the recipient periodically confirms progress, and after the last byte it verifies SHA-256 before moving files from a temporary folder into the receive folder.

Trust is bound to the device key (ID), not just its name or IP address. A trusted computer cannot be impersonated by choosing a matching name.

### Ports and firewall

| Purpose | Protocol | Port |
|---|---|---|
| Computer discovery | UDP broadcast packets | 47820 |
| File transfer | TCP | 47821 (fallback: any free port) |
| Phone upload via browser | TCP, HTTP | 47830 (fallback: any free port) |

Firewall rules in `Allow-Firewall.cmd` are created for `Ryadom.exe` on the “Private network” and “Domain” profiles. No rules are added for public networks.

These values are used by default if you do not change them. In Windows Settings open the collapsible **Advanced settings → Ports** section to change the UDP discovery port, the TCP transfer port, and the phone server port (1024 to 65535; the phone server port must not match the transfer port). After saving, click the **Restart** button that appears — the new ports apply after the app restarts.

## Settings and trust

The gear icon in the upper-right corner opens Settings:

- **Computer name** — shown to other users. Saved by **Save** or **Done**.
- **Where to save files** — the receive folder; you can choose another folder and open it in File Explorer.
- **Trusted computers** — a list of discovered and already trusted computers with switches. An enabled switch means files from that computer are accepted automatically; disabling it immediately returns to the confirmation prompt.
- **Advanced settings** — a collapsible section (collapsed by default) containing the update check interval and ports: optional UDP discovery, TCP transfer, and phone server fields with default values.

A computer can also be trusted without an incoming transfer, using its switch in Settings. If a computer is currently offline, it remains in the trusted list and can send files automatically when it returns.

## Receiving files from a phone

In the Windows app open **Settings → Receive from phone** and click **Start server**. Starting the server opens a window with a QR code and the full link like `http://192.168.x.x:47830/?t=…` below it. Scan the QR code with the phone camera or open the link in the browser (Chrome on Android, Safari on iPhone) on the same network, choose one or several files, and click **Send files**. Clicking the link under the QR code copies it to the clipboard. Settings also retains the **Copy link** button.

The same server can be started and stopped with the button in the main-window header next to the IP address. It shows the status **Server off** or **Server on**; hovering over the button of a running server shows a tooltip with the link and a **Copy link** button. Starting the server from the header or from Settings opens the QR window. After closing it, click the IP address in the header to reopen it.

- Files are saved to the current receive folder; if names collide, a suffix `(1)`, `(2)`, etc. is added.
- The link contains a random token and works while the server is running. After the transfer click **Stop server**. A full exit from the app stops the server.
- The default port is `47830`; if it is busy, a free port is chosen. The firewall rule for `Ryadom.exe` allows this traffic; on first launch allow access for private networks (or run `Allow-Firewall.cmd`).
- The connection is not encrypted (HTTP), so use it only on a trusted local network and do not give the link to strangers.
- Phones upload individual files, not folders. Nested folders are supported by the native Android↔Windows protocol, not by browser upload.

## Interface language

![First-run language chooser](docs/screenshot-language.png)

- **First launch.** The app opens in English and shows a choice: **English** or **Русский**. After choosing, the language is saved permanently in the profile settings and is not asked again.
- **Changing language.** Settings has an “Interface language” section with two options. After a change the app restarts automatically and opens in the selected language. When choosing Russian for the first time, the restart happens immediately after clicking.
- **What is translated.** The entire Windows interface: main window, transfer cards and statuses, incoming request, settings, notifications, close and update dialogs, tray, as well as protocol and error messages. The English interface uses the same data and settings; switching language does not change the device name, history, or trusted computers.
- **Android** remains in Russian for now.
- **English paths.** Every folder created by the app has a Latin name: `%USERPROFILE%\Downloads\Ryadom`, `%LOCALAPPDATA%\Ryadom`, and the temporary folder `ryadom-temp`. If the legacy receive folder `Downloads\Рядом` is found during an update, the app moves it to `Downloads\Ryadom`; old files are not deleted if a name conflict occurs.

## Updates and tray

The app queries the public GitHub API at startup (after 1.5 seconds) and then at the chosen interval; by default every 360 minutes (6 hours). Numeric versions from tags are compared; an untagged build or an older version is not considered an update. If GitHub is unavailable, the app keeps working normally, and the check result is visible in Settings.

**Versions and beta channels.** Stable major releases are denoted `1.x` (for example, `1.6`, `1.7`). Beta versions are denoted `1.x.x` (for example, `1.6.1`, `1.6.2`) and are published on GitHub as **pre-release** with “бета” / “beta” in the title and description. In the normal channel the app uses `releases/latest` and does not offer pre-releases. If **Download beta versions** is enabled in Advanced settings, the app requests the releases list `releases?per_page=100`, includes pre-releases, and selects the newest version. The switch is off by default — main `1.x` versions only. Enabling the beta channel automatically reschedules the update check.

**Four-part update lookup.** Versions 1.5.8 and earlier cannot compare four-part tags (`v1.5.8.1`, `v1.5.8.2`) — they drop the last component and do not see such updates. They will see stable `v1.6` as a normal update; if you are on 1.5.8.x and do not see 1.5.8.2, simply install 1.6.0. Starting with 1.5.8.1, four-part update checking works.

![Update and closing behavior settings](docs/screenshot-updates.png)

- **Check interval.** In Windows Settings, the collapsible Advanced settings section lets you set how often to check for updates in minutes: a whole number from 1 to 10080. The default is 360 minutes; the value is saved in `config.json` and is applied to the scheduler immediately after saving.
- **Beta versions.** The same Advanced settings section has a **Download beta versions** switch. Off — only main stable `1.x` versions are checked. On — beta versions `1.x.x` published as pre-release are also considered. The setting is saved in `config.json` and applied immediately.

- **Three update modes.** Settings → Updates and the “Update available” window offer three options.
- **Manual — GitHub only (default).** When a new version is released, the main window shows an **Update** button. The choice window saves the selected mode; the Manual option opens the latest GitHub release page, where you download and replace the file manually.
- **On button — download in advance, install by clicking “Update now”.** The app downloads `Ryadom.exe` from the release and verifies SHA-256 (from `SHA256SUMS.txt` or the GitHub asset digest) automatically, but does not install the update by itself. An **Update now** button appears in the main window; clicking it restarts the app and installs the update when there are no active transfers or selected files.
- **Always automatic — without a button.** The app downloads, verifies, and installs the update automatically. An automatic restart happens only when there are no active transfers, selected files, or open dialogs in the main window; otherwise the update waits and installs after these finish. While the app is hidden in tray it does not restart itself — you can return to the window and click **Restart**.
- **Changing mode.** The choice window saves its decision in Settings (the **Updates** section). There you can switch between **Manual**, **On button**, and **Always automatic** at any time. Switching to On button or Always automatic immediately starts downloading a found update; switching to Manual cancels an active download, while the update remains available through **Update**.
- **Installation.** A temporary copy of the app waits for the old process to exit, copies the verified EXE next to the target file, and atomically replaces `Ryadom.exe`. Automatic installation works only for a published single-file build and only if the app folder is writable; otherwise the **GitHub** button remains for manual updates.
- **Tray.** Clicking the close (X) button without the checkbox shows “Close the Ryadom window?” with **Keep in tray** or **Exit the app**. The “Always minimize to tray when clicking X” setting is saved and also available in Settings. Clicking the tray icon or launching the app again opens the window. To exit completely, use the tray icon menu.

![Close window prompt](docs/screenshot-tray.png)

A main stable release must use a tag like `v1.7`, be published (not a draft or pre-release), and contain the assets `Ryadom.exe`, `Ryadom-<version>-win-x64.zip`, `Ryadom-<version>-android.apk`, and `SHA256SUMS.txt`. Windows and Android 1.7 builds are prepared; publishing happens only after separate approval. A beta release `1.x.x` is published with the **pre-release** flag and “бета” / “beta” in its title and description; it does not become `latest`. Every release description is published in two languages: Russian first (the base language), then English, with language switch links at the top. The release description lists what was actually done and changed. For 1.5.8.1 and 1.5.8.2 “Minor changes” was used at the user's request; starting with 1.6, actual changes are listed again in both main and beta releases.

![Update installation method chooser](docs/screenshot-update-choice.png)

## “What's new” window after an update

After installing a new version, the Windows app shows a **What's new** window once with the changes in that version. The text comes from the embedded changelog: for Russian, the current-version section of `CHANGELOG.md`; for English, `CHANGELOG.en.md`. The window language matches the selected interface language. It is not shown on a fresh new install; when an existing profile is updated, it appears once, after which the version is remembered in `config.json`. The same current-version history can be opened manually with the **What's new?** button after the app name in the header.

## Sounds and opening files

`assets/sounds` contains three original short WAV cues from the **“Retro Wave”** pack embedded in the Windows and Android apps:

| Event | Sound |
|---|---|
| Incoming transfer request (confirmation window) | `request.wav` — a soft ascending C5–E5–G5 arpeggio on a vibrato synth |
| Files successfully delivered to the recipient's computer | `sent.wav` — a short bright G5–C6 rise |
| Files successfully received and saved | `received.wav` — a calm E5–C5 descending answer |

The request sound plays once per incoming request. The completion sound plays once per transfer when it reaches Delivered / Saved. If the app is minimized to tray, sounds keep working; when a transfer request arrives, the confirmation window opens automatically. The **Sound notifications** switch is in Settings and is enabled by default. If an audio device is unavailable, file transfers are not interrupted.

In a completed transfer card, file names appear as links under the status. Clicking a file opens it through `Process.Start(..., UseShellExecute = true)` in the app assigned by Windows for that file type. Incoming transfers use their actual paths after name conflicts are resolved (`Photo (1).jpg`); outgoing transfers use the original files. If a file was moved or deleted, the app shows a warning. Transfers with more than six files show the first six links, the number of remaining files, and an **Open folder** button.

## Where data is stored

- Settings, device key, and trusted list: `%LOCALAPPDATA%\Ryadom\config.json`.
- Incoming files: `%USERPROFILE%\Downloads\Ryadom` (or a folder you choose).
- Downloaded updates and the temporary installer: `%LOCALAPPDATA%\Ryadom\updates`.
- Transfer history and interim UI state live until the app closes; temporary files of unfinished transfers are removed immediately after an error or cancellation.
- The app creates no autostart entries and installs no services.

## Limitations and security

- Windows 10/11 x64 and Android 11+ (see Android above). The Windows interface is available in Russian and English; the Android interface is still Russian-only.
- Transfers go directly over the local network **without encryption**. Do not use the app for confidential data on public or untrusted networks. Trust protects against sender impersonation, but not against network traffic sniffing.
- There is no resume after a connection loss and no bandwidth limiting. The app must be open or minimized to tray; after a full exit, receiving files is unavailable.
- Automatic updates do not run from a debug build or when the folder containing `Ryadom.exe` is not writable. If download or SHA-256 verification fails, retry or download the release manually.
- At most 20,000 files per transfer. Empty folders, hidden and system files, and reparse points are not transferred.
- On cancellation or an error on the recipient side, partially written files are not saved. On the sender side, cancellation immediately marks the transfer canceled; the recipient sees that the sender interrupted the transfer.
- History of the last 60 transfers in the current session is not saved between launches. The list of recently seen offline computers also lives until restart (trusted devices are persisted).
- **Ryadom.Cast** for Yandex TV and the **Cast to TV** module are in alpha. Failures on some set-top boxes, firmware limitations, and unstable behavior are possible before a stable release.

## Building from source

Windows requires Windows 10/11 x64 and .NET SDK 8 or 9; the Windows app uses the `QRCoder` NuGet package to generate QR codes. Android additionally requires the .NET `android` workload, JDK 17, Android SDK 35, and the `Xamarin.AndroidX.Core` NuGet package.

```powershell
# Get the source
git clone https://github.com/yaxera/Ryadom-App.git
cd Ryadom-App

# Build and run the app from source
dotnet run --project .\src\Ryadom.App\Ryadom.App.csproj -c Release

# Run integration tests (12 scenarios)
dotnet run --project .\tests\Ryadom.IntegrationTests\Ryadom.IntegrationTests.csproj -c Release

# Publish the self-contained Ryadom.exe and build the ZIP
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Build and sign the Android APK
powershell -ExecutionPolicy Bypass -File .\build-android.ps1
```

`build.ps1` publishes a self-contained `win-x64` single-file build, copies the user guide and firewall script, and packs everything into `dist\Ryadom-1.7-win-x64.zip`. `-SkipTests` and `-NoZip` skip the corresponding steps. The `dist` folder is created locally and not stored in Git; ready files are attached to the GitHub Release.

`build-android.ps1` builds `net9.0-android` and copies the signed APK to `dist\Ryadom-1.7.2-android.apk`. It expects Android SDK at `C:\Android\Sdk` and JDK at `C:\Android\jdk` (override with `-SdkDirectory` and `-JdkDirectory`). The signing key defaults to `%USERPROFILE%\.android\ryadom-release.keystore`, and the password is read from `RYADOM_ANDROID_KEYSTORE_PASSWORD` or from `ryadom-release-password.txt` next to the key. The private key and password are not part of the repository; without them the script builds a debug-signed APK suitable for testing only. Use the same key when installing updates over an existing version.

On every push to `main` and every pull request, GitHub Actions (`.github/workflows/build.yml`) builds the solution, runs the integration tests, and uploads the portable build as an artifact.

### Project structure

| Path | Purpose |
|---|---|
| [src/Ryadom.Core](src/Ryadom.Core) | Discovery, protocol, cryptography, send/receive, configuration |
| [src/Ryadom.App](src/Ryadom.App) | WPF interface: main window, incoming transfer, settings, localization |
| [src/Ryadom.Tray](src/Ryadom.Tray) | System tray icon and its menu (WinForms host) |
| [src/Ryadom.Android](src/Ryadom.Android) | Native Android interface on .NET for Android: activity, foreground service, sounds, file picker, settings |
| [tests/Ryadom.IntegrationTests](tests/Ryadom.IntegrationTests) | Console integration test suite |
| [tests/Ryadom.PeerFixture](tests/Ryadom.PeerFixture) | Headless peer for manual interface testing |
| [assets](assets) | Icon, logo, sounds |
| [packaging](packaging) | User guide and firewall script |
| `dist/` | Local ready build and archive (created by `build.ps1`, not in Git) |
| [build.ps1](build.ps1) | Build, tests, publishing, packaging |
| [build-android.ps1](build-android.ps1) | Build and signing of the Android APK |

### Documentation and localization

Russian is the base language for documentation and releases. [README.md](README.md) contains the concise essentials, while details and all capabilities are in [DETAILS.md](DETAILS.md). Full English translations: [README.en.md](README.en.md) and [DETAILS.en.md](DETAILS.en.md); language switch links are at the very top of the files. The changelog is duplicated too: [CHANGELOG.md](CHANGELOG.md) (Russian) and [CHANGELOG.en.md](CHANGELOG.en.md) (English). Every new GitHub Release description explains what was actually done, first in Russian, then in English, with switch links at the top. In the Windows app the base interface strings are Russian, while the English translation is applied through the embedded dictionary `src/Ryadom.App/LocalizationEnglish.json`; the Android interface is not translated yet.

### Protocol

The exchange uses binary frames: 4-byte big-endian length + UTF-8 JSON for control messages; file contents are sent as a raw stream right after the offer is accepted. Control messages: `offer`, `accept`, `decline`, `progress`, `finish`, `complete`, `error`, `cancel`. Offers are signed with ECDSA P-256; in `finish` the sender sends the SHA-256 of every file, and the recipient compares them before moving files into the receive folder. Protocol version is 1.

## Verification

The integration suite checks:

1. creation and persistence of the key/configuration;
2. discovery, renaming, and going offline;
3. the full transfer flow: confirmation, progress, nested folders, an empty file, Cyrillic names, name conflicts, and local file paths for click-to-open;
4. decline, remembering trust, automatic receiving, and revoking trust;
5. cancellation of waiting for consent and timeout;
6. path traversal and public-key substitution for a trusted device;
7. detection of corrupted data;
8. cancellation by the recipient with sender notification and cleanup of temporary files;
9. persistence of update-mode and tray settings, and the language setting;
10. GitHub release checking, version comparison, and pre-release/404 handling;
11. update download with SHA-256 verification (including rejection on mismatch);
12. atomic replacement of the update EXE and absence of temporary files afterwards.

The UI was additionally checked in a real run: incoming offer, accepting with trust, automatic receive, decline, changing name and receive folder, trust switch, progress, cancellation, offline indicator, resizing and maximizing the window. For 1.1.0, the update mode switch, close prompt, always-to-tray checkbox, minimizing to tray, restoring the window by launching again, and full exit were checked manually. For 1.2.0, sound resources on request and completion, the sound switch, and opening incoming and outgoing files by click in the default Windows app were checked. For 1.3.0, on a temporary release we checked the update chooser on clicking Update, saving Manual with GitHub opened, Always automatic starting the download, and changing the mode in Settings. For 1.4.0, the Android version was built and signed with a separate release key; its manifest, embedded resources, and shared-with-Windows `Ryadom.Core` were checked (12 integration tests). Launching the APK on a physical device or emulator was not checked in this environment: no Android device was connected, and software x86_64 emulation without hardware virtualization did not boot.

For 1.5.0, we manually checked a fresh-profile first launch in English with the language chooser; persistent storage of the choice; choosing Russian in the first window with automatic restart; switching language in Settings both ways; complete absence of Russian strings in the main window, Settings, close prompt, incoming request, and transfer cards in English; correct updates of bound data (status “Waiting for your response” changes to “Saved to …” after accepting) after localization; English Maximize/Restore captions; and the receive path `Downloads\Ryadom`. Core automated tests (12 scenarios) were extended to verify the default language, saving it, and the Latin receive path.

For 1.5.1, the Android version was rebuilt and signed: it adds save-folder selection on accept through the SAF picker and fixes UDP discovery startup on Android. Compilation, signature, and manifest were checked; running on a physical Android device is still unavailable in this environment, so the fixes on a specific phone require user verification.

For 1.5.2, the Android version was rebuilt and signed: the incorrect free-space check against the system partition was removed, the SAF folder is chosen anew on every accepted transfer, and unicast hello probes across the Wi-Fi subnet plus more resilient UDP receiving were added. Core automated tests: 12/12; the APK was checked by signature, manifest, and version. Running on a real Android device is unavailable in this environment, so final verification is on the user's phone.

For 1.5.3, a fallback TCP `discover`/`discover-reply` search and device-type reporting were added; the Windows app now shows a smartphone icon for an Android device. Core automated tests: 12/12; the `discover` TCP reply on the Windows build and the signed APK build were checked locally. Running on a real Android device is still unavailable in this environment.

For 1.5.4, the Android main-screen layout was fixed: the device list, file selection, and transfers section are now visible, and the recipients header has a “Find devices” button. Core automated tests: 12/12; the APK is built and signed; running on a real Android device is unavailable in this environment.

For 1.5.5, the local phone upload server, its English and Russian pages, uploads with Cyrillic names, name-conflict and path-traversal protection, rejection of a wrong token, the main-window notice, and the What's New window in both languages were checked: it appears once after an update and is not shown again. Core automated tests: 12/12.

For 1.5.6, the What's new? button and the current-version window it opens, starting the local server from the header and the status change Server off → Server on, saving a 45-minute update check interval, rejection of a phone server port equal to the transfer port, saving ports 47920/47921/47930, and the Restart button appearing were checked. Core automated tests: 12/12.

For 1.5.7, checked: the hint shown when clicking the IP address before starting the server, copying the correct browser link by clicking the IP after starting the server, the collapsible Advanced settings section (collapsed by default; inside are the update check interval and ports with defaults 360 minutes, 47820, 47821, 47830), and the platform availability table in README. Core automated tests: 12/12.

For 1.5.8, checked: automatic opening of the QR code window when starting the server from the header and from Settings, the full link shown under the QR code, copying that link by clicking it (the clipboard was restored after the check), reopening the window by clicking the IP address after closing, and keeping the server running. Core automated tests: 12/12.

For 1.5.8.1, the three update modes were checked against a local test release API: the chooser with three options, selecting On button, automatic download and SHA-256 verification with an Update now button appearing and no automatic installation, saving the `promptToInstall` mode in `config.json`, three options in Settings, and switching back to Manual with the Update button and the GitHub link. Parsing and displaying the four-part version `1.5.8.1` were also checked. Core automated tests: 12/12.

For 1.5.8.2, real update checking via the GitHub API was verified: installed version 1.5.8.1 finds 1.5.8.2 and shows the update banner, while installed 1.5.8 reports “The latest version is installed” because its old parser drops the fourth component. Moving from 1.5.8 and earlier requires a one-time manual installation of 1.5.8.2; after that, update checking works. Core automated tests: 12/12.

For 1.6, both channels were verified against a test releases API: with the Download beta versions switch off, stable 1.6 is not offered as an update over 1.6; after enabling the switch in Advanced settings, the app finds pre-release 1.6.1 and shows the update banner. The setting is saved in `config.json` (`includeBetaUpdates: true`). Core automated tests: 12/12; stable `1.6` and beta `1.6.1` version formatting and the releases-list request for the beta channel were checked. With the real GitHub API, installed 1.5.8.2 and 1.5.8 were verified to find stable 1.6; the old 1.5.8 displays it as 1.6.0.

## License

The project is distributed under the [MIT](LICENSE) license.
