// FlyFile.exe — окно управления сервером FlyFile на Windows.
// Компиляция (C# 5, без внешних зависимостей):
//   rc.exe /fo flyfile.res flyfile.rc
//   csc.exe /nologo /target:winexe /out:FlyFile.exe
//       /r:System.dll /r:System.Drawing.dll /win32res:flyfile.res launcher.cs
//   inject_manifest.exe FlyFile.exe flyfile.manifest   (манифест нельзя
//       передать csc вместе с /win32res — встраиваем через UpdateResource)
// Важно: имя НЕ должно совпадать с именем сервера FlyFileServer.exe.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

class FlyFileApp
{
    static readonly string SettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "FlyFile", "settings.txt");


    // Палитра: тёмно-синяя, один синий акцент
    internal static readonly Color BG = Color.FromArgb(0x0a, 0x11, 0x22);
    internal static readonly Color PANEL = Color.FromArgb(0x12, 0x1a, 0x30);
    internal static readonly Color CARD = Color.FromArgb(0x1a, 0x25, 0x47);
    internal static readonly Color FIELD = Color.FromArgb(0x0e, 0x15, 0x26);
    internal static readonly Color ACCENT_DEEP = Color.FromArgb(0x1d, 0x4e, 0xd8);
    internal static readonly Color ACCENT = Color.FromArgb(0x25, 0x63, 0xeb);
    internal static readonly Color ACCENT_LIGHT = Color.FromArgb(0x3b, 0x82, 0xf6);
    internal static readonly Color TEXT = Color.FromArgb(0xe6, 0xec, 0xff);
    internal static readonly Color MUTED = Color.FromArgb(0x8e, 0xa0, 0xc6);
    internal static readonly Color BORDER = Color.FromArgb(0x2a, 0x3a, 0x66);

    // DPI-масштаб (в манифесте объявлен PerMonitorV2, координаты умножаем на масштаб)
    internal static float Scale = 1f;
    internal static int S(int v) { return (int)Math.Round(v * Scale); }
    static Font F(float pt, FontStyle style) { return new Font("Segoe UI", pt * Scale, style); }

    // Перетаскивание окна без системной рамки
    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
    [DllImport("user32.dll")]
    static extern uint GetDpiForSystem();
    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr hwnd); // Win10 1607+; на старых — исключение
    const int WM_NCLBUTTONDOWN = 0xA1;
    const int HTCAPTION = 0x2;

    // Элементы окна
    internal static FlyForm form;
    static RoundedField folderField, portField;
    static ActionButton runButton, browseButton;
    static GlyphButton minButton, closeButton;
    static Label statusLabel, urlLabel, hintLabel, statusDot;
    static Label qrWait, pinLabel;
    static TLabel barStatus, lblFolder, lblPort, lblPortHint;
    static GlyphButton langButton;
    static string runDest = "";
    static int statusState = 0; // 0 — не запущен, 1 — запущен, 2 — остановлен, 3 — умер сам, 4 — подключились
    static DarkCheck pinCheckBox, autostartCheckBox, updateCheckBox;
    static PictureBox qrBox, barLogo;
    static TLabel versionLabel;
    static System.Windows.Forms.Timer refreshTimer, flashTimer;

    // Сервер
    static bool running;
    static System.Diagnostics.Process server;
    static int port = 8765;
    static string lastQrUrl = ""; // адрес, для которого уже построен QR (кэш)
    static string folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FlyFile");

    // Настройки-переключатели и код подключения
    static bool pinEnabled;
    static bool autostartEnabled;
    static string appPin = "";

    // Язык интерфейса: английский по умолчанию, переключение — кнопка в шапке.
    static string lang = "en";
    static bool IsRu() { return lang == "ru"; }
    static string T(string ru, string en) { return IsRu() ? ru : en; }

    // Обновления: при запуске окна тихо спрашиваем GitHub Releases, есть новая
    // версия — показываем уведомление «Обновить / Отмена», по кнопке качаем
    // свежий FlyFile.exe и подменяем себя (сервер встроен в тот же exe).
    static bool updateCheckEnabled = true;
    static string updateVersion = "";   // найденная версия (пусто = обновлений нет)
    static string updateUrl = "";       // browser_download_url нового FlyFile.exe
    static volatile bool updateOffered; // уведомление уже показано — не спамим
    static int lastPct = -1;            // прогресс скачивания (для подписи «N%»)

    // Защита от двух копий окна и от наложения опросов
    static Mutex instanceMutex;
    static volatile bool refreshInFlight;

    static void Main()
    {
        // Реальный DPI системы (125% => 1.25). На старых Windows функции нет — тогда 1.
        try { Scale = GetDpiForSystem() / 96f; }
        catch { Scale = 1f; }

        ReadSettings();

        // Один exe: сервер встроен в ресурс launcher-а и распаковывается во временную
        // папку. Режим консоли: FlyFile.exe --server [-port N -dest D -pin 1234] —
        // сервер работает в фоне, окно не показываем (как раньше FlyFileServer.exe).
        string[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && args[1] == "--server")
        {
            RunServerConsole(args);
            return;
        }

        // Тихий режим автозапуска: сервер в фон, без окна и без интерфейса.
        foreach (string arg in args)
            if (arg == "--autostart")
            {
                StartServerSilent();
                return;
            }

        // Одна копия окна: вторая не запускается (иначе два сервера за один порт).
        bool gotMutex;
        instanceMutex = new Mutex(true, "FlyFile.SingleInstance", out gotMutex);
        if (!gotMutex)
        {
            MessageBox.Show(T("FlyFile уже запущен — посмотри на панели задач.",
                              "FlyFile is already running — check the taskbar."), "FlyFile");
            return;
        }

        Application.EnableVisualStyles();
        BuildUi();
        TryAdoptRunningServer(); // сервер уже работает (автозапуск) — подключаемся к нему
        Application.Run(form);
    }

    static void BuildUi()
    {
        form = new FlyForm();
        form.Text = "FlyFile";
        form.FormBorderStyle = FormBorderStyle.None; // системную рамку заменяем своей панелью
        form.ClientSize = new Size(S(460), S(770)); // выше: в карточке теперь 5 настроек
        form.StartPosition = FormStartPosition.CenterScreen;
        form.BackColor = BG;

        // Значок приложения (логотип) — для панели задач и alt-tab
        string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flyfile.ico");
        if (File.Exists(icoPath))
        {
            try { form.Icon = new Icon(icoPath); }
            catch { }
        }

        // Тонкая рамка по краю окна
        form.Paint += (s, e) =>
        {
            using (var pen = new Pen(BORDER, 1f))
                e.Graphics.DrawRectangle(pen, 0, 0, form.Width - 1, form.Height - 1);
        };

        // — Кастомная верхняя панель (заменяет системный заголовок)
        var titleBar = new Panel();
        titleBar.Location = new Point(0, 0);
        titleBar.Size = new Size(S(460), S(54));
        titleBar.BackColor = PANEL;
        form.Controls.Add(titleBar);

        barLogo = new PictureBox(); // статик-поле: при смене DPI перерисовываем картинку
        barLogo.Location = new Point(S(12), S(10));
        barLogo.Size = new Size(S(32), S(32));
        barLogo.Image = BuildLogo(S(32));
        titleBar.Controls.Add(barLogo);

        var barTitle = new TLabel();
        barTitle.Text = "FlyFile";
        barTitle.Font = F(11, FontStyle.Bold);
        barTitle.ForeColor = TEXT;
        barTitle.Location = new Point(S(52), S(13));
        barTitle.AutoSize = true;
        titleBar.Controls.Add(barTitle);

        barStatus = new TLabel();
        barStatus.Text = T("· обмен файлами с телефоном", "· share files with your phone");
        barStatus.Font = F(9, FontStyle.Regular);
        barStatus.ForeColor = MUTED;
        barStatus.Location = new Point(S(128), S(17));
        barStatus.AutoSize = true;
        titleBar.Controls.Add(barStatus);

        versionLabel = new TLabel();
        versionLabel.Text = "v" + FlyFileVersion.Version;
        versionLabel.Font = F(9, FontStyle.Regular);
        versionLabel.ForeColor = MUTED;
        versionLabel.Location = new Point(S(322), S(17));
        versionLabel.AutoSize = true;
        titleBar.Controls.Add(versionLabel);

        minButton = new GlyphButton("—", S(392), S(9));
        minButton.Click += (s, e) => form.WindowState = FormWindowState.Minimized;
        titleBar.Controls.Add(minButton);

        closeButton = new GlyphButton("✕", S(426), S(9));
        closeButton.Click += (s, e) => form.Close();
        titleBar.Controls.Add(closeButton);

        // Переключатель языка: показывает текущий (EN/RU), по клику меняет язык.
        langButton = new GlyphButton(lang == "en" ? "EN" : "RU", S(356), S(9));
        langButton.Click += LangToggle;
        titleBar.Controls.Add(langButton);

        // Перетаскивание окна за панель
        MouseEventHandler drag = (s, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(form.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
        };
        titleBar.MouseDown += drag;
        barLogo.MouseDown += drag;
        barTitle.MouseDown += drag;
        barStatus.MouseDown += drag;
        versionLabel.MouseDown += drag;

        // — Карточка настроек: папка, порт, код подключения, автозапуск, обновления
        var card = new CardPanel();
        card.Location = new Point(S(16), S(66));
        card.Size = new Size(S(428), S(224));
        card.BackColor = CARD;
        form.Controls.Add(card);

        lblFolder = new TLabel();
        lblFolder.Text = T("Папка сохранения", "Save folder");
        lblFolder.Font = F(9, FontStyle.Regular);
        lblFolder.ForeColor = MUTED;
        lblFolder.Location = new Point(S(14), S(12));
        lblFolder.AutoSize = true;
        card.Controls.Add(lblFolder);

        folderField = new RoundedField();
        folderField.Location = new Point(S(14), S(32));
        folderField.Size = new Size(S(316), S(32));
        folderField.Font = F(9, FontStyle.Regular);
        folderField.Value = folder;
        card.Controls.Add(folderField);

        browseButton = new ActionButton(T("Обзор…", "Browse…"), S(334), S(32), S(80), S(32));
        browseButton.Ghost = true;
        browseButton.Font = F(9, FontStyle.Regular);
        browseButton.Click += BrowseClick;
        card.Controls.Add(browseButton);

        lblPort = new TLabel();
        lblPort.Text = T("Порт", "Port");
        lblPort.Font = F(9, FontStyle.Regular);
        lblPort.ForeColor = MUTED;
        lblPort.Location = new Point(S(14), S(74));
        lblPort.AutoSize = true;
        card.Controls.Add(lblPort);

        portField = new RoundedField();
        portField.Location = new Point(S(14), S(94));
        portField.Size = new Size(S(140), S(32));
        portField.Font = F(9, FontStyle.Regular);
        portField.Value = port.ToString();
        card.Controls.Add(portField);

        lblPortHint = new TLabel();
        lblPortHint.Text = T("· телефон подключается по этому порту", "· phone connects on this port");
        lblPortHint.Font = F(9, FontStyle.Regular);
        lblPortHint.ForeColor = MUTED;
        lblPortHint.Location = new Point(S(162), S(98));
        lblPortHint.AutoSize = true;
        card.Controls.Add(lblPortHint);

        // — Код подключения: телефон вводит его при первом заходе на страницу.
        // В QR-код он уже встроен, так что сканер подхватит его сам.
        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();
        pinCheckBox = new DarkCheck();
        pinCheckBox.Text = T("Код подключения", "Connection code");
        pinCheckBox.Location = new Point(S(14), S(138));
        pinCheckBox.Checked = pinEnabled;
        pinCheckBox.CheckedChanged += PinToggle;
        card.Controls.Add(pinCheckBox);

        pinLabel = new TLabel();
        pinLabel.Font = F(9, FontStyle.Regular);
        pinLabel.ForeColor = ACCENT_LIGHT;
        pinLabel.Location = new Point(S(140), S(140));
        pinLabel.Size = new Size(S(274), S(20));
        pinLabel.Text = pinEnabled ? PinLabelText() : "";
        pinLabel.Visible = pinEnabled;
        card.Controls.Add(pinLabel);

        // — Автозапуск: сервер стартует вместе с Windows, без окна.
        autostartCheckBox = new DarkCheck();
        autostartCheckBox.Text = T("Автозапуск при входе в Windows", "Start with Windows");
        autostartCheckBox.Location = new Point(S(14), S(170));
        autostartCheckBox.Checked = autostartEnabled;
        autostartCheckBox.CheckedChanged += AutostartToggle;
        card.Controls.Add(autostartCheckBox);

        // — Обновления: при запуске окна спрашиваем GitHub Releases, есть новая
        // версия — показываем уведомление и по кнопке обновляемся.
        updateCheckBox = new DarkCheck();
        updateCheckBox.Text = T("Проверять обновления", "Check for updates");
        updateCheckBox.Location = new Point(S(14), S(202));
        updateCheckBox.Checked = updateCheckEnabled;
        updateCheckBox.CheckedChanged += UpdateToggle;
        card.Controls.Add(updateCheckBox);

        // — Запуск
        runButton = new ActionButton(T("Запустить сервер", "Start server"), S(16), S(302), S(428), S(48));
        runButton.Font = F(11, FontStyle.Bold);
        runButton.Click += RunClick;
        form.Controls.Add(runButton);

        // Индикатор состояния: цветная точка + текст (одинаковый шрифт и базовая линия)
        statusDot = new TLabel();
        statusDot.Text = "●";
        statusDot.Font = F(9, FontStyle.Regular);
        statusDot.ForeColor = MUTED;
        statusDot.Location = new Point(S(16), S(362));
        statusDot.AutoSize = true;
        form.Controls.Add(statusDot);

        statusLabel = new TLabel();
        statusLabel.Font = F(9, FontStyle.Regular);
        statusLabel.ForeColor = MUTED;
        statusLabel.Location = new Point(S(32), S(358));
        statusLabel.Size = new Size(S(412), S(44));
        SetStatus();
        form.Controls.Add(statusLabel);

        // — QR-код в тихой рамке: белый код внутри — яркий объект момента
        var qrFrame = new CardPanel();
        qrFrame.Location = new Point(S(114), S(408));
        qrFrame.Size = new Size(S(232), S(232));
        qrFrame.BackColor = PANEL;
        form.Controls.Add(qrFrame);

        qrBox = new PictureBox();
        qrBox.Location = new Point(S(6), S(6));
        qrBox.Size = new Size(S(220), S(220));
        qrBox.SizeMode = PictureBoxSizeMode.Zoom;
        qrBox.BorderStyle = BorderStyle.None;
        qrBox.BackColor = PANEL;
        qrFrame.Controls.Add(qrBox);

        qrWait = new TLabel();
        qrWait.Font = F(9, FontStyle.Regular);
        qrWait.ForeColor = MUTED;
        qrWait.Size = new Size(S(220), S(220));
        qrWait.Location = new Point(S(6), S(6));
        qrWait.TextAlign = ContentAlignment.MiddleCenter;
        qrWait.Text = T("Запусти сервер —\nздесь появится QR-код", "Start the server —\nthe QR code appears here");
        qrFrame.Controls.Add(qrWait);

        urlLabel = new TLabel();
        urlLabel.Font = F(9, FontStyle.Regular);
        urlLabel.ForeColor = TEXT;
        urlLabel.Location = new Point(S(16), S(646));
        urlLabel.Size = new Size(S(428), S(26));
        urlLabel.TextAlign = ContentAlignment.MiddleCenter;
        urlLabel.Text = "";
        urlLabel.Cursor = Cursors.Hand;
        // Клик по ссылке копирует её в буфер обмена
        urlLabel.Click += (s, e) =>
        {
            if (urlLabel.Text.Length == 0) return;
            try { Clipboard.SetText(urlLabel.Text); }
            catch { return; }
            // Короткая подсветка «скопировано»
            urlLabel.ForeColor = ACCENT_LIGHT;
            if (flashTimer == null)
            {
                flashTimer = new System.Windows.Forms.Timer();
                flashTimer.Tick += (t2, t3) => { flashTimer.Stop(); urlLabel.ForeColor = TEXT; };
            }
            flashTimer.Interval = 900;
            flashTimer.Stop();
            flashTimer.Start();
        };
        form.Controls.Add(urlLabel);

        hintLabel = new TLabel();
        hintLabel.Font = F(9, FontStyle.Regular);
        hintLabel.ForeColor = MUTED;
        hintLabel.Location = new Point(S(16), S(674));
        hintLabel.Size = new Size(S(428), S(44)); // в две строки, чтобы текст не обрезался
        hintLabel.TextAlign = ContentAlignment.MiddleCenter;
        hintLabel.Text = T("Наведи камеру телефона на QR-код — страница откроется сама.\nКлик по ссылке копирует её.",
                           "Point your phone camera at the QR code — the page opens by itself.\nClick the link to copy it.");
        form.Controls.Add(hintLabel);


        refreshTimer = new System.Windows.Forms.Timer();
        refreshTimer.Interval = 2000;
        refreshTimer.Tick += RefreshTick;

        // Проверка обновлений — когда окно уже показано (handle создан,
        // BeginInvoke работает); сама проверка идёт в фоновом потоке.
        form.Shown += (s, e) => CheckForUpdate();

        form.FormClosing += FormClosing;
    }

    // Логотип: синий скруглённый квадрат + белая стрелка вниз в «приёмник».
    static Bitmap BuildLogo(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            float s = size / 120f;

            var badge = new RectangleF(8 * s, 8 * s, 104 * s, 104 * s);
            using (var brush = new LinearGradientBrush(badge,
                FlyFileApp.ACCENT_DEEP, FlyFileApp.ACCENT_LIGHT,
                LinearGradientMode.ForwardDiagonal))
            using (var path = RoundedRect(badge, 28 * s))
                g.FillPath(brush, path);

            using (var penThin = new Pen(Color.White, 8 * s))
            {
                penThin.StartCap = LineCap.Round;
                penThin.EndCap = LineCap.Round;
                g.DrawLine(penThin, 32 * s, 92 * s, 88 * s, 92 * s); // приёмник
            }
            using (var pen = new Pen(Color.White, 10 * s))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, 60 * s, 26 * s, 60 * s, 58 * s);      // ствол стрелки
                g.DrawLines(pen, new PointF[] {
                    new PointF(44 * s, 56 * s),
                    new PointF(60 * s, 72 * s),
                    new PointF(76 * s, 56 * s) });                      // наконечник
            }
        }
        return bmp;
    }


    internal static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // Читаем настройки в переменные (вызывается ДО построения окна,
    // чтобы тихий автозапуск тоже знал папку, порт и код).
    static void ReadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string[] lines = File.ReadAllLines(SettingsPath);
                if (lines.Length >= 1 && lines[0].Trim().Length > 0) folder = lines[0].Trim();
                if (lines.Length >= 2)
                {
                    int p;
                    if (int.TryParse(lines[1].Trim(), out p) && p > 0 && p <= 65535) port = p;
                }
                if (lines.Length >= 3)
                {
                    bool b;
                    if (bool.TryParse(lines[2].Trim(), out b)) pinEnabled = b;
                }
                if (lines.Length >= 4)
                {
                    bool b;
                    if (bool.TryParse(lines[3].Trim(), out b)) autostartEnabled = b;
                }
                if (lines.Length >= 5) appPin = lines[4].Trim();
                if (lines.Length >= 6)
                {
                    bool b;
                    if (bool.TryParse(lines[5].Trim(), out b)) updateCheckEnabled = b;
                }
                if (lines.Length >= 7)
                {
                    string l = lines[6].Trim();
                    if (l == "ru" || l == "en") lang = l;
                }
            }
        }
        catch { }
    }

    // Формат: папка / порт / код вкл / автозапуск вкл / сам код / обновления вкл.
    static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            File.WriteAllLines(SettingsPath, new[]
            {
                folderField.Value.Trim(),
                portField.Value.Trim(),
                pinEnabled.ToString(),
                autostartEnabled.ToString(),
                appPin,
                updateCheckEnabled.ToString(),
                lang
            });
        }
        catch { }
    }

    // Один Random на всё приложение: на старом .NET два new Random() подряд
    // получают одинаковое зерно (по времени) и могли бы выдать один и тот же код.
    static readonly Random Rnd = new Random();

    static string GeneratePin()
    {
        return Rnd.Next(1000, 10000).ToString();
    }

    static string PinLabelText()
    {
        return T("Код: " + appPin + " · введи его на телефоне",
                 "Code: " + appPin + " · enter it on the phone");
    }

    // Включаем/выключаем код подключения.
    static void PinToggle(object sender, EventArgs e)
    {
        pinEnabled = pinCheckBox.Checked;
        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();
        pinLabel.Text = pinEnabled ? PinLabelText() : "";
        pinLabel.Visible = pinEnabled;
        SaveSettings();
    }

    // Автозапуск: прописка (или снятие прописки) в автозагрузке Windows.
    // При входе в систему запускается FlyFile.exe --autostart — сервер стартует
    // в фоне, без окна.
    static void AutostartToggle(object sender, EventArgs e)
    {
        autostartEnabled = autostartCheckBox.Checked;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (autostartEnabled)
                    key.SetValue("FlyFile", "\"" + Application.ExecutablePath + "\" --autostart");
                else
                    key.DeleteValue("FlyFile", false);
            }
        }
        catch { }
        SaveSettings();
    }

    // Обновления: галочку сохраняем; выключил — проверка просто не запускается.
    static void UpdateToggle(object sender, EventArgs e)
    {
        updateCheckEnabled = updateCheckBox.Checked;
        SaveSettings();
    }

    // Кнопка EN/RU в шапке: меняем язык, сохраняем выбор и перерисовываем надписи.
    static void LangToggle(object sender, EventArgs e)
    {
        lang = IsRu() ? "en" : "ru";
        SaveSettings();
        ApplyLanguage();
    }

    // Все надписи под текущий язык (вызывается при переключении).
    static void ApplyLanguage()
    {
        langButton.Text = IsRu() ? "RU" : "EN";
        barStatus.Text = T("· обмен файлами с телефоном", "· share files with your phone");
        lblFolder.Text = T("Папка сохранения", "Save folder");
        browseButton.Text = T("Обзор…", "Browse…");
        lblPort.Text = T("Порт", "Port");
        lblPortHint.Text = T("· телефон подключается по этому порту", "· phone connects on this port");
        pinCheckBox.Text = T("Код подключения", "Connection code");
        pinLabel.Text = pinEnabled ? PinLabelText() : "";
        autostartCheckBox.Text = T("Автозапуск при входе в Windows", "Start with Windows");
        updateCheckBox.Text = T("Проверять обновления", "Check for updates");
        runButton.Text = running ? T("Остановить сервер", "Stop server") : T("Запустить сервер", "Start server");
        qrWait.Text = T("Запусти сервер —\nздесь появится QR-код", "Start the server —\nthe QR code appears here");
        hintLabel.Text = T("Наведи камеру телефона на QR-код — страница откроется сама.\nКлик по ссылке копирует её.",
                           "Point your phone camera at the QR code — the page opens by itself.\nClick the link to copy it.");
        SetStatus();
    }

    // Статусная строка по состоянию сервера на текущем языке.
    static void SetStatus()
    {
        switch (statusState)
        {
            case 1:
                statusLabel.Text = pinEnabled
                    ? T("Сервер запущен. Код: " + appPin + " · папка: " + runDest,
                        "Server running. Code: " + appPin + " · folder: " + runDest)
                    : T("Сервер запущен. Файлы сохраняются в: " + runDest,
                        "Server running. Files are saved to: " + runDest);
                break;
            case 2:
                statusLabel.Text = T("Сервер остановлен.", "Server stopped.");
                break;
            case 3:
                statusLabel.Text = T("Сервер остановился. Проверь, не занят ли порт.",
                                     "Server stopped. Check if the port is in use.");
                break;
            case 4:
                statusLabel.Text = T("Сервер уже работал — подключились к нему.",
                                     "Server was already running — connected to it.");
                break;
            default:
                statusLabel.Text = T("Сервер не запущен.", "Server is not running.");
                break;
        }
    }

    // Сервер встроен в launcher как ресурс (csc /resource:FlyFileServer.exe,...).
    // Распаковываем его во временную папку по версии: каждая версия в своей
    // папке, поэтому запущенный старый сервер не блокирует новый файл.
    // Если ресурса нет (локальная сборка без встраивания) — берём внешний
    // FlyFileServer.exe рядом с launcher-ом.
    static string GetServerExe()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FlyFile", FlyFileVersion.Version);
        try
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("FlyFileServer.exe"))
            if (s != null)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "FlyFileServer.exe");
                using (FileStream f = File.Create(path)) s.CopyTo(f);
                return path;
            }
        }
        catch
        {
            // путь занят запущенным сервером той же версии — файл там уже есть,
            // и он тот же exe; используем его, а не падаем
            string path = Path.Combine(dir, "FlyFileServer.exe");
            if (File.Exists(path)) return path;
        }
        string ext = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyFileServer.exe");
        return File.Exists(ext) ? ext : null;
    }

    // Тихий запуск сервера без окна — для режима --autostart.
    static void StartServerSilent()
    {
        string serverExe = GetServerExe();
        if (serverExe == null) return;
        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();

        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.FileName = serverExe;
        psi.Arguments = "-port " + port + " -dest \"" + folder + "\"";
        // Код не светим в командной строке (она видна в диспетчере задач) —
        // передаём через переменную окружения, сервер читает FLYFILE_PIN.
        if (pinEnabled) psi.EnvironmentVariables["FLYFILE_PIN"] = appPin;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        try { System.Diagnostics.Process.Start(psi); }
        catch { }
    }

    // Режим консоли: FlyFile.exe --server [-port N -dest D -pin 1234] — сервер
    // в фоне, без окна; аргументы проходят как было у FlyFileServer.exe.
    static void RunServerConsole(string[] args)
    {
        string serverExe = GetServerExe();
        if (serverExe == null) return;
        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.FileName = serverExe;
        psi.Arguments = string.Join(" ", args, 2, args.Length - 2);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        try
        {
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p.WaitForExit();
                Environment.Exit(p.ExitCode);
            }
        }
        catch { Environment.Exit(1); }
    }

    static void BrowseClick(object sender, EventArgs e)
    {
        using (var dialog = new FolderBrowserDialog())
        {
            if (Directory.Exists(folderField.Value)) dialog.SelectedPath = folderField.Value;
            if (dialog.ShowDialog(form) == DialogResult.OK)
            {
                folderField.Value = dialog.SelectedPath;
                SaveSettings();
            }
        }
    }

    static void RunClick(object sender, EventArgs e)
    {
        if (running)
        {
            StopServer();
            return;
        }

        int p;
        if (!int.TryParse(portField.Value.Trim(), out p) || p < 1 || p > 65535)
        {
            MessageBox.Show(form, T("Порт должен быть числом от 1 до 65535.",
                                    "Port must be a number from 1 to 65535."), "FlyFile");
            return;
        }
        port = p;

        string dest = folderField.Value.Trim();
        if (dest.Length == 0)
        {
            MessageBox.Show(form, T("Укажи папку для сохранения.",
                                    "Choose a folder to save files."), "FlyFile");
            return;
        }

        string serverExe = GetServerExe();
        if (serverExe == null)
        {
            MessageBox.Show(form, T("Не удалось получить сервер FlyFile.",
                                    "Could not get the FlyFile server."), "FlyFile");
            return;
        }

        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();

        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.FileName = serverExe;
        psi.Arguments = "-port " + p + " -dest \"" + dest + "\"";
        // Код — через переменную окружения, а не в командной строке (см. StartServerSilent).
        if (pinEnabled) psi.EnvironmentVariables["FLYFILE_PIN"] = appPin;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;

        try
        {
            server = System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(form, T("Не удалось запустить сервер: " + ex.Message,
                                    "Could not start the server: " + ex.Message), "FlyFile");
            return;
        }

        running = true;
        runDest = dest;
        statusState = 1;
        runButton.Text = T("Остановить сервер", "Stop server");
        folderField.Enabled = false;
        portField.Enabled = false;
        browseButton.Enabled = false;
        SetStatus();
        statusDot.ForeColor = ACCENT_LIGHT;
        qrWait.Visible = false;
        SaveSettings();
        refreshTimer.Start();
        RefreshTick(null, null);
    }

    static void StopServer()
    {
        refreshTimer.Stop();
        try
        {
            if (server != null && !server.HasExited) server.Kill();
        }
        catch { }
        server = null;
        running = false;
        statusState = 2;
        runButton.Text = T("Запустить сервер", "Start server");
        folderField.Enabled = true;
        portField.Enabled = true;
        browseButton.Enabled = true;
        SetStatus();
        statusDot.ForeColor = MUTED;
        urlLabel.Text = "";
        lastQrUrl = "";
        qrWait.Visible = true;
        if (qrBox.Image != null)
        {
            var old = qrBox.Image;
            qrBox.Image = null;
            old.Dispose();
        }
    }

    // Если сервер уже работает на этом порту (автозапуск, перезапуск после краша) —
    // подключаемся к нему вместо запуска второго на том же порту: покажем
    // адрес и QR-код, кнопка «Остановить» будет останавливать именно его.
    static void TryAdoptRunningServer()
    {
        try
        {
            string info = Fetch("http://127.0.0.1:" + port + "/info", 800);
            if (info.Length == 0) return;
            // Подхватываем только свой сервер: /info обязан содержать поле "url"
            // (у любого чужого HTTP-сервера на этом порту его нет).
            if (ExtractJsonString(info, "url").Length == 0) return;
            var procs = System.Diagnostics.Process.GetProcessesByName("FlyFileServer");
            if (procs.Length == 0) return; // сам сервер не найден — не считаем это своим
            server = procs[0]; // хендл, чтобы кнопка «Остановить» сработала
            running = true;
            runDest = folderField.Value.Trim();
            statusState = 4;
            runButton.Text = T("Остановить сервер", "Stop server");
            folderField.Enabled = false;
            portField.Enabled = false;
            browseButton.Enabled = false;
            statusDot.ForeColor = ACCENT_LIGHT;
            SetStatus();
            qrWait.Visible = false;
            refreshTimer.Start();
            RefreshTick(null, null);
        }
        catch { }
    }

    // Опрос сервера вынесен в фоновый поток: сетевые задержки (или мёртвый
    // сервер с таймаутом 3 с) больше не подтормаживают окно. Результаты
    // возвращаются в поток окна через BeginInvoke.
    static void RefreshTick(object s, EventArgs e)
    {
        if (!running || server != null && server.HasExited)
        {
            // Сервер сам умер (например, порт занят) — возвращаем окно в исходное состояние.
            StopServer();
            statusState = 3;
            SetStatus();
            return;
        }
        if (refreshInFlight) return; // предыдущий опрос ещё идёт — пропускаем тик
        refreshInFlight = true;

        int myPort = port;
        string base_url = "http://127.0.0.1:" + myPort;
        var worker = new Thread(() =>
        {
            try
            {
                string info = Fetch(base_url + "/info");
                // Ответ вида {"url":"http://192.168.1.5:8765","dest":"..."} — вытаскиваем url.
                string url = ExtractJsonString(info, "url");
                if (url.Length == 0) return;

                // QR перерисовываем только если адрес сменился — не качаем картинку зря.
                byte[] qr = null;
                if (url != lastQrUrl) qr = FetchBytes(base_url + "/qr");

                try
                {
                    form.BeginInvoke(new Action(() =>
                    {
                        if (!running) return; // окно успело закрыться/остановить сервер
                        urlLabel.Text = url;
                        if (qr != null)
                        {
                            lastQrUrl = url;
                            // Копию НЕ удаляем после присваивания — она живёт в PictureBox.
                            using (var ms = new MemoryStream(qr))
                            using (var img = Image.FromStream(ms))
                            {
                                var copy = new Bitmap(img);
                                var old = qrBox.Image;
                                qrBox.Image = copy;
                                if (old != null) old.Dispose();
                            }
                        }
                    }));
                }
                catch { }
            }
            catch
            {
                // Сервер ещё поднимается — просто попробуем в следующий тик.
            }
            finally
            {
                refreshInFlight = false;
            }
        });
        worker.IsBackground = true;
        worker.Start();
    }

    static string Fetch(string url, int timeoutMs = 3000)
    {
        var req = HttpWebRequest.Create(url);
        req.Timeout = timeoutMs;
        using (var resp = req.GetResponse())
        using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            return reader.ReadToEnd();
    }

    static byte[] FetchBytes(string url)
    {
        var req = HttpWebRequest.Create(url);
        req.Timeout = 3000;
        // /qr теперь требует PIN — передаём его заголовком, иначе получим 401.
        if (appPin.Length > 0) req.Headers["X-Pin"] = appPin;
        using (var resp = req.GetResponse())
        using (var stream = resp.GetResponseStream())
        {
            var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
    }

    static string ExtractJsonString(string json, string key)
    {
        int idx = json.IndexOf("\"" + key + "\":\"");
        if (idx < 0) return "";
        int start = idx + key.Length + 4;
        int end = json.IndexOf("\"", start);
        if (end < 0) return "";
        return json.Substring(start, end - start);
    }

    // — Обновления через GitHub Releases API
    //
    // Тихо спрашиваем последний релиз (фоновый поток, окно не блокируем). Если
    // тег новее нашей версии — показываем уведомление «Обновить / Отмена»; по
    // кнопке качаем новый FlyFile.exe и подменяем себя скриптом-помощником
    // (exe нельзя перезаписать во время работы — скрипт дожидаётся выхода и
    // запускает заново). Сеть недоступна / API лимит — молча пропускаем.

    static void CheckForUpdate()
    {
        if (!updateCheckEnabled || updateOffered) return;
        var worker = new Thread(() =>
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)HttpWebRequest.Create(
                    "https://api.github.com/repos/kowareyuu-was-broken/FlyFile/releases/latest");
                req.Timeout = 5000;
                req.UserAgent = "FlyFile " + FlyFileVersion.Version;
                string json;
                using (var resp = req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    json = reader.ReadToEnd();

                string tag = ExtractJsonString(json, "tag_name");
                if (tag.Length == 0) return;
                string latest = tag.StartsWith("v") ? tag.Substring(1) : tag;
                if (!IsNewer(latest, FlyFileVersion.Version)) return;

                updateVersion = latest;
                updateUrl = ExtractAssetUrl(json, "FlyFile.exe");
                if (updateUrl.Length == 0) return; // в релизе нет exe — обновляться нечем
                updateOffered = true;
                try { form.BeginInvoke(new Action(() => OfferUpdate())); }
                catch { } // окно успело закрыться — уведомление не показано
            }
            catch { } // сети нет / лимит API — пропускаем проверку
        });
        worker.IsBackground = true;
        worker.Start();
    }

    static void OfferUpdate()
    {
        DialogResult r = MessageBox.Show(form,
            T("Доступна версия FlyFile " + updateVersion + ".\nОбновить сейчас?",
              "FlyFile " + updateVersion + " is available.\nUpdate now?"),
            "FlyFile", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (r != DialogResult.Yes) return;
        var worker = new Thread(() => DownloadAndUpdate());
        worker.IsBackground = true;
        worker.Start();
    }

    static void DownloadAndUpdate()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "FlyFile-update.exe");
        try
        {
            SetStatus(T("Скачивание обновления…", "Downloading update…"));
            var req = (HttpWebRequest)HttpWebRequest.Create(updateUrl);
            req.Timeout = 300000;
            req.UserAgent = "FlyFile " + FlyFileVersion.Version;
            using (var resp = req.GetResponse())
            using (Stream inStream = resp.GetResponseStream())
            using (FileStream outStream = File.Create(tmp))
            {
                byte[] buf = new byte[64 * 1024];
                long total = resp.ContentLength;
                long got = 0;
                int n;
                while ((n = inStream.Read(buf, 0, buf.Length)) > 0)
                {
                    outStream.Write(buf, 0, n);
                    got += n;
                    if (total > 0)
                    {
                        int shown = (int)(got * 100 / total);
                        if (shown != lastPct)
                        {
                            lastPct = shown;
                            SetStatus(T("Скачивание обновления… " + shown + "%",
                                       "Downloading update… " + shown + "%"));
                        }
                    }
                }
            }
            StartUpdateHelper(tmp);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            SetStatus(T("Не удалось скачать обновление — попробуй позже.",
                        "Could not download the update — try later."));
        }
    }

    // exe нельзя перезаписать, пока он работает: скрипт-помощник дожидаётся
    // выхода launcher-а, копирует новый файл на место и запускает его заново.
    // Если копирование не удалось (нет прав) — старый exe на месте, запускаем его:
    // приложение не исчезает.
    static void StartUpdateHelper(string newExe)
    {
        if (running) StopServer(); // старый сервер останавливаем: новый поднимет свой
        string self = Application.ExecutablePath;
        string script = Path.Combine(Path.GetTempPath(), "FlyFile-update.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            "taskkill /pid " + System.Diagnostics.Process.GetCurrentProcess().Id + " /f >nul 2>&1\r\n" +
            "copy /y \"" + newExe + "\" \"" + self + "\" >nul 2>&1\r\n" +
            "start \"\" \"" + self + "\"\r\n");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + script + "\"");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        try { System.Diagnostics.Process.Start(psi); }
        catch { }
        Environment.Exit(0);
    }

    // Обновляем подпись в статусной строке из фонового потока.
    static void SetStatus(string text)
    {
        try { form.BeginInvoke(new Action(() => { statusLabel.Text = text; })); }
        catch { }
    }

    // Сравниваем версии по числовым частям: 1.0.1 > 1.0.0, 1.10 > 1.9.
    static bool IsNewer(string latest, string current)
    {
        string[] a = latest.Split('.');
        string[] b = current.Split('.');
        int n = Math.Max(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < a.Length ? ParseVersionPart(a[i]) : 0;
            int y = i < b.Length ? ParseVersionPart(b[i]) : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    static int ParseVersionPart(string s)
    {
        int v;
        return int.TryParse(s, out v) ? v : 0;
    }

    // Достаём browser_download_url ассета с именем name (JSON парсер не нужен —
    // вытаскиваем подстроку после имени ассета).
    static string ExtractAssetUrl(string json, string name)
    {
        int idx = json.IndexOf("\"name\":\"" + name + "\"");
        if (idx < 0) return "";
        return ExtractJsonString(json.Substring(idx), "browser_download_url");
    }

    static void FormClosing(object sender, FormClosingEventArgs e)
    {
        SaveSettings();
        if (running) StopServer(); // закрываем окно — останавливаем сервер
    }

    // — Переезд окна на монитор с другим DPI (PerMonitorV2)
    //
    // Все координаты строились через S() при старте окна. При смене DPI
    // (WM_DPICHANGED) пересчитываем их отношением нового масштаба к старому:
    // шрифты, позиции, размеры и картинку, нарисованную под старый масштаб.
    internal static void ApplyDpi(int dpi, Rectangle suggested) // вызывает FlyForm при смене монитора
    {
        if (dpi <= 0 || form == null) return;
        float newScale = dpi / 96f;
        float ratio = newScale / Scale;
        if (Math.Abs(ratio - 1f) < 0.01f) return; // DPI не изменился — нечего делать
        Scale = newScale;

        if (suggested != Rectangle.Empty && suggested.Width > 0 && suggested.Height > 0)
            form.Bounds = suggested; // Windows подсказал, где окну быть на новом мониторе
        else
            form.Bounds = new Rectangle(form.Left, form.Top,
                (int)Math.Round(form.Width * ratio), (int)Math.Round(form.Height * ratio));

        ScaleFonts(form.Controls, ratio);
        ScaleBounds(form.Controls, ratio);

        // Логотип в шапке — растровый, перерисовываем под новый размер.
        // QR-код в PictureBox с Zoom подтянется сам.
        if (barLogo != null && barLogo.Image != null)
        {
            var old = barLogo.Image;
            barLogo.Image = BuildLogo(barLogo.Width);
            old.Dispose();
        }
        form.Invalidate(true);
    }

    static void ScaleFonts(Control.ControlCollection controls, float ratio)
    {
        foreach (Control c in controls)
        {
            // Шрифт, унаследованный от родителя, не трогаем: родитель уже
            // отмасштабирован, повторный проход удвоил бы кегль.
            Control parent = c.Parent;
            bool inherited = parent != null && c.Font == parent.Font;
            if (!inherited && c.Font != null && c.Font.Size > 0)
            {
                // Кегль округляем до четвертей point.
                float size = (float)Math.Round(c.Font.Size * ratio * 4f) / 4f;
                c.Font = new Font(c.Font.FontFamily, size, c.Font.Style);
            }
            if (c.HasChildren) ScaleFonts(c.Controls, ratio);
        }
    }

    static void ScaleBounds(Control.ControlCollection controls, float ratio)
    {
        foreach (Control c in controls)
        {
            // Сначала дети: RoundedField.OnResize пересчитает внутренние
            // поля уже под новый размер родителя.
            if (c.HasChildren) ScaleBounds(c.Controls, ratio);
            c.Location = new Point((int)Math.Round(c.Left * ratio), (int)Math.Round(c.Top * ratio));
            c.Size = new Size((int)Math.Round(c.Width * ratio), (int)Math.Round(c.Height * ratio));
        }
    }
}

// Форма с двойной буферизацией — фон и рамка перерисовываются без мерцания.
class FlyForm : Form
{
    const int WM_DPICHANGED = 0x02E0; // переместили окно на монитор с другим DPI

    public FlyForm()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoScaleMode = AutoScaleMode.None; // масштабируем сами (DPI-масштаб в Main)
    }

    // Смена монитора: Windows шлёт WM_DPICHANGED с новым DPI и подсказкой,
    // где окну быть. Пересчитываем всю раскладку под новый масштаб.
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED)
        {
            int dpi = m.WParam.ToInt32() & 0xFFFF;
            try
            {
                RECT r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                FlyFileApp.ApplyDpi(dpi, new Rectangle(r.left, r.top,
                    r.right - r.left, r.bottom - r.top));
            }
            catch
            {
                FlyFileApp.ApplyDpi(dpi, Rectangle.Empty);
            }
        }
        base.WndProc(ref m);
    }

    // Окно могло открыться на мониторе с другим DPI, чем системный при старте:
    // сверяемся с реальным DPI этого окна и пересчитываем раскладку.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            uint dpi = FlyFileApp.GetDpiForWindow(Handle);
            if (dpi != 0 && Math.Abs(dpi / 96f - FlyFileApp.Scale) > 0.01f)
                FlyFileApp.ApplyDpi((int)dpi, Rectangle.Empty);
        }
        catch { } // на старых Win10 функции нет — оставляем раскладку как построили
    }
}

// RECT из lParam сообщения WM_DPICHANGED (suggested-прямоугольник окна).
// Поля заполняет Marshal.PtrToStructure — компилятор этого не видит,
// поэтому CS0649 («не присваивались») — ложное срабатывание, игнорируем.
struct RECT
{
    public int left, top, right, bottom;
}

// Метка без «прямоугольника» позади текста: фон берём у родителя,
// а не у системного светло-серого BackColor по умолчанию.
class TLabel : Label
{
    public TLabel() { DoubleBuffered = true; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Parent != null)
            using (var brush = new SolidBrush(Parent.BackColor))
                e.Graphics.FillRectangle(brush, e.ClipRectangle);
    }
}

// Кнопка действия: цельная заливка акцентом; Ghost — тихий вторичный вариант.
class ActionButton : Control
{
    public int Radius = 10;
    public bool Ghost;
    bool hovered;

    public ActionButton(string text, int x, int y, int w, int h)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        Location = new Point(x, y);
        Size = new Size(w, h);
        Cursor = Cursors.Hand;
        MouseEnter += (s, e) => { hovered = true; Invalidate(); };
        MouseLeave += (s, e) => { hovered = false; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = FlyFileApp.RoundedRect(r, Radius))
        {
            if (Ghost)
            {
                using (var fill = new SolidBrush(FlyFileApp.FIELD))
                    e.Graphics.FillPath(fill, path);
                using (var pen = new Pen(hovered ? FlyFileApp.ACCENT_LIGHT : FlyFileApp.BORDER, 1f))
                    e.Graphics.DrawPath(pen, path);
            }
            else
            {
                using (var fill = new SolidBrush(hovered ? FlyFileApp.ACCENT_LIGHT : FlyFileApp.ACCENT))
                    e.Graphics.FillPath(fill, path);
            }
        }

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        var textColor = Ghost ? (hovered ? FlyFileApp.TEXT : FlyFileApp.MUTED) : Color.White;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, textColor, flags);
    }
}

// Маленькая кнопка на верхней панели (свернуть/закрыть), тоже скруглённая.
class GlyphButton : Control
{
    public int Radius = 8;
    bool hovered;

    public GlyphButton(string glyph, int x, int y)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = glyph;
        Location = new Point(x, y);
        Size = new Size(30, 30);
        Font = new Font("Segoe UI", FlyFileApp.S(9));
        MouseEnter += (s, e) => { hovered = true; Invalidate(); };
        MouseLeave += (s, e) => { hovered = false; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        Color bg = hovered ? FlyFileApp.ACCENT_DEEP : FlyFileApp.PANEL;
        Color fg = hovered ? Color.White : FlyFileApp.MUTED;
        using (var path = FlyFileApp.RoundedRect(r, Radius))
        using (var brush = new SolidBrush(bg))
            e.Graphics.FillPath(brush, path);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg, flags);
    }
}

// Чекбокс в тёмной палитре: рисуем сами, системный вид не подходит.
class DarkCheck : Control
{
    public bool Checked;
    bool hovered;

    public DarkCheck()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = new Font("Segoe UI", FlyFileApp.S(9));
        Height = FlyFileApp.S(22);
        Cursor = Cursors.Hand;
        MouseEnter += (s, e) => { hovered = true; Invalidate(); };
        MouseLeave += (s, e) => { hovered = false; Invalidate(); };
    }

    public event EventHandler CheckedChanged;

    void Toggle()
    {
        Checked = !Checked;
        Invalidate();
        if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Toggle();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float s = FlyFileApp.Scale; // квадратик, галочка и отступ растут вместе с DPI
        var box = new RectangleF(0, 2 * s, 16 * s, 16 * s);
        using (var path = FlyFileApp.RoundedRect(box, 5 * s))
        using (var brush = new SolidBrush(Checked ? FlyFileApp.ACCENT_DEEP : FlyFileApp.FIELD))
        using (var pen = new Pen(Checked ? FlyFileApp.ACCENT_LIGHT : FlyFileApp.BORDER, s))
        {
            e.Graphics.FillPath(brush, path);
            e.Graphics.DrawPath(pen, path);
        }
        if (Checked)
        {
            using (var pen = new Pen(Color.White, 2 * s))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                e.Graphics.DrawLine(pen, 4 * s, 10 * s, 7 * s, 13 * s);
                e.Graphics.DrawLine(pen, 7 * s, 13 * s, 12 * s, 7 * s);
            }
        }
        Color fg = hovered ? Color.White : FlyFileApp.TEXT;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        int pad = FlyFileApp.S(22);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(pad, 0, Width - pad, Height), fg, flags);
    }
}

// Поле ввода в тёмно-синей «капсуле» со скруглёнными углами.
class RoundedField : Control
{
    public TextBox Box;
    public int Radius = 10;

    public RoundedField()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Box = new TextBox();
        Box.BorderStyle = BorderStyle.None;
        Box.BackColor = FlyFileApp.FIELD;
        Box.ForeColor = FlyFileApp.TEXT;
        Controls.Add(Box);
    }

    // Значение поля (у Control.Text нет виртуального сеттера — свой интерфейс).
    public string Value
    {
        get { return Box.Text; }
        set { Box.Text = value; }
    }

    public new bool Enabled
    {
        get { return base.Enabled; }
        set
        {
            base.Enabled = value;
            Box.Enabled = value;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int pad = FlyFileApp.S(10);
        Box.Location = new Point(pad, (Height - Box.PreferredHeight) / 2);
        Box.Size = new Size(Width - pad * 2, Box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = FlyFileApp.RoundedRect(r, Radius))
        using (var brush = new SolidBrush(FlyFileApp.FIELD))
        using (var pen = new Pen(FlyFileApp.BORDER, 1f))
        {
            e.Graphics.FillPath(brush, path);
            e.Graphics.DrawPath(pen, path);
        }
    }
}

// Карточка со скруглёнными углами и тонкой рамкой.
class CardPanel : Panel
{
    public int Radius = 14;

    public CardPanel() { DoubleBuffered = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = FlyFileApp.RoundedRect(r, Radius))
        {
            using (var brush = new SolidBrush(BackColor))
                e.Graphics.FillPath(brush, path);
            using (var pen = new Pen(FlyFileApp.BORDER, 1f))
                e.Graphics.DrawPath(pen, path);
        }
    }
}



