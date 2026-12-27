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
using System.Threading;
using Microsoft.Win32;

class FlyFileApp
{
    static readonly string SettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "FlyFile", "settings.txt");

    // Ссылки для кнопок внизу окна.
    static readonly string DonateUrl = "https://www.donationalerts.com/r/kowareyuu";
    static readonly string TelegramUrl = "https://t.me/kowareyuuwasbroken";

    // Палитра: тёмно-синяя с фиолетовым акцентом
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
    internal static readonly Color PURPLE = Color.FromArgb(0x94, 0x00, 0xd3);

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
    static GradientButton runButton, browseButton;
    static GlyphButton minButton, closeButton;
    static Label statusLabel, urlLabel, hintLabel, statusDot;
    static Label qrWait, pinLabel;
    static DarkCheck pinCheckBox, autostartCheckBox;
    static PictureBox qrBox, barLogo;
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

    // Защита от двух копий окна и от наложения опросов
    static Mutex instanceMutex;
    static volatile bool refreshInFlight;

    static void Main()
    {
        // Реальный DPI системы (125% => 1.25). На старых Windows функции нет — тогда 1.
        try { Scale = GetDpiForSystem() / 96f; }
        catch { Scale = 1f; }

        ReadSettings();

        // Тихий режим автозапуска: сервер в фон, без окна и без интерфейса.
        foreach (string arg in Environment.GetCommandLineArgs())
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
            MessageBox.Show("FlyFile уже запущен — посмотри на панели задач.", "FlyFile");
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
        form.ClientSize = new Size(S(460), S(746)); // выше: в карточке теперь 4 настройки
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
        titleBar.Paint += (s, e) =>
        {
            var strip = new Rectangle(0, titleBar.Height - S(3), titleBar.Width, S(3));
            using (var brush = new LinearGradientBrush(strip, ACCENT_DEEP, PURPLE, LinearGradientMode.Horizontal))
                e.Graphics.FillRectangle(brush, strip);
        };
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

        var barStatus = new TLabel();
        barStatus.Text = "· обмен файлами с телефоном";
        barStatus.Font = F(9, FontStyle.Regular);
        barStatus.ForeColor = MUTED;
        barStatus.Location = new Point(S(128), S(17));
        barStatus.AutoSize = true;
        titleBar.Controls.Add(barStatus);

        minButton = new GlyphButton("—", S(392), S(9));
        minButton.Click += (s, e) => form.WindowState = FormWindowState.Minimized;
        titleBar.Controls.Add(minButton);

        closeButton = new GlyphButton("✕", S(426), S(9));
        closeButton.Click += (s, e) => form.Close();
        titleBar.Controls.Add(closeButton);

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

        // — Карточка настроек: папка, порт, код подключения, автозапуск
        var card = new CardPanel();
        card.Location = new Point(S(16), S(66));
        card.Size = new Size(S(428), S(200));
        card.BackColor = CARD;
        form.Controls.Add(card);

        var lblFolder = new TLabel();
        lblFolder.Text = "Папка сохранения";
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

        browseButton = new GradientButton("Обзор…", S(334), S(32), S(80), S(32));
        browseButton.Font = F(9, FontStyle.Regular);
        browseButton.Click += BrowseClick;
        card.Controls.Add(browseButton);

        var lblPort = new TLabel();
        lblPort.Text = "Порт";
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

        var lblPortHint = new TLabel();
        lblPortHint.Text = "· телефон подключается по этому порту";
        lblPortHint.Font = F(9, FontStyle.Regular);
        lblPortHint.ForeColor = MUTED;
        lblPortHint.Location = new Point(S(162), S(98));
        lblPortHint.AutoSize = true;
        card.Controls.Add(lblPortHint);

        // — Код подключения: телефон вводит его при первом заходе на страницу.
        // В QR-код он уже встроен, так что сканер подхватит его сам.
        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();
        pinCheckBox = new DarkCheck();
        pinCheckBox.Text = "Код подключения";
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
        autostartCheckBox.Text = "Автозапуск при входе в Windows";
        autostartCheckBox.Location = new Point(S(14), S(170));
        autostartCheckBox.Checked = autostartEnabled;
        autostartCheckBox.CheckedChanged += AutostartToggle;
        card.Controls.Add(autostartCheckBox);

        // — Запуск
        runButton = new GradientButton("Запустить сервер", S(16), S(278), S(428), S(48));
        runButton.Font = F(11, FontStyle.Bold);
        runButton.Click += RunClick;
        form.Controls.Add(runButton);

        // Индикатор состояния: цветная точка + текст (одинаковый шрифт и базовая линия)
        statusDot = new TLabel();
        statusDot.Text = "●";
        statusDot.Font = F(9, FontStyle.Regular);
        statusDot.ForeColor = MUTED;
        statusDot.Location = new Point(S(16), S(338));
        statusDot.AutoSize = true;
        form.Controls.Add(statusDot);

        statusLabel = new TLabel();
        statusLabel.Font = F(9, FontStyle.Regular);
        statusLabel.ForeColor = MUTED;
        statusLabel.Location = new Point(S(32), S(334));
        statusLabel.Size = new Size(S(412), S(44));
        statusLabel.Text = "Сервер не запущен.";
        form.Controls.Add(statusLabel);

        // — QR-код в рамке с градиентом
        var qrFrame = new GradientPanel();
        qrFrame.Location = new Point(S(114), S(384));
        qrFrame.Size = new Size(S(232), S(232));
        qrFrame.BackColor = PANEL; // градиент теперь по умолчанию у GradientPanel // фон для вложенных меток (саму панель рисует градиент)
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
        qrWait.Text = "Запусти сервер —\nздесь появится QR-код";
        qrFrame.Controls.Add(qrWait);

        urlLabel = new TLabel();
        urlLabel.Font = F(9, FontStyle.Bold);
        urlLabel.ForeColor = TEXT;
        urlLabel.Location = new Point(S(16), S(622));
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
        hintLabel.Location = new Point(S(16), S(650));
        hintLabel.Size = new Size(S(428), S(44)); // в две строки, чтобы текст не обрезался
        hintLabel.TextAlign = ContentAlignment.MiddleCenter;
        hintLabel.Text = "Наведи камеру телефона на QR-код — страница откроется сама.\nКлик по ссылке копирует её.";
        form.Controls.Add(hintLabel);

        // — Ссылки внизу окна: поддержать автора и телеграм-канал
        var donateButton = new LinkButton("♥  Поддержать автора", DonateUrl, S(16), S(704), S(190), S(32));
        form.Controls.Add(donateButton);
        var tgButton = new LinkButton("Telegram", TelegramUrl, BuildTelegramIcon(), S(254), S(704), S(190), S(32));
        form.Controls.Add(tgButton);

        refreshTimer = new System.Windows.Forms.Timer();
        refreshTimer.Interval = 2000;
        refreshTimer.Tick += RefreshTick;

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

    // Логотип Telegram для кнопки: синий круг + белый самолётик.
    // PNG отрисован из того же SVG, что и на сайте страницы для телефона
    // (градиент #2AABEE -> #229ED9 + путь самолётика simple-icons), 128x128 —
    // при сжатии до 20-30 px картинка чёткая. Вшит base64-строкой: окно
    // остаётся одним файлом без внешних ресурсов.
    static readonly string TelegramIconPng =
        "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";


    static Bitmap BuildTelegramIcon()
    {
        using (var ms = new MemoryStream(Convert.FromBase64String(TelegramIconPng)))
        using (var img = Image.FromStream(ms))
        {
            var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.DrawImage(img, 0, 0, img.Width, img.Height);
            return bmp;
        }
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
            }
        }
        catch { }
    }

    // Формат: папка / порт / код вкл / автозапуск вкл / сам код.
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
                appPin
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
        return "Код: " + appPin + " · введи его на телефоне";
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

    // Тихий запуск сервера без окна — для режима --autostart.
    static void StartServerSilent()
    {
        string serverExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyFileServer.exe");
        if (!File.Exists(serverExe)) return;
        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();

        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.FileName = serverExe;
        psi.Arguments = "-port " + port + " -dest \"" + folder + "\"";
        if (pinEnabled) psi.Arguments += " -pin " + appPin;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        try { System.Diagnostics.Process.Start(psi); }
        catch { }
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
            MessageBox.Show(form, "Порт должен быть числом от 1 до 65535.", "FlyFile");
            return;
        }
        port = p;

        string dest = folderField.Value.Trim();
        if (dest.Length == 0)
        {
            MessageBox.Show(form, "Укажи папку для сохранения.", "FlyFile");
            return;
        }

        string serverExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyFileServer.exe");
        if (!File.Exists(serverExe))
        {
            MessageBox.Show(form, "Рядом с FlyFile.exe должен лежать FlyFileServer.exe.", "FlyFile");
            return;
        }

        if (pinEnabled && appPin.Length == 0) appPin = GeneratePin();

        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.FileName = serverExe;
        psi.Arguments = "-port " + p + " -dest \"" + dest + "\"";
        if (pinEnabled) psi.Arguments += " -pin " + appPin;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;

        try
        {
            server = System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(form, "Не удалось запустить сервер: " + ex.Message, "FlyFile");
            return;
        }

        running = true;
        runButton.Text = "Остановить сервер";
        folderField.Enabled = false;
        portField.Enabled = false;
        browseButton.Enabled = false;
        statusLabel.Text = pinEnabled
            ? "Сервер запущен. Код: " + appPin + " · папка: " + dest
            : "Сервер запущен. Файлы сохраняются в: " + dest;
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
        runButton.Text = "Запустить сервер";
        folderField.Enabled = true;
        portField.Enabled = true;
        browseButton.Enabled = true;
        statusLabel.Text = "Сервер остановлен.";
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
            var procs = System.Diagnostics.Process.GetProcessesByName("FlyFileServer");
            if (procs.Length > 0) server = procs[0]; // хендл, чтобы кнопка «Остановить» сработала
            running = true;
            runButton.Text = "Остановить сервер";
            folderField.Enabled = false;
            portField.Enabled = false;
            browseButton.Enabled = false;
            statusDot.ForeColor = ACCENT_LIGHT;
            statusLabel.Text = "Сервер уже работал — подключились к нему.";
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
            statusLabel.Text = "Сервер остановился. Проверь, не занят ли порт.";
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

// Кнопка со скруглёнными углами и градиентом.
class GradientButton : Control
{
    public Color GradientFrom = FlyFileApp.ACCENT;
    public Color GradientTo = FlyFileApp.ACCENT_LIGHT;
    public int Radius = 12;
    bool hovered;

    public GradientButton(string text, int x, int y, int w, int h)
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
        using (var brush = new LinearGradientBrush(r,
            hovered ? GradientTo : GradientFrom,
            hovered ? GradientFrom : GradientTo,
            LinearGradientMode.ForwardDiagonal))
            e.Graphics.FillPath(brush, path);

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.White, flags);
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

// Панель с градиентной заливкой (скруглённая рамка вокруг QR-кода).
class GradientPanel : Panel
{
    public Color GradientFrom = FlyFileApp.ACCENT_DEEP;
    public Color GradientTo = FlyFileApp.PURPLE;
    public int Radius = 14;

    public GradientPanel() { DoubleBuffered = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = FlyFileApp.RoundedRect(r, Radius))
        using (var brush = new LinearGradientBrush(r, GradientFrom, GradientTo, LinearGradientMode.ForwardDiagonal))
            e.Graphics.FillPath(brush, path);
    }
}

// Кнопка-ссылка внизу окна: значок + подпись, открывает страницу в браузере
// по умолчанию (DonationAlerts, Telegram-канал и т.п.).
class LinkButton : Control
{
    readonly string url;
    readonly Bitmap logo; // иконка слева от подписи (логотип Telegram), может отсутствовать
    int radius = 10;
    bool hovered;

    public LinkButton(string text, string url, int x, int y, int w, int h)
        : this(text, url, null, x, y, w, h)
    {
    }

    public LinkButton(string text, string url, Bitmap icon, int x, int y, int w, int h)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.url = url;
        logo = icon;
        Text = text;
        Location = new Point(x, y);
        Size = new Size(w, h);
        Font = new Font("Segoe UI", FlyFileApp.S(9));
        Cursor = Cursors.Hand;
        MouseEnter += (s, e) => { hovered = true; Invalidate(); };
        MouseLeave += (s, e) => { hovered = false; Invalidate(); };
        Click += (s, e) => OpenUrl();
    }

    void OpenUrl()
    {
        // Ссылки задаются на этапе сборки (Telegram, DonationAlerts) — ветки
        // «ссылка не задана» не существует, мёртвый код не храним.
        try
        {
            // UseShellExecute=true — откроем в браузере/приложении по умолчанию.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(FlyFileApp.form, "Не удалось открыть ссылку: " + ex.Message, "FlyFile");
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        Color bg = hovered ? FlyFileApp.ACCENT_DEEP : FlyFileApp.CARD;
        Color border = hovered ? FlyFileApp.ACCENT_LIGHT : FlyFileApp.BORDER;
        Color fg = hovered ? Color.White : FlyFileApp.TEXT;
        using (var path = FlyFileApp.RoundedRect(r, radius))
        using (var brush = new SolidBrush(bg))
        using (var pen = new Pen(border, 1f))
        {
            e.Graphics.FillPath(brush, path);
            e.Graphics.DrawPath(pen, path);
        }
        // Иконка и подпись центрируются вместе как одна группа
        int iconSize = logo != null ? FlyFileApp.S(20) : 0;
        int gap = logo != null ? FlyFileApp.S(6) : 0;
        Size textSize = TextRenderer.MeasureText(Text, Font);
        float left = (Width - textSize.Width - iconSize - gap) / 2f;
        if (logo != null)
        {
            int iconTop = (Height - iconSize) / 2;
            var oldMode = e.Graphics.InterpolationMode;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic; // сжатие 128px без «лесенок»
            e.Graphics.DrawImage(logo, new Rectangle((int)left, iconTop, iconSize, iconSize));
            e.Graphics.InterpolationMode = oldMode;
            left += iconSize + gap;
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle((int)left, 0, textSize.Width + FlyFileApp.S(8), Height), fg, flags);
    }
}
