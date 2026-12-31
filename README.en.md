# FlyFile

> Language: **English** | [Русский](README.md)

Transfer files, photos and videos between your phone and your PC over your local network (Wi-Fi) — both ways: phone → PC and PC → phone. No internet needed — everything stays inside your home network.

Stack: a Go server (Windows) + a C# (WinForms) control window + a web page in the phone's browser. The same server works from an iPhone — the client doesn't change.

One exe: the server is embedded inside the control window (extracted to a temp folder at startup) — no separate server to download or run.

## Features

- any file types and any size (videos are not split);
- QR code for a quick phone connection;
- connection code (PIN): every request requires a 4-digit code — strangers on the network can't connect; after 5 failed attempts from one IP, access is blocked for a minute;
- upload size limit: `-maxmb N` (0 = no limit), an oversized file is rejected;
- upload queue on the phone: files go one by one, each can be cancelled;
- stall guard: if there is no progress for 30 seconds, the transfer is aborted with an offer to retry;
- download from PC to phone: a "⬇ download" button next to every saved file;
- delete a file right from the page: a "delete" button next to every saved file;
- the saved-files list is served in chunks: 50 at a time, a "show more" button loads the next batch;
- duplicates automatically get names like `file (1).jpg`, `file (2).jpg`, etc.;
- file names are sanitized against paths and forbidden characters (defense against `../../`); long names are trimmed character by character — Cyrillic is never cut mid-letter;
- atomic writes: a file is first written to a temporary `.part`, then renamed; leftover `.part` files from previous runs are deleted at server start;
- the list of already-saved files is right on the page;
- Windows window: folder choice, port, connection code, autostart, start/stop, QR code with the address;
- autostart with Windows (a checkbox in the window); if the server is already running, the window connects to it instead of starting a second one on the same port;
- protection against two copies of the window: the second one immediately reports that FlyFile is already running;
- update check: on startup the window quietly asks GitHub Releases; if a newer version is out — an "Update / Cancel" notification, and on the button the new exe is downloaded in the background and replaces itself; can be disabled in settings.

## Quick start (ready build)

1. Download `FlyFile.exe` from GitHub Releases — one file, the server is already inside, no installation needed.
2. Run `FlyFile.exe`.
3. Use "Browse…" to pick a folder for the files (default `Documents\FlyFile`).
4. Optionally tick "Connection code" (a 4-digit code is generated and automatically embedded into the QR), "Autostart on Windows login", and "Check for updates" (enabled by default).
5. Click "Start server" — the window shows the address and the **QR code**.
6. If Windows asks about the firewall — **allow** access.

Closing the window automatically stops the server.

## Updates

On startup FlyFile quietly asks GitHub Releases. If a newer version is out — an "Update / Cancel" notification appears. On "Update" the new exe is downloaded in the background (progress shown in the status line) and replaces itself, then starts again. The server is embedded in the same exe, so it updates together with the window. You can turn the check off with the "Check for updates" checkbox.

## Running without the window (console)

```powershell
.\FlyFile.exe --server                     # port 8765, folder ~\Documents\FlyFile, no code
.\FlyFile.exe --server -port 9000          # another port
.\FlyFile.exe --server -dest D:\drops      # another save folder
.\FlyFile.exe --server -pin 4821           # require a 4-digit code on connect
.\FlyFile.exe --server -maxmb 500          # upload size limit in MB (0 = no limit)
# the code can also be passed without an argument: $env:FLYFILE_PIN = '4821' (the window does the same)
```

The server prints addresses like `http://192.168.x.x:8765`.

## Using it from a phone

1. The phone and the PC must be on the same Wi-Fi network.
2. Scan the QR code with the camera (or type the address manually in the browser). If a connection code is enabled — it is already baked into the QR, and the page picks it up itself. Without the QR, you can enter the code manually in the window that appears on the page.
3. Drag files into the upload area or press "Choose files". Files are sent one by one; each has a "cancel" button.
4. Progress is shown under each file; after the upload, the saved file name appears.
5. To download a file from the PC, press "⬇ download" in the "Already saved" list.

## Building from source

You need: Go 1.27 or newer (see `go.mod`), the Windows SDK (`rc.exe`) and the C# compiler from .NET Framework 4.x (`csc.exe` — already present on any Windows).

```powershell
# server
go build -trimpath -ldflags "-s -w" -o FlyFileServer.exe .

# window: icon + manifest + server as an embedded resource
rc.exe /nologo /fo flyfile.res flyfile.rc
csc.exe /nologo /target:winexe /out:FlyFile.exe /r:System.dll /r:System.Drawing.dll /win32res:flyfile.res /resource:FlyFileServer.exe,FlyFileServer.exe version.cs launcher.cs
csc.exe /nologo /target:exe /out:inject_manifest.exe inject_manifest.cs
.\inject_manifest.exe FlyFile.exe flyfile.manifest
```

`version.cs` is the window version for the title bar and GitHub comparison; releases regenerate it from the tag (`v1.2.0` → `1.2.0`) in CI.

`flyfile.ico` can be regenerated from `makeicon.cs` (the logo: a rounded blue badge with a white arrow).

Ready builds are published automatically: `.github/workflows/release.yml` on a `v*` tag runs `go vet` + `go test`, builds the single exe (server embedded as a resource), runs smoke tests and publishes it to GitHub Releases (together with `flyfile.ico` and checksums).

## Project structure

```
FlyFile/
├── main.go              # Go server: upload, download, QR, list, code
├── main_test.go         # unit tests: safeName, uniquePath, pagination, deletion
├── launcher.cs          # control window (C# WinForms, no dependencies)
├── version.cs           # window version (CI updates from the tag at build time)
├── web/index.html       # page for the phone
├── flyfile.ico          # logo icon (several sizes)
├── flyfile.rc           # resource script (icon)
├── flyfile.manifest     # Windows manifest (DPI scaling)
├── makeicon.cs          # ICO generator from the logo
├── inject_manifest.cs   # manifest injection into the exe
├── test_flyfile.ps1     # server smoke tests (run: pwsh test_flyfile.ps1)
├── .github/workflows/
│   └── release.yml      # auto-build and GitHub Releases on v* tags
└── logo.svg             # vector logo
```

## Roadmap

- folders on upload (choice of "where to put");
- native Android client (and iOS, if desired).

## Support

- [DonationAlerts](https://www.donationalerts.com/r/kowareyuu) — support the project;
- [Telegram channel](https://t.me/kowareyuuwasbroken) — news and updates.

## License

MIT — see [LICENSE](LICENSE).