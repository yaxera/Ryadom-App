RYADOM — files over local network
Version 1.6 · Windows 10/11 x64
============================================================

WHAT IT IS
A simple app for transferring files and folders between computers
on the same local network. No accounts or cloud.

STARTING
1. Extract the whole archive into a separate folder.
2. Run Ryadom.exe on every computer that takes part in the exchange.
3. On first launch Windows may ask whether to allow network access.
   Allow access for private networks.
4. The computers must be connected to the same local network (usually
   one Wi-Fi or one cable/router).

If other computers do not appear in the list:
• double-click Allow-Firewall.cmd and confirm the administrator prompt;
• check that the network is marked as “Private” in Windows;
• check that client isolation (AP isolation) is disabled on the router;
• click “Update” in the app.

HOW TO SEND FILES
1. Drag files or folders into the “Drag files here” area.
   You can also click “Choose files” or “Choose folder”.
2. Select a computer under “Send to”. A green dot and “online” mean it is
   available. If there is only one computer, it is selected automatically.
   A grey icon and “offline” mean sending is not possible right now.
3. Click “Send”. The recipient will see a confirmation window.
   Send and receive progress is shown on the right under “Transfers”.
   An active transfer can be canceled with the X button.

HOW TO RECEIVE
• An incoming transfer opens a window showing who is sending, which files
  are included, and how much space they take. Click “Accept” or “Decline”.
• The “Accept from this computer without confirmation” checkbox adds the
  sender to trusted computers. Future files from it will be accepted at once.
• By default files are saved to “Downloads\Ryadom”.
  You can change it with “Change” in the main window or in Settings.
• If a file with the same name already exists, the new one is renamed to
  “File (1).txt”, “File (2).txt”, etc. Old files are never overwritten.
• Nested folders are preserved. Hidden and system files, as well as empty
  folders, are not transferred.

SETTINGS (gear icon)
• Computer name — how other users see you.
• Receive folder — where incoming files are saved.
• Trusted computers — turn the switch next to the desired computer on or off.
  Trust can be revoked at any time.
• Interface language — Русский or English. On first launch the app opens in
  English and asks you to choose a language. The choice is saved, and changing
  the language restarts the app automatically.
  • Updates — when a new version appears, click “Update”. Settings and the
  choice window offer three modes: “Manual — GitHub only” (download and
  install manually from GitHub), “On button” (download and verify SHA-256
  automatically, install after clicking “Update now”), and “Always automatic —
  without a button” (download and install automatically). The choice is saved
  in Settings and can be changed there at any time. You can also check for
  updates manually with the button in Settings.
  After installing an update, the app shows the “What's new” window once with
  the changes in that version in the selected interface language.
  The “What's new?” button after the app name in the header opens this window
  at any time. The update check interval in minutes is set in Settings
  (360 minutes by default).
• Closing behavior — “Minimize to tray when clicking X”.
• Sound notifications — short cues for an incoming request, successful send,
  and saving files on the recipient. The “Sound notifications” switch turns
  them on or off.
  • Receive from phone — click “Start server” in Settings and open the shown
  link in an Android or iPhone browser on the same network. Starting the
  server opens a window with a QR code and the full link below it; click the
  link to copy it. Choose files on
  the phone and they will be saved to the receive folder. Stop the server
  after the transfer; a full exit from the app stops it. The link contains
  a random token; the connection is not encrypted (HTTP).
  The server can also be started with the header button next to the IP
  address; hovering over a running server lets you copy its link.
  After starting the server, click the IP address in the header to reopen the
  QR window; click the link under the code to copy it.
  • Advanced settings — a collapsible section. It contains the update check
  interval in minutes, the “Download beta versions” switch, and the ports.
  Beta versions are off by default. Default ports: UDP 47820 (discovery),
  TCP 47821 (transfer), 47830 (phone server). Custom values are allowed;
  after saving, click “Restart”.

OPENING FILES
• In a completed transfer, click the file name under the status — the file
  opens in the default Windows app. This works for sent and received files.
• If there are more than six files, the first six, the remaining count, and
  an “Open folder” button are shown. If the file was moved or deleted, a
  warning appears.

TRAY
• Clicking X asks: “Keep in tray” or “Exit the app”. Tick “Always minimize
  to tray when clicking X” to stop asking.
• In the tray the app keeps receiving files. Clicking the icon or launching
  Ryadom.exe again opens the window. To exit completely, right-click the tray
  icon → “Exit”.

SECURITY AND NETWORK
• Files are transferred only over the local network. The app accesses the
  internet only to check for and download updates from GitHub.
• Sender authenticity is confirmed by the device key, and file integrity is
  verified with SHA-256 before saving.
• Network traffic is not encrypted. Do not use the app on public networks,
  and trust only your own devices.
• Settings and the device key are stored locally:
  %LOCALAPPDATA%\Ryadom\config.json
  • UDP port 47820 (computer discovery), TCP port 47821 (transfer), and TCP
  port 47830 for receiving from a phone via a browser are used. If a port is
  busy, a free port is selected.

IF SOMETHING IS WRONG
• “No computers online” — check that the app is running on the other computer,
  the firewall is allowed, and the network is private.
• “Could not connect” — the computer may have gone offline, or it is blocked
  by a firewall / client isolation.
• “The file changed after it was added” — add it to the transfer again.
• “Not enough free space” — free space on the recipient's computer or change
  the receive folder.
• Unfinished files are not saved: on error or cancellation, temporary data is
  deleted.

The app does not start automatically with Windows. To receive files, it must
be open or minimized to tray. After a full exit, receiving is unavailable.
