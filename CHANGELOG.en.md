[Русский](CHANGELOG.md) | **English**

# Changelog

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [1.7] — 2026-12-29

A major interface and logic update for Windows and Android: a lighter interface, downloadable modules, and new transfer features.

> **Alpha:** the **Ryadom.Cast** app for Yandex TV and the **Cast to TV** module are in alpha. Instability, incompatibility with some set-top boxes, and behavior changes before a stable release are possible.

### Added

- **New main screen** on Windows and Android: compact header with the name, Settings and History; a device list with type, name, online status, trust lock, clipboard badge, and in-row transfer progress. The empty state reads “Devices will appear here”.
- **Lighter interface:** less visual clutter, fewer unnecessary blocks, and more focus on the device list and device actions. Both the Windows and Android interfaces are more compact and calmer.
- **Smooth notifications:** Windows notices fade and slide in and out; on Android, system toasts are replaced by a shared animated bottom overlay used on the main screen, Settings, History, and the onboarding wizard. Enabling and disabling features and modules now produces consistent notifications.
- **Bottom transfer status bar:** while files are sent or received, a rounded bar slides up from the bottom with direction, device, file count, and progress. It remains visible while moving between screens on Windows and Android and slides away when the transfer ends.
- **Online devices only:** devices that are currently unavailable are hidden from the main list in Windows and Android and from the TV selector. Trusted devices remain available for management in Settings.
- **“Retro Wave” notification sounds:** new short cues for a request, sending, and receiving files. The same three sounds are used across the apps.
- **Device actions** via right-click (Windows) and long-press (Android): Send files, Get clipboard (only when clipboard sync is enabled and text is available), Add/Remove trusted, Details (type, IP, version, last contact, status), and Send to all trusted devices when Broadcast is enabled. On Android the actions open in a bottom sheet.
- **Transfer history** as a separate screen: recent sent and received files, statuses, Repeat for outgoing transfers, and Open folder/files for incoming ones. Completed transfers are persisted in `config.json` (up to 100 entries).
- **Four-step first-run wizard**: welcome, name/receive folder/network visibility, optional features (all off), done.
- **Clipboard sync** (off by default). Text is sent only on a signed “Get clipboard” request, is not broadcast in discovery, and is never written to disk. Discovery only carries an “available” flag. On Android 10+ clipboard reading works while the app is in the foreground.
- **Broadcast** (off by default): sends selected files to all trusted devices currently online and reports delivered/skipped devices.
- **SMB network folder** on Windows: publishes `Ryadom` in `C:\Users\Public\Documents\Ryadom` as `\\<computer>\Ryadom` through the built-in Windows SMB server. Enabling/disabling requires administrator rights (UAC). SMB is unavailable on Android and its switch is disabled.
- **Cast to TV (alpha)** — a separate **Ryadom.Cast** app (YaOS / Android TV APK) receives the screen and video from a Windows computer or Android phone. On Windows the feature is installed as a downloadable module `Ryadom-Cast.zip`; on Android it is built in and off by default. Screen frames are sent over LAN TCP as JPEG, system sound as PCM16; video is served over a local HTTP server with Range support and sound. Windows capture is up to 1920×1080 (JPEG 72), Android up to 1280 px on the long side; WASAPI loopback, AudioPlaybackCapture on Android 11+, and PCM16 playback on the TV were added. Older TVs receive video only. The APK contains the `armeabi-v7a`, `arm64-v8a`, `x86` and `x86_64` ABIs.
- **SMB folder choice and selective broadcast**: when SMB is enabled you can keep the default folder or choose another one; when broadcast is enabled, devices get checkboxes and a drop zone for sending files to selected devices.
- **Modules and features** in the Windows main window: the **Modules ▾** drop-down lets you download and enable/disable the Cast to TV and SMB network folder modules, and toggle built-in features (clipboard sync, broadcast, receive from phone, network visibility).
- **SMB network folder** moved to a separate downloadable module `Ryadom-Smb.zip` (`Ryadom.Smb.dll`); the main build keeps only the folder picker UI and module loading.
- **Network visibility** — new “Allow others to find me” setting (on by default). When off, the device stops announcing itself and replying to discovery but continues to see other devices.
- **Discovery:** new fields — device type `laptop`, app version, and clipboard availability. Older clients ignore unknown fields.

### Changed

- **Versions in the 1.7 release:** Windows — **1.7**; Android — **1.7.2** (versionCode 10705); **Ryadom.Cast** — **1.7.2** (versionCode 10702). The Android and TV apps use their own version numbering.
- Windows Settings reorganized: General, Security (key fingerprint and trusted devices), collapsible Advanced features, Updates, and More settings (language, phone upload, tray, beta versions, update interval, ports).
- Transfer progress is no longer a separate block on the main screen: active progress appears in the device row and completed transfers in History.
- The What's new? button moved to the Updates section of Windows Settings.
- Windows checkboxes: the check mark is now centered. The broadcast drop zone appears immediately after enabling broadcast in Settings, without waiting for a second device.
- The SMB switch was removed from the first-run wizard and Settings; module installation remains in Settings, while SMB is enabled and disabled from the **Modules ▾** panel in the main window.

### Fixed

- **Android showed only the first frame of a cast.** The ImageReader listener is now retained by the service, the sending flag is reset on time, and image cleanup is protected from exceptions. The frame stream no longer stops after the first slide.
- **Casting stability:** JPEG/PCM typed frames are negotiated, HTTP video and socket buffers were increased, and older TVs without sound support are handled gracefully.

### Limitations

- The SMB network folder is Windows-only; it requires administrator rights and the Server service.
- Android clipboard sync works only while the app is active (Android 10+ restriction); availability is not maintained in the background.
- **Ryadom.Cast** for Yandex TV and the **Cast to TV** module are alpha releases; failures on some set-top boxes and firmware limitations are possible. On Android, apps that disallow playback capture and DRM-protected content may be silent.
- Local-network traffic is still unencrypted; enable advanced features only on trusted networks.

## [1.6] — 2026-12-26

The first main stable release under the new scheme. `1.x` versions are main stable releases; `1.x.x` versions are beta releases published as pre-release on GitHub.

### Key changes across the 1.5.x → 1.6 series

- **Two Windows interface languages.** Complete English translation, first launch in English with an English / Русский choice, a language switch in Settings, and automatic restart. Documentation and releases are bilingual; the Android interface remains Russian.
- **Android app and shared Windows↔Android features.** Native Android client with local-network sending and receiving, confirmation, trusted devices, sounds, notifications, and opening files from history. Fixed computer discovery, SAF save-folder selection on every accepted transfer, the false “not enough free space” error, and the blank Android main screen.
- **Latin paths.** App folders are now `Downloads\Ryadom`, `%LOCALAPPDATA%\Ryadom`, and `ryadom-temp`; the legacy `Downloads\Рядом` folder is migrated automatically.
- **Receiving files from a phone via a browser.** The local server in the Windows app lets Android and iPhone send files to the computer via a browser. Added a QR code window on server start, a clickable link under the code, a server status button in the header next to the IP, link copying from the hover tooltip, and reopening the QR window by clicking the IP.
- **Port and server settings.** The collapsible Advanced settings section lets you change discovery (UDP), transfer (TCP), and phone server ports; defaults are `47820`, `47821`, and `47830`.
- **Flexible updates.** Configurable update check interval in minutes; three modes: manual GitHub-only, automatic download with installation by the Update now button, and fully automatic installation without a button; SHA-256 verification.
- **Beta channel.** Beta versions `1.x.x` are marked as pre-release on GitHub. Advanced settings has a **Download beta versions** switch: off — main `1.x` only, on — beta versions are included.
- **What's new window.** After an update the Windows app shows the current version's changes once in the selected language; the same history can be opened with the What's new? button in the header.
- **Documentation.** README is concise and includes platform availability (Windows and Android apps; iPhone/iPad web access for sending files to Windows). Details and all features are in DETAILS.md and DETAILS.en.md.
- **Network and devices.** Added phone/computer icons, unicast UDP probes, fallback TCP discovery, and four-part version parsing.

The Android version was not changed in this release and remains 1.5.5; its APK is attached unchanged.

## [1.5.8.2] — 2026-12-26

### Changed

- Minor changes; rebuild of the Windows version with support for four-part versions (`1.5.8.1`, `1.5.8.2`).
- Old versions 1.5.8 and earlier cannot compare four-part tags and do not see 1.5.8.x updates. To move from them to 1.5.8.2, download and install the build manually from GitHub once; after that, update checking works.
- The Android version was not changed and remains 1.5.5.

## [1.5.8.1] — 2026-12-26

### Added

- **Third update mode — “On button”.** The app downloads the update and verifies SHA-256 automatically but does not install it immediately. A separate **Update now** button appears in the main window; clicking it installs the update and restarts the app when there are no active transfers or selected files.
- Settings and the “Update available” window now offer three options:
  1. **“Manual — GitHub only”** — open the GitHub release and install the new version manually.
  2. **“On button — download in advance, install by clicking Update now”** — automatic download and verification, installation by the button.
  3. **“Always automatic — download and install without a button”** — fully automatic download, verification, and installation without clicking a button.
- Support for four-part versions (`1.5.8.1`): tags, version comparison, display in the update window, and the current-version string.

### Changed

- In Manual mode the Update button opens the mode chooser, and the Manual option leads to the GitHub release page.
- The Android version was not changed and remains 1.5.5; all 1.5.8.1 changes are Windows-only and documentation-related.

## [1.5.8] — 2026-12-26

### Added

- **QR code window when starting the local server.** Starting the server from the header or from Settings opens a window with a QR code for scanning with a phone camera. The full browser link is shown under the QR code; clicking it copies the link. After closing, the window can be reopened by clicking the IP address in the header. Copying the link from the hover tooltip of the server button remains available.
- The Windows app uses the `QRCoder` NuGet package to generate QR codes.

### Changed

- Clicking the IP address in the header now opens the QR code window (when the server is running) instead of copying the link directly.
- README, DETAILS, and the Windows quick guide now describe the QR window and reopening by IP.
- The Android version was not changed and remains 1.5.5; all 1.5.8 changes are Windows-only and documentation-related.

## [1.5.7] — 2026-12-26

### Changed

- **Copy the link by clicking the IP address.** After starting the local server in the Windows app, click the IP address in the header to copy the browser link. If the server is stopped, the app hints to start it first. Copying from the hover tooltip of the server button remains available.
- **Advanced settings.** The update check interval and port settings moved into a collapsible **Advanced settings** section in Windows Settings (collapsed by default). The main settings sections are now shorter.
- **README: platform availability.** README now has a table: Windows — app, Android — app, iPhone/iPad — web access only for sending files to a Windows computer with the local server running. Details were also added to DETAILS.
- All 1.5.7 changes are Windows-only and documentation-related; the Android version remains 1.5.5.

## [1.5.6] — 2026-12-26

### Added

- **Update check interval setting.** The Updates section of Settings now accepts a whole number of minutes from 1 to 10080. By default updates are checked every 360 minutes (6 hours); the new value is saved to `config.json` and applied to the scheduler immediately.
- **Configurable ports.** Windows Settings now has a Ports section: UDP discovery port (47820), TCP transfer port (47821), and phone server port (47830) by default. You can enter custom values from 1024 to 65535; after saving, a **Restart** button appears.
- **Local server control in the header.** Next to the IP address the app shows the status **Server off** / **Server on** and a start/stop button. Hovering over a running server button opens a tooltip with the link and a **Copy link** button.
- **“What's new?” button.** A button after the app name in the header opens the current-version changes window in the selected language.

### Changed

- All 1.5.6 changes are Windows-only; the Android version remains 1.5.5.

## [1.5.5] — 2026-12-26

### Added

- **Receive files from a phone via a browser.** Windows Settings now has a “Receive from phone” section. Start the local server, open the displayed link in an Android or iPhone browser, and choose files. They are saved to the receive folder with protection against overwriting names. The link contains a random token and works while the server is running; the server uses port `47830` (or a free port if it is busy).
- **“What's new” window after an update.** After installing a new version, the Windows app shows that version's changes once, in the language selected in the app. The text comes from the embedded Russian or English changelog.

## [1.5.4] — 2026-12-26

### Changed

- Minor fixes.

## [1.5.3] — 2026-12-26

### Added

- **TCP computer discovery as a fallback for Android.** If unicast UDP probes receive no answer, Android connects over TCP to port `47821` of the addresses in its Wi-Fi `/24` subnet and sends `discover`. The updated core replies with `discover-reply` containing the ID, name, public key, TCP port, and device type; the phone adds the computer to its list. This works even when the Wi-Fi driver blocks incoming UDP replies. The fallback TCP discovery requires the Windows version to be updated to 1.5.3 as well.
- **Phone icon in the Windows app.** Network messages now carry `deviceType` (`phone` for Android, `desktop` for Windows). An Android device's card in the Windows main window and the selected recipient show a smartphone icon instead of a laptop; the device type is also stored for trusted devices in Settings.

### Fixed

- **Android: device list after returning to the app.** On resume, the main page scrolls back to the top so the recipients list and the empty-state hint are not left off-screen.
- Windows and Android application versions bumped to 1.5.3. The Android interface remains Russian.

## [1.5.2] — 2026-12-26

### Fixed

- **Android: “not enough free space” error.** `DriveInfo` on Android checked the system `/` partition instead of the space available for the actual write, so transfers were rejected regardless of the chosen folder. The `DriveInfo` free-space check is now skipped on Android: files are received into the app's internal folder and then copied to the user-selected SAF folder.
- **Android: choose a folder on every accept.** Removed the standard-folder and previously-chosen-folder options. After tapping Accept, the Android system file manager opens every time, and the selected folder is used for that transfer. Android 11+ does not allow selecting the `Downloads` root itself — choose a folder inside it.
- **Android: computer discovery.** Added unicast hello probes across the Wi-Fi `/24` subnet (every few cycles and immediately on Refresh) to work around Wi-Fi drivers that filter UDP broadcasts. UDP receiving now uses the more compatible `ReceiveAsync()` without a CancellationToken, and a single unexpected platform failure no longer stops discovery. If the Windows computer already sees the phone, the updated Android app can now also receive the computer's direct reply.
- Windows and Android application versions bumped to 1.5.2; the Windows build is rebuilt with the same `Ryadom.Core`. The Android interface remains Russian.

## [1.5.1] — 2026-12-26

### Fixed

- **Android: choose a folder when accepting a transfer.** After tapping Accept, a “Where to save the files?” window now offers Downloads / Ryadom, the previously chosen folder, or “Choose another folder…” via the system SAF picker. Access to the chosen folder is persisted and remembered for future transfers; folder nesting and name-conflict protection are preserved. The default remains Downloads / Ryadom.
- **Android: computer discovery on the local network.** Removed the Windows-only `ExclusiveAddressUse` setting that could make UDP discovery fail to start on Android. When Android does not expose a subnet mask, a directed `/24` broadcast is added; if network receiving fails to start, its error is now shown in the devices list.
- Windows and Android application versions bumped to 1.5.1; the Windows build is rebuilt with the same fixed shared `Ryadom.Core`. The Android interface remains Russian.

## [1.5.0] — 2026-12-26

### Added

- Complete localization of the Windows interface into English and Russian: main window, transfer cards and statuses, incoming request, settings, notifications, tray, close and update dialogs, protocol and error messages.
- On first launch the app opens in English and shows an **English / Русский** language chooser. The choice is saved in the configuration (`language`, `languageChosen`) and is not asked again.
- An “Interface language” section in Settings to switch between English and Russian. After a change the app restarts automatically; choosing Russian for the first time restarts it immediately from the chooser.
- Latin names for every folder created by the app: `Downloads\Ryadom`, `%LOCALAPPDATA%\Ryadom`, `ryadom-temp`. The legacy receive folder `Downloads\Рядом` is migrated automatically to `Downloads\Ryadom`.
- Full English translations of README (`README.en.md`) and the changelog (`CHANGELOG.en.md`) with language switch links at the top; Russian remains the base language for documentation and releases.
- Configuration tests now cover the default English language, mandatory first-run language choice, saving the choice, and the Latin receive path.

### Changed

- The English interface is separated from the code: Russian strings remain the base, while the English translation is applied through the embedded `LocalizationEnglish.json` dictionary. Data-bound texts (names, statuses, progress) are translated without breaking WPF bindings.
- The Android interface is not translated in this release; its APK is rebuilt as 1.5.0 with the shared updated `Ryadom.Core`.
- Windows and Android application versions are bumped to 1.5.0.

## [1.4.0] — 2026-12-26

### Added

- Native version for Android 11+ (`.NET for Android`, `net9.0-android`, APK for `arm64-v8a` and `x86_64`).
- The same protocol and local-network discovery as the Windows version: Windows and Android devices see each other and can exchange files and folders.
- Incoming transfer confirmation on Android with a file list, total size, and the “Accept from this computer without confirmation” checkbox.
- Multiple-file and folder selection via the system SAF picker, nested-folder preservation, progress, cancellation, and opening completed files by tapping their names.
- Three notification sounds (request, successful send, successful receive) and a sound toggle in Android settings.
- Trusted devices with switches in Android settings.
- Background operation through a foreground service with a persistent notification, plus notifications for incoming requests and completed transfers.
- Files received on Android are copied automatically to public “Downloads / Ryadom” and can also be opened from transfer history through FileProvider.
- GitHub update check and a button to open the APK release in settings; the check does not install an APK automatically.

### Changed

- `Ryadom.Core` now targets `net8.0` instead of `net8.0-windows`, so the same protocol implementation is used on Windows and Android. A safe default folder path was added for Android.
- Windows application version bumped to 1.4.0; Windows and Android are published in one release.
- Added the `build-android.ps1` script and a separate Android signing key kept outside the repository.

## [1.3.0] — 2026-12-26

### Added

- Update method chooser when clicking “Update” in the main window: “Always automatic” or “Manual”.
- The choice is saved in settings (`UpdateMode`) and applied immediately to the found update. The Updates section in Settings lets you change the mode at any time.
- “Always automatic” starts downloading and installing immediately; “Manual” opens the latest GitHub release.
- A clear error message when the release lacks a suitable update file.

### Changed

- Labels and descriptions in Settings now match the same wording: “Always automatic — download and install” and “Manual — open the release on GitHub”.
- The update banner hint in manual mode now mentions choosing an installation method.

## [1.2.0] — 2026-12-26

### Added

- Three original short sound cues: incoming transfer request, successful send, and successful save on the recipient's computer. Sounds play asynchronously and never block transfers.
- “Sound notifications” toggle in Settings (enabled by default).
- Clickable file names in completed transfer cards: clicking opens the file in the default Windows application. Incoming transfers use the actual paths after name conflicts are resolved; outgoing transfers use the original files.
- For transfers with many files, the first six links, the number of remaining files, and an “Open folder” button are shown.
- When the app is minimized to tray and a transfer request arrives, the confirmation window opens automatically.

### Changed

- Local file paths (`LocalFilePaths`) were added to transfer snapshots, and `TransferCoordinator` now records final paths after a successful receive.
- Integration tests now cover sender and recipient paths, including a file renamed due to a name conflict.

## [1.1.0] — 2026-12-26

### Added

- Checks for new GitHub releases at startup and every 6 hours; when a new version is available, an “Update” button appears in the main window.
- Two update modes in Settings: manual (open the latest release on GitHub) and automatic (download the EXE, verify SHA-256, and restart when there are no active transfers or selected files).
- Update installer: a temporary copy of the app waits for the old process to exit, atomically replaces `Ryadom.exe`, and starts the new version. If automatic installation is not possible, manual GitHub download remains available.
- Minimize to system tray: on close, the window asks whether to keep the app in tray or exit, with an “Always minimize to tray when clicking X” checkbox. The setting is also available in settings.
- Tray icon with “Open Ryadom” / “Exit” menu; launching the app again reveals the existing window from tray.
- In automatic mode, an update never restarts the app during transfers, file selection, or open dialogs.

### Changed

- Project repository: [yaxera/Ryadom-App](https://github.com/yaxera/Ryadom-App), made publicly accessible.
- Build: added the `Ryadom.Tray` project (WinForms tray icon); app version bumped to 1.1.0.
- Integration suite expanded to 12 scenarios (update/tray settings, release check, SHA-256 download, and EXE replacement).

## [1.0.0] — 2026-12-26

First release of Ryadom.

### Added

- Local-network computer discovery via UDP beacons and online/offline status.
- Sending files and folders by dragging them into the window or through a file dialog; nested folders are preserved.
- Recipient selection, send/receive progress, and cancellation of an active transfer.
- Incoming transfer confirmation window with files, sender, and total size.
- Trusted computers: automatic receiving from selected devices, with trust management in Settings.
- Receive-folder selection; protection of existing files from overwrite with `(1)`, `(2)`, etc.
- Transfer offers signed with ECDSA P-256 and file integrity checked with SHA-256 before saving.
- Single self-contained `Ryadom.exe` build for Windows 10/11 x64, user guide, and firewall setup script.

### Known limitations

- Local-network transfer is unencrypted.
- No resume after a dropped connection and no background operation after closing the window.
- Transfer history for the current session and recently seen offline computers are not persisted between launches.
