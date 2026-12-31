# FlyFile

**Language:** [Русский](README.ru.md) | [English](README.en.md)

Share files, photos and videos between your phone and your PC over your local Wi-Fi network — in both directions. No internet needed: everything stays inside your home network.

The phone works through an ordinary browser: scan the QR code and the upload page opens. No separate app — the same server works from an iPhone too.

Everything ships as a single `FlyFile.exe`: the server is embedded inside the control window, nothing to install.

## Features

- any files of any size — videos are not split into parts;
- QR code with the address: scan it and the page opens on the phone;
- connection code (PIN): strangers on the network can't connect;
- upload queue: progress per file, any of them can be cancelled;
- download files from the PC to the phone;
- saved files are visible right on the page — delete anything you don't need;
- autostart with Windows;
- a version check on GitHub at startup — one-click update.

## Quick start

1. Download `FlyFile.exe` from [Releases](https://github.com/kowareyuu-was-broken/FlyFile/releases) — one file, nothing to install.
2. Run it and pick a folder for the files (default `Documents\FlyFile`).
3. Optionally enable the connection code, autostart and update check.
4. Click "Start server" — the window shows the address and the QR code.
5. If Windows asks about the firewall — allow access.

Closing the window stops the server.

## Using it from a phone

1. The phone and the PC must be on the same Wi-Fi network.
2. Scan the QR code with the camera, or type the address manually — with a connection code enabled, the page picks it up itself.
3. Drag files into the upload area, or press "Choose files" (on iPhone — the button only).
4. Files upload one by one, each with its own progress and a cancel button.
5. Finished files appear in the "Already saved" list, where you can download them to the phone or delete them.

## Running without the window (console)

```powershell
.\FlyFile.exe --server              # port 8765, folder ~\Documents\FlyFile, no code
.\FlyFile.exe --server -port 9000   # another port
.\FlyFile.exe --server -dest D:\drops    # another save folder
.\FlyFile.exe --server -pin 4821         # require a 4-digit code
.\FlyFile.exe --server -maxmb 500        # upload size limit in MB (0 = no limit)
```

The server prints addresses like `http://192.168.x.x:8765`.

## Building from source

You need Go 1.27 or newer, the Windows SDK (`rc.exe`) and the C# compiler (`csc.exe` — present on any Windows).

```powershell
# server
go build -trimpath -ldflags "-s -w" -o FlyFileServer.exe .

# window: icon, manifest and the server as an embedded resource
rc.exe /nologo /fo flyfile.res flyfile.rc
csc.exe /nologo /target:winexe /out:FlyFile.exe /r:System.dll /r:System.Drawing.dll /win32res:flyfile.res /resource:FlyFileServer.exe,FlyFileServer.exe version.cs launcher.cs
csc.exe /nologo /target:exe /out:inject_manifest.exe inject_manifest.cs
.\inject_manifest.exe FlyFile.exe flyfile.manifest
```

Ready builds are published automatically on `v*` tags via GitHub Actions.

## Support and license

- [DonationAlerts](https://www.donationalerts.com/r/kowareyuu) — support the project;
- [Telegram channel](https://t.me/kowareyuuwasbroken) — news and updates;
- MIT license — see [LICENSE](../LICENSE).