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
    static PictureBox qrBox;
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

        var barLogo = new PictureBox();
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
    // PNG собран заранее из официального SVG-пути (simple-icons) и вшит
    // base64-строкой — окно остаётся одним файлом без внешних ресурсов.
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
}

// Форма с двойной буферизацией — фон и рамка перерисовываются без мерцания.
class FlyForm : Form
{
    public FlyForm()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoScaleMode = AutoScaleMode.None; // масштабируем сами (DPI-масштаб в Main)
    }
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
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic; // сжатие 64px без «лесенок»
            e.Graphics.DrawImage(logo, new Rectangle((int)left, iconTop, iconSize, iconSize));
            e.Graphics.InterpolationMode = oldMode;
            left += iconSize + gap;
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle((int)left, 0, textSize.Width + FlyFileApp.S(8), Height), fg, flags);
    }
}
