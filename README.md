<details open>
<summary><b>🇷🇺 Русский</b></summary>

# FlyFile

Обмен файлами, фото и видео между телефоном и компьютером по локальной Wi-Fi-сети — в обе стороны. Интернет не нужен: всё происходит внутри вашей домашней сети.

Телефон работает через обычный браузер: отсканируйте QR-код — и страница загрузки открыта. Отдельное приложение не нужно, тот же сервер работает и с iPhone.

Всё в одном файле `FlyFile.exe`: сервер встроен внутрь окна управления, ничего устанавливать не нужно.

## Возможности

- любые файлы любого размера — видео не режутся на части;
- QR-код с адресом: навёл камеру — страница открыта на телефоне;
- код подключения (PIN): чужие в сети не подключатся;
- очередь загрузки: прогресс у каждого файла, любой можно отменить;
- скачивание файлов с компьютера на телефон;
- сохранённые файлы видны прямо на странице — лишнее можно удалить;
- автозапуск вместе с Windows;
- при запуске проверяется новая версия на GitHub — обновиться можно в один клик.

## Быстрый запуск

1. Скачайте `FlyFile.exe` из [Releases](https://github.com/kowareyuu-was-broken/FlyFile/releases) — один файл, ничего устанавливать не нужно.
2. Запустите его и выберите папку для файлов (по умолчанию `Documents\FlyFile`).
3. По желанию включите код подключения, автозапуск и проверку обновлений.
4. Нажмите «Запустить сервер» — в окне появятся адрес и QR-код.
5. Если Windows спросит про брандмауэр — разрешите доступ.

Закрытие окна останавливает сервер.

## Как пользоваться с телефона

1. Телефон и компьютер должны быть в одной Wi-Fi-сети.
2. Отсканируйте QR-код камерой или введите адрес вручную — если код подключения включён, страница подхватит его сама.
3. Перетащите файлы в зону загрузки или нажмите «Выбрать файлы» (на iPhone — только кнопка).
4. Файлы загружаются по одному: у каждого свой прогресс и кнопка отмены.
5. Готовые файлы появляются в списке «Уже сохранено» — оттуда их можно скачать на телефон или удалить.

## Запуск без окна (консоль)

```powershell
.\FlyFile.exe --server              # порт 8765, папка ~\Documents\FlyFile, без кода
.\FlyFile.exe --server -port 9000   # другой порт
.\FlyFile.exe --server -dest D:\drops    # другая папка сохранения
.\FlyFile.exe --server -pin 4821         # требовать 4-значный код
.\FlyFile.exe --server -maxmb 500        # лимит размера загружаемого файла в МБ (0 = без лимита)
```

Сервер напечатает адреса вида `http://192.168.x.x:8765`.

## Сборка из исходников

Понадобятся Go 1.27 или новее, Windows SDK (`rc.exe`) и компилятор C# (`csc.exe` — есть в любой Windows).

```powershell
# сервер
go build -trimpath -ldflags "-s -w" -o FlyFileServer.exe .

# окно: иконка, манифест и сервер как встроенный ресурс
rc.exe /nologo /fo flyfile.res flyfile.rc
csc.exe /nologo /target:winexe /out:FlyFile.exe /r:System.dll /r:System.Drawing.dll /win32res:flyfile.res /resource:FlyFileServer.exe,FlyFileServer.exe version.cs launcher.cs
csc.exe /nologo /target:exe /out:inject_manifest.exe inject_manifest.cs
.\inject_manifest.exe FlyFile.exe flyfile.manifest
```

Готовые сборки публикуются автоматически по тегам `v*` через GitHub Actions.

## Поддержка и лицензия

- [DonationAlerts](https://www.donationalerts.com/r/kowareyuu) — поддержка проекта;
- [Telegram-канал](https://t.me/kowareyuuwasbroken) — новости и обновления;
- лицензия MIT — см. [LICENSE](LICENSE).

</details>

<details>
<summary><b>🇬🇧 English</b></summary>

# FlyFile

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
- MIT license — see [LICENSE](LICENSE).

</details>