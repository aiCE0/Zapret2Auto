using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal sealed class MainForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private readonly EngineService _engine;
        private readonly AutoTuner _tuner;
        private readonly EngineUpdateService _updater;
        private readonly StateStore _state;
        private readonly SessionLog _sessionLog;
        private readonly WarpService _warp;
        private readonly TelegramProxyService _telegram;
        private NetworkInfo _network;
        private bool _engineAvailable;
        private string _engineStatusError = "";
        private CandidateDef _savedCandidate;
        private CandidateDef _activeCandidate;
        private DateTime _activeSince;
        private int _activeOk;
        private int _activeTotal;
        private bool _activePartial;
        private CandidateDef _trialCandidate;
        private int _trialIndex;
        private int _trialTotal;
        private int _lastTuneAttempts;
        private UiMode _mode = UiMode.Checking;
        private string _errorHeadline = "Не удалось выполнить операцию";
        private string _errorDescription = "Подробности записаны в журнал.";
        private bool _operationBusy;
        private bool _closing;
        private CancellationTokenSource _operationCts;
        private bool _tunnelBusy;
        private bool _telegramBusy;
        private bool _warpEnabled;
        private string _warpSummary = "";
        private string _warpStatusText = "";
        private bool _autoRunning;
        private bool _autoStarting;
        private bool _autoStopping;
        private bool _autoWarpAvailable;
        private CandidateDef _autoCandidate;
        private readonly AutoWarpSplitRouter _autoRouter = new AutoWarpSplitRouter();
        private readonly HashSet<string> _autoProcessedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime _autoLastHostScanUtc = DateTime.MinValue;
        private string _autoSummary = "";
        private int _autoWarpDomainCount;
        private int _autoWarpRouteCount;
        private LinkLabel _listsLink;
        private bool _listsBusy;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private Icon _trayIconImage;
        private bool _trayHintShown;
        private bool _minimizingToTray;

        private readonly List<TargetDef> _activeTargets = new List<TargetDef>();
        private readonly Dictionary<string, TargetRowControl> _rows = new Dictionary<string, TargetRowControl>(StringComparer.OrdinalIgnoreCase);

        private Label _headline;
        private Label _description;
        private Label _footLabel;
        private Label _strategyTitle;
        private Label _strategyState;
        private Label _strategySummary;
        private Label _strategyMeta;
        private StatusPill _statusPill;
        private StatusPill _enginePill;
        private StatusPill _adminPill;
        private GradientButton _primaryButton;
        private GradientButton _autoButton;
        private ProgressLine _progressLine;
        private LinkLabel _heroLink;
        private LinkLabel _checkLink;
        private LinkLabel _settingsLink;
        private LinkLabel _logFolderLink;
        private LinkLabel _updatesLink;
        private LinkLabel _maintenanceLink;
        private DarkCheckBox _telegramToggle;
        private DarkCheckBox _warpToggle;
        private LinkLabel _telegramLink;
        private Label _telegramStatus;
        private Label _warpStatus;
        private RichTextBox _logBox;
        private Panel _targetsHost;
        private System.Windows.Forms.Timer _watchTimer;
        private ContextMenuStrip _settingsMenu;
        private bool _settingsDirty;
        private System.Windows.Forms.Timer _settingsApplyTimer;

        public MainForm()
        {
            AppPaths.EnsureCreated();
            _sessionLog = new SessionLog(AppPaths.LogsDirectory);
            _state = new StateStore();
            _state.Load();
            if (!WindowsCompat.SupportsWarp) _state.WarpEnabled = false;
            _engine = new EngineService();
            _tuner = new AutoTuner(_engine);
            _updater = new EngineUpdateService(_engine);
            _warp = new WarpService();
            _telegram = new TelegramProxyService();
            _network = NetworkIdentity.Current();
            _savedCandidate = StrategyCatalog.Find(_state.GetSaved(_network.Key));
            _engineAvailable = _engine.ValidateEngine(out _engineStatusError);
            _engine.OutputLine += OnEngineOutputLine;

            BuildWindow();
            BuildUi();
            BuildTrayIcon();
            if (!WindowsCompat.SupportsWarp)
                SetWarpStatus("WARP недоступен на Windows 7/8: нужен Windows 10 или 11.", Theme.Warning);
            RebuildTargetRows(true);
            SetMode(UiMode.Checking);
            UpdateHeaderPills();

            LogAuto("Zapret2 Auto " + AppInfo.AppVersion + " · автоподбор обхода DPI для Windows.", Theme.TextSecondary);
            LogAuto("ОС: Windows " + WindowsCompat.DisplayVersion + (WindowsCompat.SupportsWarp ? " · WARP доступен." : " · WARP отключён (нужен Windows 10/11)."), Theme.TextMuted);
            LogAuto("Сеть: " + _network.DisplayName + ".", Theme.TextMuted);
            if (_engineAvailable) LogAuto("Движок winws2 " + _engine.InstalledVersion + " проверен (SHA-256).", Theme.TextMuted);
            else LogAuto("Движок не прошёл проверку: " + _engineStatusError, Theme.Danger);

            Shown += OnShown;
            FormClosing += OnFormClosing;
            _watchTimer = new System.Windows.Forms.Timer();
            _watchTimer.Interval = 1000;
            _watchTimer.Tick += OnWatchTick;
            _watchTimer.Start();
        }

        private void BuildWindow()
        {
            Text = "Zapret2 Auto — автоподбор обхода DPI";
            ClientSize = new Size(1100, 780);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgTop;
            ForeColor = Theme.Text;
            Font = Theme.Font(9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            DoubleBuffered = true;
            KeyPreview = false;
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) Icon = ico;
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
                }
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == (int)Program.RestoreMessage && !_closing)
            {
                RestoreFromTray();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_closing && WindowState == FormWindowState.Minimized && IsHandleCreated && !_minimizingToTray)
            {
                try { BeginInvoke(new Action(MinimizeToTray)); } catch { }
            }
        }

        private void BuildTrayIcon()
        {
            try
            {
                try { _trayIconImage = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                if (_trayIconImage == null) _trayIconImage = (Icon)SystemIcons.Application.Clone();
                _trayMenu = new ContextMenuStrip();
                _trayMenu.ShowImageMargin = false;
                _trayMenu.ShowCheckMargin = false;
                _trayMenu.BackColor = Theme.SurfaceRaised;
                _trayMenu.ForeColor = Theme.Text;
                _trayMenu.Font = Theme.Font(9.25f, FontStyle.Regular);
                _trayMenu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable());
                ToolStripMenuItem open = new ToolStripMenuItem("Открыть Zapret2 Auto");
                open.ForeColor = Theme.Text;
                open.Click += delegate { RestoreFromTray(); };
                _trayMenu.Items.Add(open);
                _trayMenu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem exit = new ToolStripMenuItem("Выход");
                exit.ForeColor = Theme.Text;
                exit.Click += delegate { ExitFromTray(); };
                _trayMenu.Items.Add(exit);
                _trayIcon = new NotifyIcon();
                _trayIcon.Icon = _trayIconImage;
                _trayIcon.Text = "Zapret2 Auto";
                _trayIcon.ContextMenuStrip = _trayMenu;
                _trayIcon.Visible = false;
                _trayIcon.MouseClick += OnTrayMouseClick;
            }
            catch { _trayIcon = null; }
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) RestoreFromTray();
        }

        private void MinimizeToTray()
        {
            if (_closing || _minimizingToTray || _trayIcon == null || WindowState != FormWindowState.Minimized) return;
            _minimizingToTray = true;
            try
            {
                _trayIcon.Visible = true;
                Hide();
                if (!_trayHintShown)
                {
                    _trayHintShown = true;
                    try { _trayIcon.ShowBalloonTip(2500, "Zapret2 Auto", "Свёрнуто в трей. Программа продолжает работать.", ToolTipIcon.Info); } catch { }
                }
            }
            finally { _minimizingToTray = false; }
        }

        private void RestoreFromTray()
        {
            if (_closing) return;
            try { if (_trayIcon != null) _trayIcon.Visible = false; } catch { }
            if (!Visible) Show();
            try { WindowState = FormWindowState.Normal; } catch { }
            try { ShowWindow(Handle, 9); } catch { }
            ShowInTaskbar = true;
            try { Activate(); } catch { }
            try { BringToFront(); } catch { }
        }

        private void ExitFromTray()
        {
            try { if (_trayIcon != null) _trayIcon.Visible = false; } catch { }
            Close();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.BgTop);
        }

        private static Label MakeLabel(string text, int x, int y, int w, int h, float size, FontStyle style,
            Color fore, Color back)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.Font = Theme.Font(size, style);
            l.ForeColor = fore;
            l.BackColor = back;
            l.AutoSize = false;
            l.UseMnemonic = false;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.TabStop = false;
            return l;
        }

        private static Label MakeLabel(string text, int x, int y, int w, int h, float size, FontStyle style,
            Color fore, Color back, ContentAlignment align)
        {
            Label l = MakeLabel(text, x, y, w, h, size, style, fore, back);
            l.TextAlign = align;
            return l;
        }

        private static LinkLabel MakeLink(string text, int x, int y, int w, int h, Color back, ContentAlignment align)
        {
            LinkLabel l = new LinkLabel();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.Font = Theme.Font(9.25f, FontStyle.Regular);
            l.BackColor = back;
            l.LinkColor = Theme.Accent;
            l.ActiveLinkColor = Color.FromArgb(180, 198, 255);
            l.VisitedLinkColor = Theme.Accent;
            l.DisabledLinkColor = Theme.TextMuted;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.LinkArea = new LinkArea(0, text.Length);
            l.UseMnemonic = false;
            l.TabStop = true;
            l.TextAlign = align;
            return l;
        }

        private static void SetLinkText(LinkLabel link, string text)
        {
            link.Text = text;
            link.LinkArea = text.Length > 0 ? new LinkArea(0, text.Length) : new LinkArea(0, 0);
        }

        private CardPanel MakeCard(int x, int y, int w, int h, int radius, Color fill)
        {
            CardPanel p = new CardPanel();
            p.Location = new Point(x, y);
            p.Size = new Size(w, h);
            p.Radius = radius;
            p.FillColor = fill;
            p.BorderColor = Theme.Border;
            p.BackColor = fill;
            return p;
        }

        private void BuildUi()
        {
            // ---------- header ----------
            LogoMark logo = new LogoMark();
            logo.Location = new Point(28, 13);
            logo.Size = new Size(38, 38);
            Controls.Add(logo);

            Label brand = MakeLabel("zapret2", 76, 5, 200, 31, 17.5f, FontStyle.Bold, Theme.Text, Theme.BgTop);
            Controls.Add(brand);
            Label brandSub = MakeLabel("АВТОПИЛОТ  ·  АВТОПОДБОР DPI", 78, 34, 380, 18, 7.7f, FontStyle.Bold, Theme.Accent, Theme.BgTop);
            Controls.Add(brandSub);

            _enginePill = new StatusPill();
            _enginePill.BackColor = Theme.BgTop;
            Controls.Add(_enginePill);
            _adminPill = new StatusPill();
            _adminPill.BackColor = Theme.BgTop;
            Controls.Add(_adminPill);
            _updatesLink = MakeLink("Обновления zapret2", 0, 19, 162, 24, Theme.BgTop, ContentAlignment.MiddleRight);
            _updatesLink.Font = Theme.Font(8.85f, FontStyle.Regular);
            _updatesLink.Click += OnUpdatesLinkClick;
            Controls.Add(_updatesLink);
            _maintenanceLink = MakeLink("Сервис и удаление", 0, 19, 152, 24, Theme.BgTop, ContentAlignment.MiddleRight);
            _maintenanceLink.Font = Theme.Font(8.85f, FontStyle.Regular);
            _maintenanceLink.Click += OnMaintenanceLinkClick;
            Controls.Add(_maintenanceLink);

            // ---------- hero ----------
            CardPanel hero = MakeCard(28, 64, 654, 340, 24, Theme.SurfaceHero);
            hero.BorderColor = Theme.Mix(Theme.SurfaceHero, Theme.Accent, 0.22f);
            _statusPill = new StatusPill();
            _statusPill.BackColor = Theme.SurfaceHero;
            _statusPill.Location = new Point(24, 20);
            hero.Controls.Add(_statusPill);

            _headline = MakeLabel("Проверяю доступ…", 24, 51, 606, 42, 23.5f, FontStyle.Bold, Theme.Text, Theme.SurfaceHero);
            hero.Controls.Add(_headline);

            _description = MakeLabel("", 26, 98, 602, 50, 10.2f, FontStyle.Regular, Theme.TextSecondary, Theme.SurfaceHero);
            _description.TextAlign = ContentAlignment.TopLeft;
            hero.Controls.Add(_description);

            _primaryButton = new GradientButton();
            _primaryButton.Location = new Point(24, 156);
            _primaryButton.Size = new Size(606, 62);
            _primaryButton.BackColor = Theme.SurfaceHero;
            _primaryButton.Text = "Подобрать и подключить";
            _primaryButton.Click += OnPrimaryClick;
            hero.Controls.Add(_primaryButton);

            _autoButton = new GradientButton();
            _autoButton.Location = new Point(24, 298);
            _autoButton.Size = new Size(606, 34);
            _autoButton.BackColor = Theme.SurfaceHero;
            _autoButton.Text = "Полный автомат: DPI + WARP";
            _autoButton.SetGlyph(ButtonGlyph.Bolt);
            _autoButton.SetStyle(ButtonStyle.Secondary);
            if (!WindowsCompat.SupportsWarp) _autoButton.Text = "Полный автомат: DPI (без WARP)";
            _autoButton.Click += OnAutoButtonClick;
            hero.Controls.Add(_autoButton);

            _progressLine = new ProgressLine();
            _progressLine.Location = new Point(26, 230);
            _progressLine.Size = new Size(602, 5);
            _progressLine.Visible = false;
            hero.Controls.Add(_progressLine);

            _footLabel = MakeLabel("", 26, 238, 602, 22, 9.0f, FontStyle.Regular, Theme.TextMuted, Theme.SurfaceHero);
            hero.Controls.Add(_footLabel);

            _heroLink = MakeLink("Подобрать заново", 24, 272, 360, 24, Theme.SurfaceHero, ContentAlignment.MiddleLeft);
            _heroLink.Visible = false;
            _heroLink.Click += OnHeroLinkClick;
            hero.Controls.Add(_heroLink);
            Controls.Add(hero);

            // ---------- log ----------
            CardPanel logCard = MakeCard(28, 416, 654, 350, 20, Theme.Surface);
            Label logTitle = MakeLabel("Журнал", 20, 10, 80, 26, 11.5f, FontStyle.Bold, Theme.Text, Theme.Surface);
            logCard.Controls.Add(logTitle);
            Label logSub = MakeLabel("ход подбора и вывод winws2", 112, 13, 300, 22, 8.75f, FontStyle.Regular, Theme.TextMuted, Theme.Surface);
            logSub.TextAlign = ContentAlignment.MiddleLeft;
            logCard.Controls.Add(logSub);
            _logFolderLink = MakeLink("Открыть логи", 518, 9, 114, 24, Theme.Surface, ContentAlignment.MiddleRight);
            _logFolderLink.Click += OnLogFolderClick;
            logCard.Controls.Add(_logFolderLink);
            Panel sep = new Panel();
            sep.Location = new Point(20, 43);
            sep.Size = new Size(614, 1);
            sep.BackColor = Theme.BorderSoft;
            logCard.Controls.Add(sep);

            _logBox = new RichTextBox();
            _logBox.Location = new Point(14, 48);
            _logBox.Size = new Size(626, 290);
            _logBox.BorderStyle = BorderStyle.None;
            _logBox.BackColor = Theme.Surface;
            _logBox.ForeColor = Theme.TextSecondary;
            _logBox.Font = Theme.Mono(8.9f);
            _logBox.ReadOnly = true;
            _logBox.ScrollBars = RichTextBoxScrollBars.Vertical;
            _logBox.DetectUrls = false;
            _logBox.WordWrap = true;
            _logBox.HideSelection = false;
            _logBox.ShortcutsEnabled = true;
            _logBox.TabStop = true;
            logCard.Controls.Add(_logBox);
            Controls.Add(logCard);

            // ---------- access ----------
            CardPanel access = MakeCard(704, 64, 368, 288, 20, Theme.Surface);
            Label accessTitle = MakeLabel("ПРОВЕРКА ДОСТУПА", 22, 13, 300, 20, 8.5f, FontStyle.Bold, Theme.TextMuted, Theme.Surface);
            access.Controls.Add(accessTitle);
            Label accessSub = MakeLabel("Напрямую, без системного прокси", 22, 32, 320, 20, 8.75f, FontStyle.Regular, Theme.TextMuted, Theme.Surface);
            access.Controls.Add(accessSub);

            _targetsHost = new Panel();
            _targetsHost.Location = new Point(10, 58);
            _targetsHost.Size = new Size(348, 184);
            _targetsHost.BackColor = Theme.Surface;
            access.Controls.Add(_targetsHost);

            _checkLink = MakeLink("Проверить доступ", 22, 251, 150, 24, Theme.Surface, ContentAlignment.MiddleLeft);
            _checkLink.Click += OnCheckLinkClick;
            access.Controls.Add(_checkLink);
            _settingsLink = MakeLink("Настроить цели", 222, 251, 124, 24, Theme.Surface, ContentAlignment.MiddleRight);
            _settingsLink.Click += OnSettingsLinkClick;
            access.Controls.Add(_settingsLink);
            Controls.Add(access);

            // ---------- strategy ----------
            CardPanel strategy = MakeCard(704, 362, 368, 150, 20, Theme.Surface);
            _strategyTitle = MakeLabel("СТРАТЕГИЯ ZAPRET2", 22, 12, 324, 20, 8.5f, FontStyle.Bold, Theme.TextMuted, Theme.Surface);
            strategy.Controls.Add(_strategyTitle);
            _strategyState = MakeLabel("Ещё не выбрана", 22, 33, 324, 29, 13.5f, FontStyle.Bold, Theme.Text, Theme.Surface);
            _strategyState.AutoEllipsis = true;
            strategy.Controls.Add(_strategyState);
            _strategySummary = MakeLabel("", 22, 65, 324, 42, 9.0f, FontStyle.Regular, Theme.TextSecondary, Theme.Surface);
            _strategySummary.TextAlign = ContentAlignment.TopLeft;
            _strategySummary.AutoEllipsis = true;
            strategy.Controls.Add(_strategySummary);
            _strategyMeta = MakeLabel("", 22, 114, 324, 22, 8.6f, FontStyle.Regular, Theme.Accent, Theme.Surface);
            _strategyMeta.AutoEllipsis = true;
            strategy.Controls.Add(_strategyMeta);
            Controls.Add(strategy);

            // ---------- tunnels ----------
            CardPanel tunnels = MakeCard(704, 522, 368, 244, 20, Theme.Surface);
            Label tunnelsTitle = MakeLabel("ТУННЕЛИ", 22, 12, 190, 20, 8.6f, FontStyle.Bold, Theme.Accent, Theme.Surface);
            tunnels.Controls.Add(tunnelsTitle);
            _listsLink = MakeLink("Списки РКН", 230, 9, 116, 24, Theme.Surface, ContentAlignment.MiddleRight);
            _listsLink.Font = Theme.Font(8.4f, FontStyle.Regular);
            _listsLink.Click += OnListsLinkClick;
            tunnels.Controls.Add(_listsLink);

            _telegramToggle = new DarkCheckBox();
            _telegramToggle.Location = new Point(18, 36);
            _telegramToggle.Size = new Size(338, 28);
            _telegramToggle.BackColor = Theme.Surface;
            _telegramToggle.Font = Theme.Font(9.25f, FontStyle.Regular);
            _telegramToggle.Text = "Telegram-прокси";
            _telegramToggle.Checked = _state.TelegramProxyEnabled;
            tunnels.Controls.Add(_telegramToggle);

            _telegramLink = MakeLink("Открыть в Telegram", 20, 65, 176, 24, Theme.Surface, ContentAlignment.MiddleLeft);
            _telegramLink.Font = Theme.Font(8.55f, FontStyle.Regular);
            _telegramLink.Click += OnTelegramLinkClick;
            tunnels.Controls.Add(_telegramLink);

            _telegramStatus = MakeLabel("Выключен", 200, 65, 146, 24, 8.35f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleRight);
            _telegramStatus.AutoEllipsis = true;
            tunnels.Controls.Add(_telegramStatus);

            Panel tunnelSep = new Panel();
            tunnelSep.Location = new Point(20, 94);
            tunnelSep.Size = new Size(328, 1);
            tunnelSep.BackColor = Theme.BorderSoft;
            tunnels.Controls.Add(tunnelSep);

            _warpToggle = new DarkCheckBox();
            _warpToggle.Location = new Point(18, 99);
            _warpToggle.Size = new Size(338, 28);
            _warpToggle.BackColor = Theme.Surface;
            _warpToggle.Font = Theme.Font(9.25f, FontStyle.Regular);
            _warpToggle.Text = "WARP — весь трафик через Cloudflare";
            _warpToggle.Checked = _state.WarpEnabled;
            tunnels.Controls.Add(_warpToggle);

            _warpStatus = MakeLabel("Выключен. Автоподбор zapret2 работает как обычно.", 20, 131, 328, 54, 8.55f, FontStyle.Regular, Theme.TextSecondary, Theme.Surface, ContentAlignment.TopLeft);
            _warpStatus.AutoEllipsis = true;
            tunnels.Controls.Add(_warpStatus);

            Label warpFoot = MakeLabel("Cloudflare WARP · WireGuard UDP / MASQUE TCP · автовыбор", 20, 190, 328, 36, 7.9f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.TopLeft);
            tunnels.Controls.Add(warpFoot);
            Controls.Add(tunnels);

            _telegramToggle.CheckedChanged += OnTelegramToggleChanged;
            _warpToggle.CheckedChanged += OnWarpToggleChanged;
            if (_state.TelegramProxyEnabled) _telegramStatus.Text = "Запуск…";
            if (_state.WarpEnabled) _warpStatus.Text = "Запуск WARP…";

            // ---------- tooltips ----------
            ToolTip tip = new ToolTip();
            tip.AutoPopDelay = 6000; tip.InitialDelay = 500; tip.ReshowDelay = 100; tip.ShowAlways = true;
            tip.SetToolTip(_logFolderLink, "Открыть папку с журналами и сохранёнными конфигурациями стратегий");
            tip.SetToolTip(_settingsLink, "Выбрать сайты, по которым проверяется доступ");
            tip.SetToolTip(_checkLink, "Проверить доступ к выбранным сайтам сейчас");
            tip.SetToolTip(_updatesLink, "Проверить обновления официального движка zapret2 и установить новую версию");
            tip.SetToolTip(_maintenanceLink, "Удалить службу WinDivert или полностью удалить Zapret2 Auto");
            tip.SetToolTip(_telegramToggle, "Включить локальный MTProto-прокси Telegram на 127.0.0.1. Затем нажмите «Открыть в Telegram»");
            tip.SetToolTip(_telegramLink, "Открыть Telegram Desktop и добавить локальный прокси (tg://proxy)");
            tip.SetToolTip(_warpToggle, "Полный туннель до Cloudflare WARP: весь IPv4-трафик ПК идёт через WARP. Автоподбор zapret2 при этом приостанавливается");
            tip.SetToolTip(_listsLink, "Проверить и скачать хостлисты РКН из z2k и Antifilter community, объединить их");
        }

        private void UpdateHeaderPills()
        {
            int x = ClientSize.Width - 28;
            _enginePill.SetState(_engineAvailable ? "ZAPRET2 " + _engine.InstalledVersion : "ДВИЖОК НЕ НАЙДЕН",
                _engineAvailable ? PillKind.Accent : PillKind.Danger);
            _enginePill.Location = new Point(x - _enginePill.Width, 17);

            bool admin = false;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { }
            _adminPill.SetState(admin ? "АДМИНИСТРАТОР" : "НЕТ ПРАВ АДМИНИСТРАТОРА", admin ? PillKind.Success : PillKind.Danger);
            _adminPill.Location = new Point(_enginePill.Left - 10 - _adminPill.Width, 17);
            if (_updatesLink != null) _updatesLink.Location = new Point(_adminPill.Left - 10 - _updatesLink.Width, 19);
            if (_maintenanceLink != null) _maintenanceLink.Location = new Point(_updatesLink.Left - 12 - _maintenanceLink.Width, 19);
        }

        private void RebuildTargetRows(bool resetRows)
        {
            _activeTargets.Clear();
            for (int i = 0; i < TargetCatalog.All.Length; i++)
            {
                if (_state.Enabled.Contains(TargetCatalog.All[i].Id)) _activeTargets.Add(TargetCatalog.All[i]);
            }
            if (_activeTargets.Count == 0)
            {
                for (int i = 0; i < TargetCatalog.DefaultEnabled.Length; i++)
                {
                    TargetDef t = TargetCatalog.Find(TargetCatalog.DefaultEnabled[i]);
                    if (t != null) { _state.Enabled.Add(t.Id); _activeTargets.Add(t); }
                }
            }
            _rows.Clear();
            _targetsHost.SuspendLayout();
            while (_targetsHost.Controls.Count > 0)
            {
                Control c = _targetsHost.Controls[0];
                _targetsHost.Controls.RemoveAt(0);
                c.Dispose();
            }
            int rowY = 0;
            for (int i = 0; i < _activeTargets.Count; i++)
            {
                TargetDef t = _activeTargets[i];
                TargetRowControl row = new TargetRowControl(t);
                row.Location = new Point(0, rowY);
                row.Size = new Size(348, 45);
                rowY += 45;
                _targetsHost.Controls.Add(row);
                _rows[t.Id] = row;
            }
            _targetsHost.ResumeLayout();
            if (resetRows) SetAllRowsUnknown();
        }

        private void SetAllRowsChecking()
        {
            foreach (KeyValuePair<string, TargetRowControl> kv in _rows) kv.Value.SetChecking();
        }

        private void SetAllRowsUnknown()
        {
            foreach (KeyValuePair<string, TargetRowControl> kv in _rows) kv.Value.SetUnknown();
        }

        private void ApplyTargetResults(TargetResult[] results)
        {
            if (results == null) return;
            for (int i = 0; i < results.Length; i++)
            {
                TargetResult r = results[i];
                if (r == null) continue;
                TargetRowControl row;
                if (_rows.TryGetValue(r.TargetId, out row)) row.SetResult(r);
            }
        }

        private static string TargetName(string id)
        {
            TargetDef t = TargetCatalog.Find(id);
            return t != null ? t.Name : id;
        }

        private static string FailedNames(TargetResult[] results)
        {
            if (results == null) return "часть сайтов";
            List<string> names = new List<string>();
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] != null && !results[i].Ok) names.Add(TargetName(results[i].TargetId));
            }
            return names.Count > 0 ? String.Join(", ", names.ToArray()) : "часть сайтов";
        }

        // ------------------------- logging -------------------------

        private void LogAuto(string text, Color color)
        {
            _sessionLog.Write("auto", text);
            AppendUiLog(text, color);
        }

        private void OnEngineOutputLine(string line)
        {
            _sessionLog.Write("winws2", line);
            AppendUiLog("winws2: " + line, Theme.LogEngine);
        }

        private void AppendUiLog(string text, Color color)
        {
            if (_closing || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string, Color>(AppendUiLog), text, color); } catch { }
                return;
            }
            if (_logBox == null || _logBox.IsDisposed) return;
            try
            {
                if (_logBox.TextLength > 500000) _logBox.Clear();
                _logBox.SelectionStart = _logBox.TextLength;
                _logBox.SelectionLength = 0;
                _logBox.SelectionColor = color;
                _logBox.AppendText(text + Environment.NewLine);
                _logBox.SelectionColor = Theme.TextSecondary;
                _logBox.SelectionStart = _logBox.TextLength;
                _logBox.ScrollToCaret();
            }
            catch { }
        }

        private void OnLogFolderClick(object sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogsDirectory);
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "explorer.exe";
                psi.Arguments = "\"" + AppPaths.LogsDirectory + "\"";
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                LogAuto("Не удалось открыть папку журналов: " + ex.Message, Theme.Danger);
            }
        }

        // ------------------------- mode UI -------------------------

        private void SetMode(UiMode mode)
        {
            _mode = mode;
            ApplyModeUi();
        }

        private void ShowError(string headline, string description)
        {
            _errorHeadline = String.IsNullOrEmpty(headline) ? "Не удалось выполнить операцию" : headline;
            _errorDescription = String.IsNullOrEmpty(description) ? "Подробности записаны в журнал." : description;
            _trialCandidate = null;
            SetMode(UiMode.Error);
        }

        private void ApplyModeUi()
        {
            if (_closing || _headline == null) return;
            string pillText;
            PillKind pillKind;
            string headline;
            string desc;
            string buttonText;
            string foot;
            ButtonStyle style = ButtonStyle.Primary;
            ButtonGlyph glyph = ButtonGlyph.Bolt;

            switch (_mode)
            {
                case UiMode.Checking:
                    pillText = "ПРОВЕРКА ДОСТУПА"; pillKind = PillKind.Accent;
                    headline = "Проверяю доступ…";
                    desc = "Сначала проверяю выбранные сайты напрямую, без обхода. Это покажет, нужен ли автоподбор.";
                    buttonText = "Проверка…"; glyph = ButtonGlyph.Refresh;
                    foot = "Проверка занимает несколько секунд";
                    break;
                case UiMode.ReadyToTune:
                    pillText = "НУЖЕН ОБХОД DPI"; pillKind = PillKind.Warning;
                    headline = "Вернём доступ к сайтам";
                    desc = "Провайдер ограничивает: " + FailedNames(LastTargetResults()) + ". Нажмите кнопку — переберу стратегии zapret2 и оставлю рабочую.";
                    buttonText = "Подобрать и подключить"; glyph = ButtonGlyph.Bolt;
                    foot = "Обычно 20–90 секунд · без VPN и смены IP";
                    break;
                case UiMode.Tuning:
                    pillText = "ПОДБОР ПАРАМЕТРОВ"; pillKind = PillKind.Accent;
                    headline = "Подбираю параметры…";
                    desc = "Проверяю стратегии по очереди. Как только все выбранные сайты откроются, подбор остановится сам.";
                    buttonText = "Остановить подбор"; glyph = ButtonGlyph.Stop; style = ButtonStyle.Danger;
                    foot = "Готовлю первую стратегию…";
                    break;
                case UiMode.Connected:
                    pillText = _activePartial ? "ЧАСТИЧНО ПОДКЛЮЧЕНО" : "ПОДКЛЮЧЕНО";
                    pillKind = _activePartial ? PillKind.Warning : PillKind.Success;
                    headline = _activePartial ? "Обход включён частично" : "Обход DPI включён";
                    desc = _activePartial
                        ? "Работает " + _activeOk + " из " + _activeTotal + " целей. Для остальных, вероятно, блокировка по IP — обход DPI её не снимает."
                        : "Доступ восстановлен: " + _activeTotal + " из " + _activeTotal + " проверенных сайтов открываются. Оставьте программу запущенной.";
                    buttonText = "Отключить"; glyph = ButtonGlyph.PowerOff; style = ButtonStyle.Danger;
                    foot = "Активная стратегия: " + (_activeCandidate != null ? _activeCandidate.Name : "—");
                    break;
                case UiMode.AlreadyOnline:
                    pillText = "ДОСТУП УЖЕ ЕСТЬ"; pillKind = PillKind.Success;
                    headline = "Доступ уже есть";
                    desc = "Все выбранные сайты открываются без обхода. Подбор не нужен, сеть не изменялась.";
                    buttonText = "Проверить снова"; glyph = ButtonGlyph.Refresh;
                    foot = "Проверено сайтов: " + _activeTotal + " из " + _activeTotal + " · повторная проверка бесплатна";
                    break;
                case UiMode.NoBase:
                    pillText = "НЕТ СЕТИ"; pillKind = PillKind.Danger;
                    headline = "Нет подключения к интернету";
                    desc = "Проверьте Wi‑Fi или кабель. Без базового доступа автоподбор не сможет помочь.";
                    buttonText = "Проверить снова"; glyph = ButtonGlyph.Refresh;
                    foot = "Проверка базового доступа не прошла";
                    break;
                case UiMode.NoSolution:
                    pillText = "СТРАТЕГИЯ НЕ НАЙДЕНА"; pillKind = PillKind.Warning;
                    headline = "Не удалось подобрать стратегию";
                    desc = "Ни одна из проверенных стратегий не открыла все сайты. Возможно, блокировка идёт по IP-адресу. Попробуйте другую сеть или VPN.";
                    buttonText = "Попробовать снова"; glyph = ButtonGlyph.Refresh;
                    foot = "Проверено стратегий: " + _lastTuneAttempts + " · улучшения нет";
                    break;
                case UiMode.NoEngine:
                    pillText = "ДВИЖОК НЕ НАЙДЕН"; pillKind = PillKind.Danger;
                    headline = "Не найден движок zapret2";
                    desc = "Распакуйте архив полностью: рядом с Zapret2Auto.exe должна лежать папка engine. " + _engineStatusError;
                    buttonText = "Файлы движка не прошли проверку"; glyph = ButtonGlyph.Bolt;
                    foot = "Файлы zapret2 v" + _engine.InstalledVersion + " проверяются по SHA-256; обновления — на GitHub";
                    break;
                case UiMode.WarpConnecting:
                    pillText = "WARP: ПОДКЛЮЧЕНИЕ"; pillKind = PillKind.Accent;
                    headline = "Подключаю WARP…";
                    desc = "Регистрирую устройство в Cloudflare и выбираю транспорт: WireGuard UDP или MASQUE TCP. Обход zapret2 приостановлен.";
                    buttonText = "Подключение…"; glyph = ButtonGlyph.Refresh;
                    foot = "Cloudflare WARP · автовыбор UDP / MASQUE TCP";
                    break;
                case UiMode.WarpOn:
                    pillText = "WARP ВКЛЮЧЁН"; pillKind = PillKind.Success;
                    headline = "Весь трафик идёт через WARP";
                    desc = "Транспорт: " + (String.IsNullOrEmpty(_warpSummary) ? "WARP" : _warpSummary) + ". Автоподбор zapret2 приостановлен. Отключите WARP, чтобы вернуться к обходу DPI.";
                    buttonText = "Отключить WARP"; glyph = ButtonGlyph.PowerOff; style = ButtonStyle.Danger;
                    foot = "Cloudflare WARP · автовыбор UDP / MASQUE TCP · IPv4";
                    break;
                case UiMode.AutoConnecting:
                    pillText = "ПОЛНЫЙ АВТОМАТ"; pillKind = PillKind.Accent;
                    headline = WindowsCompat.SupportsWarp ? "Настраиваю DPI и WARP…" : "Настраиваю DPI-обход…";
                    desc = WindowsCompat.SupportsWarp
                        ? "Сначала подбираю рабочую стратегию zapret2 с авто-TTL и хостлистами РКН. Затем подключаю выборочный WARP для сайтов, которые DPI не открыл."
                        : "Windows 7/8: WARP-движок недоступен. Автомат подберёт DPI-стратегию с RKN/автохостлистами и dynamic TTL; WARP-фолбэк будет отключён.";
                    buttonText = "Идёт автонастройка…"; glyph = ButtonGlyph.Refresh;
                    foot = WindowsCompat.SupportsWarp
                        ? "RKN-хостлист · автохостлист · dynamic TTL · split WARP"
                        : "RKN-хостлист · автохостлист · dynamic TTL · WARP недоступен";
                    break;
                case UiMode.AutoActive:
                    if (WindowsCompat.SupportsWarp)
                    {
                        pillText = "АВТОМАТ ВКЛЮЧЁН"; pillKind = PillKind.Success;
                        headline = "DPI + WARP работают вместе";
                        desc = String.IsNullOrEmpty(_autoSummary) ? "Обход DPI активен; проблемные направления направляются в WARP." : _autoSummary;
                        foot = "Автохостлист и dynamic TTL · WARP только для того, что DPI не открыл";
                    }
                    else
                    {
                        pillText = "АВТОМАТ: ТОЛЬКО DPI"; pillKind = PillKind.Warning;
                        headline = "DPI-обход активен (без WARP)";
                        desc = String.IsNullOrEmpty(_autoSummary) ? "Обход DPI активен. WARP-фолбэк на этой версии Windows недоступен." : _autoSummary;
                        foot = "Автохостлист и dynamic TTL · WARP недоступен на Windows 7/8";
                    }
                    buttonText = "Автомат работает"; glyph = ButtonGlyph.Bolt;
                    break;
                default:
                    pillText = "ОШИБКА"; pillKind = PillKind.Danger;
                    headline = _errorHeadline;
                    desc = _errorDescription;
                    buttonText = "Попробовать снова"; glyph = ButtonGlyph.Refresh;
                    foot = "Подробности — в журнале ниже";
                    break;
            }

            _statusPill.SetState(pillText, pillKind);
            _headline.Text = headline;
            _description.Text = desc;
            _footLabel.Text = foot;
            _primaryButton.Text = buttonText;
            _primaryButton.SetGlyph(glyph);
            _primaryButton.SetStyle(style);
            if (_autoButton != null)
            {
                if (_mode == UiMode.AutoActive)
                {
                    _autoButton.Text = "Остановить полный автомат";
                    _autoButton.SetGlyph(ButtonGlyph.PowerOff);
                    _autoButton.SetStyle(ButtonStyle.Danger);
                }
                else if (_mode == UiMode.AutoConnecting)
                {
                    _autoButton.Text = "Идёт автонастройка…";
                    _autoButton.SetGlyph(ButtonGlyph.Refresh);
                    _autoButton.SetStyle(ButtonStyle.Secondary);
                }
                else
                {
                    _autoButton.Text = WindowsCompat.SupportsWarp ? "Полный автомат: DPI + WARP" : "Полный автомат: DPI (без WARP)";
                    _autoButton.SetGlyph(ButtonGlyph.Bolt);
                    _autoButton.SetStyle(ButtonStyle.Secondary);
                }
            }
            _progressLine.Visible = _mode == UiMode.Tuning;
            RefreshStrategyCard();
            UpdateActionAvailability();
        }

        private TargetResult[] LastTargetResults()
        {
            // Used only for the "which sites are blocked" wording after a baseline check.
            // Rows keep their state but the raw result array is cached in _lastResults.
            return _lastResults;
        }

        private TargetResult[] _lastResults;

        private void RefreshStrategyCard()
        {
            if (_strategyState == null) return;
            _strategyTitle.Text = "СТРАТЕГИЯ ZAPRET2";
            _strategyMeta.ForeColor = Theme.Accent;
            if (_mode == UiMode.AutoConnecting || _mode == UiMode.AutoActive)
            {
                _strategyTitle.Text = "ПОЛНЫЙ АВТОМАТ";
                if (_mode == UiMode.AutoConnecting)
                {
                    _strategyState.Text = "Настройка…";
                    _strategySummary.Text = "Подбор DPI-стратегии, включение RKN/autohostlist и dynamic TTL, затем split-WARP для недоступных направлений.";
                    _strategyMeta.Text = "Пожалуйста, подождите";
                }
                else
                {
                    _strategyState.Text = _autoCandidate != null ? _autoCandidate.Name : "WARP без DPI";
                    _strategySummary.Text = "DPI применяется к РКН/автохостлистам; IP/хосты, которые DPI не открыл, направлены в WARP. Автохостлист пополняется автоматически.";
                    _strategyMeta.ForeColor = _autoWarpAvailable ? Theme.Success : Theme.Warning;
                    _strategyMeta.Text = _autoCandidate != null ? "DPI активен · " + _autoWarpDomainCount + " hostname в WARP" : "DPI не запущен · WARP: " + (_autoWarpAvailable ? "да" : "нет");
                }
                return;
            }
            if (_mode == UiMode.WarpConnecting || _mode == UiMode.WarpOn)
            {
                _strategyTitle.Text = "ОБХОД DPI";
                _strategyState.Text = _mode == UiMode.WarpOn ? "Приостановлен" : "Ожидание WARP";
                _strategySummary.Text = "Пока WARP включён, весь IPv4-трафик шифруется до Cloudflare. Автоподбор zapret2 в это время не используется.";
                _strategyMeta.ForeColor = Theme.TextMuted;
                _strategyMeta.Text = "Выключите WARP, чтобы вернуться к автоподбору";
                return;
            }
            if (_mode == UiMode.Tuning)
            {
                _strategyTitle.Text = "ПРОВЕРЯЕТСЯ СТРАТЕГИЯ";
                if (_trialCandidate != null)
                {
                    _strategyState.Text = _trialCandidate.Name;
                    _strategySummary.Text = _trialCandidate.Summary;
                    _strategyMeta.Text = "Идёт перебор · " + _trialIndex + " из " + _trialTotal;
                }
                else
                {
                    _strategyState.Text = "Подготовка…";
                    _strategySummary.Text = "Сначала проверяю, какие сайты открываются напрямую. Затем начну перебор.";
                    _strategyMeta.Text = "";
                }
                return;
            }
            if (_mode == UiMode.Connected && _activeCandidate != null)
            {
                _strategyTitle.Text = "АКТИВНАЯ СТРАТЕГИЯ";
                _strategyState.Text = _activeCandidate.Name;
                _strategySummary.Text = _activeCandidate.Summary;
                _strategyMeta.ForeColor = _activePartial ? Theme.Warning : Theme.Success;
                _strategyMeta.Text = (_activePartial ? "Частично: " : "Проверено: ") + _activeOk + " из " + _activeTotal + " · " + _activeSince.ToString("HH:mm");
                return;
            }
            if (_savedCandidate != null)
            {
                _strategyTitle.Text = "СОХРАНЕНО ДЛЯ ЭТОЙ СЕТИ";
                _strategyState.Text = _savedCandidate.Name;
                _strategySummary.Text = _savedCandidate.Summary;
                _strategyMeta.Text = "Будет проверена первой при следующем подборе";
                return;
            }
            _strategyTitle.Text = "СТРАТЕГИЯ ZAPRET2";
            _strategyState.Text = "Ещё не выбрана";
            _strategySummary.Text = "После автоподбора здесь появится название рабочей стратегии. Она сохранится для этой сети.";
            _strategyMeta.Text = "";
        }

        private void UpdateActionAvailability()
        {
            if (_closing || _primaryButton == null) return;
            bool baseEnabled = _mode != UiMode.Checking && _mode != UiMode.NoEngine;
            bool warpMode = _mode == UiMode.WarpConnecting || _mode == UiMode.WarpOn;
            bool autoMode = _mode == UiMode.AutoConnecting || _mode == UiMode.AutoActive;
            if (_mode == UiMode.Tuning) _primaryButton.Enabled = true;
            else if (_mode == UiMode.WarpOn) _primaryButton.Enabled = !_tunnelBusy;
            else if (_mode == UiMode.WarpConnecting || autoMode) _primaryButton.Enabled = false;
            else _primaryButton.Enabled = baseEnabled && !_operationBusy;

            bool canLinks = !_operationBusy && !_tunnelBusy && !warpMode && !autoMode && _mode != UiMode.Checking && _mode != UiMode.Tuning;
            _checkLink.Enabled = canLinks && _mode != UiMode.NoEngine;
            _logFolderLink.Enabled = true;
            _settingsLink.Enabled = canLinks && _mode != UiMode.NoEngine;
            _updatesLink.Enabled = canLinks && _mode != UiMode.NoEngine;
            _maintenanceLink.Enabled = !_operationBusy && !_tunnelBusy && !autoMode && _mode != UiMode.Checking && _mode != UiMode.Tuning;
            if (_listsLink != null) _listsLink.Enabled = !_listsBusy && !_closing && !_operationBusy && !_tunnelBusy && !_autoStarting;
            if (_telegramToggle != null) _telegramToggle.Enabled = !_telegramBusy && !_closing;
            if (_telegramLink != null) _telegramLink.Enabled = _telegram.IsRunning && !_telegramBusy;
            if (_warpToggle != null) _warpToggle.Enabled = WindowsCompat.SupportsWarp && !_tunnelBusy && !autoMode && !_autoStarting && !_autoRunning && (!_operationBusy || _warpEnabled);
            if (_autoButton != null)
            {
                if (_autoRunning) _autoButton.Enabled = !_autoStopping && !_operationBusy;
                else if (_autoStarting) _autoButton.Enabled = false;
                else _autoButton.Enabled = !_operationBusy && !_tunnelBusy && !_warpEnabled &&
                    !_listsBusy &&
                    _mode != UiMode.Checking && _mode != UiMode.Tuning && _mode != UiMode.WarpConnecting &&
                    _mode != UiMode.WarpOn && _mode != UiMode.NoEngine;
            }

            bool showHeroLink = !_operationBusy && !_tunnelBusy && !autoMode && (_mode == UiMode.AlreadyOnline || _mode == UiMode.Connected);
            _heroLink.Visible = showHeroLink;
            _heroLink.Enabled = showHeroLink;
            if (_mode == UiMode.AlreadyOnline) SetLinkText(_heroLink, "Подобрать принудительно");
            else if (_mode == UiMode.Connected) SetLinkText(_heroLink, "Подобрать заново");
        }

        // ------------------------- user actions -------------------------

        private async void OnShown(object sender, EventArgs e)
        {
            if (_closing) return;
            if (_state.TelegramProxyEnabled)
            {
                await StartTelegramFromStateAsync();
            }
            if (_closing) return;
            if (_state.WarpEnabled)
            {
                await SetWarpEnabledAsync(true, true);
                if (!_closing) await AutoUpdateListsIfDueAsync();
                return;
            }
            if (!_engineAvailable)
            {
                SetMode(UiMode.NoEngine);
                if (!_closing) await AutoUpdateListsIfDueAsync();
                return;
            }
            await CheckAccessAsync();
            if (!_closing) await AutoUpdateListsIfDueAsync();
        }

        private async void OnPrimaryClick(object sender, EventArgs e)
        {
            if (_closing) return;
            if (_mode == UiMode.AutoConnecting || _mode == UiMode.AutoActive) return;
            if (_tunnelBusy) return;
            if (_mode == UiMode.WarpConnecting) return;
            if (_mode == UiMode.WarpOn)
            {
                _warpToggle.Checked = false;
                return;
            }
            if (_operationBusy)
            {
                if (_mode == UiMode.Tuning && _operationCts != null)
                {
                    try { _operationCts.Cancel(); } catch { }
                    LogAuto("Останавливаю подбор…", Theme.Warning);
                    _primaryButton.Enabled = false;
                    _primaryButton.Text = "Останавливаю…";
                }
                return;
            }
            if (_mode == UiMode.Connected) { await DisconnectAsync(); return; }
            if (_mode == UiMode.ReadyToTune || _mode == UiMode.NoSolution) { await StartTuneAsync(false); return; }
            if (_mode == UiMode.AlreadyOnline || _mode == UiMode.NoBase || _mode == UiMode.Error)
            {
                await CheckAccessAsync();
                return;
            }
        }

        private async void OnHeroLinkClick(object sender, EventArgs e)
        {
            if (_operationBusy || _closing || _tunnelBusy || _mode == UiMode.WarpOn || _mode == UiMode.WarpConnecting || _mode == UiMode.AutoActive || _mode == UiMode.AutoConnecting) return;
            if (_mode == UiMode.AlreadyOnline) await StartTuneAsync(true);
            else if (_mode == UiMode.Connected) await StartTuneAsync(false);
        }

        private async void OnCheckLinkClick(object sender, EventArgs e)
        {
            if (_operationBusy || _closing || _tunnelBusy || _mode == UiMode.WarpOn || _mode == UiMode.WarpConnecting || _mode == UiMode.AutoActive || _mode == UiMode.AutoConnecting) return;
            if (_mode == UiMode.Connected) await VerifyWhileConnectedAsync();
            else await CheckAccessAsync();
        }

        private async void OnUpdatesLinkClick(object sender, EventArgs e)
        {
            if (_operationBusy || _closing || !_engineAvailable || _tunnelBusy || _mode == UiMode.WarpOn || _mode == UiMode.WarpConnecting || _mode == UiMode.AutoActive || _mode == UiMode.AutoConnecting) return;
            bool wasRunning = _engine.IsRunning;
            bool updated = false;
            _watchTimer.Stop();
            try
            {
                using (UpdateForm dialog = new UpdateForm(_engine, _updater, _sessionLog))
                {
                    dialog.ShowDialog(this);
                    updated = dialog.EngineWasUpdated;
                }
            }
            catch (Exception ex)
            {
                LogAuto("Не удалось открыть окно обновлений: " + ex.Message, Theme.Danger);
            }
            finally
            {
                if (!_closing) _watchTimer.Start();
            }
            if (_closing) return;

            if (updated || (wasRunning && !_engine.IsRunning) || (_mode == UiMode.Connected && !_engine.IsRunning))
            {
                if (_engine.IsRunning) _engine.Stop();
                _engine.InvalidateValidation();
                _engineAvailable = _engine.ValidateEngine(out _engineStatusError);
                UpdateHeaderPills();
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                if (!_engineAvailable)
                {
                    LogAuto("После обновления движок не прошёл проверку: " + _engineStatusError, Theme.Danger);
                    SetMode(UiMode.NoEngine);
                    return;
                }
                LogAuto(updated
                    ? "Движок zapret2 обновлён до v" + _engine.InstalledVersion + ". Обход выключен — проверяю доступ заново."
                    : "Работа с обновлениями остановила обход DPI. Проверяю доступ заново.", Theme.TextSecondary);
                await CheckAccessAsync();
            }
            else
            {
                UpdateHeaderPills();
            }
        }

        private async void OnMaintenanceLinkClick(object sender, EventArgs e)
        {
            if (_operationBusy || _closing || _tunnelBusy || _mode == UiMode.WarpConnecting || _mode == UiMode.AutoConnecting || _mode == UiMode.AutoActive) return;
            bool wasRunning = _engine.IsRunning;
            bool uninstallScheduled = false;
            string message = null;
            _watchTimer.Stop();
            try
            {
                using (MaintenanceForm dialog = new MaintenanceForm(_engine, _sessionLog))
                {
                    dialog.ShowDialog(this);
                    uninstallScheduled = dialog.UninstallScheduled;
                    message = dialog.LastResultMessage;
                }
            }
            catch (Exception ex)
            {
                LogAuto("Не удалось открыть окно обслуживания: " + ex.Message, Theme.Danger);
            }
            finally
            {
                if (!_closing && !uninstallScheduled) _watchTimer.Start();
            }
            if (_closing) return;
            if (uninstallScheduled)
            {
                LogAuto("Удаление программы запущено. Закрываю Zapret2 Auto…", Theme.TextSecondary);
                Close();
                return;
            }
            if (!String.IsNullOrEmpty(message))
            {
                LogAuto("Обслуживание: " + message, Theme.TextSecondary);
            }
            bool stoppedByDialog = wasRunning && !_engine.IsRunning;
            if (stoppedByDialog || (_mode == UiMode.Connected && !_engine.IsRunning))
            {
                _engine.Stop();
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                await CheckAccessAsync();
            }
        }

        private void StartBusy()
        {
            _operationBusy = true;
            if (_operationCts != null) { try { _operationCts.Dispose(); } catch { } }
            _operationCts = new CancellationTokenSource();
        }

        private void EndBusy()
        {
            _operationBusy = false;
            if (_operationCts != null) { try { _operationCts.Dispose(); } catch { } _operationCts = null; }
        }

        private async Task CheckAccessAsync()
        {
            if (_operationBusy || _closing) return;
            StartBusy();
            CancellationToken ct = _operationCts.Token;
            try
            {
                if (_engine.IsRunning) _engine.Stop();
                _watchTimer.Stop();
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                _network = NetworkIdentity.Current();
                _savedCandidate = StrategyCatalog.Find(_state.GetSaved(_network.Key));
                SetMode(UiMode.Checking);
                SetAllRowsChecking();
                UpdateActionAvailability();
                LogAuto("Проверяю доступ без обхода…", Theme.TextSecondary);

                BaselineCheckResult b = await _tuner.CheckBaselineAsync(_activeTargets, ct);
                if (_closing) return;
                _lastResults = b.Targets;
                _activeTotal = b.Total;
                ApplyTargetResults(b.Targets);
                if (!b.BaseInternet)
                {
                    SetMode(UiMode.NoBase);
                    LogAuto("Базовый интернет недоступен. Проверьте Wi‑Fi или кабель.", Theme.Danger);
                }
                else if (b.OkCount == b.Total)
                {
                    SetMode(UiMode.AlreadyOnline);
                    LogAuto("Все выбранные сайты доступны напрямую (" + b.OkCount + "/" + b.Total + "). Обход не нужен.", Theme.Success);
                }
                else
                {
                    SetMode(UiMode.ReadyToTune);
                    LogAuto("Напрямую недоступны: " + FailedNames(b.Targets) + ". Можно запускать автоподбор.", Theme.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                if (!_closing) SetMode(UiMode.ReadyToTune);
            }
            catch (Exception ex)
            {
                if (!_closing)
                {
                    LogAuto("Ошибка проверки доступа: " + ex.Message, Theme.Danger);
                    ShowError("Проверка доступа не удалась", ex.Message);
                }
            }
            finally
            {
                EndBusy();
                if (!_closing)
                {
                    _watchTimer.Start();
                    UpdateActionAvailability();
                    RefreshStrategyCard();
                }
            }
        }

        private async Task StartTuneAsync(bool force)
        {
            if (_operationBusy || _closing) return;
            StartBusy();
            CancellationToken ct = _operationCts.Token;
            TuneResult result = null;
            Exception failure = null;
            _watchTimer.Stop();
            try
            {
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                _trialIndex = 0; _trialTotal = 0;
                _network = NetworkIdentity.Current();
                _savedCandidate = StrategyCatalog.Find(_state.GetSaved(_network.Key));
                SetMode(UiMode.Tuning);
                _progressLine.Value = 0f;
                _footLabel.Text = "Проверяю доступ без обхода…";
                LogAuto(force ? "Принудительный подбор: перебираю стратегии…" : "Запускаю автоподбор…", Theme.TextSecondary);

                Progress<TuneUpdate> progress = new Progress<TuneUpdate>(OnTuneUpdate);
                string preferred = _savedCandidate != null ? _savedCandidate.Id : null;
                result = await _tuner.RunAsync(_activeTargets, preferred, force, progress, ct);
            }
            catch (Exception ex)
            {
                failure = ex;
                _engine.Stop();
            }
            finally
            {
                EndBusy();
            }
            if (_closing) { _engine.Stop(); return; }
            _watchTimer.Start();
            if (failure != null)
            {
                LogAuto("Ошибка автоподбора: " + failure.Message, Theme.Danger);
                ShowError("Автоподбор не удался", failure.Message);
                UpdateActionAvailability();
                return;
            }
            if (result != null && result.Kind == TuneOutcomeKind.Cancelled && result.BaselineResults == null)
            {
                LogAuto("Подбор остановлен. Проверяю доступ без обхода…", Theme.TextSecondary);
                await CheckAccessAsync();
                return;
            }
            if (result != null) ApplyFinalResult(result);
            UpdateActionAvailability();
            RefreshStrategyCard();
        }

        private void OnTuneUpdate(TuneUpdate u)
        {
            if (_closing || u == null) return;
            if (u.Kind == TuneUpdateKind.TargetsChecking)
            {
                SetAllRowsChecking();
            }
            else if (u.Kind == TuneUpdateKind.TargetsUpdated)
            {
                _lastResults = u.Results;
                ApplyTargetResults(u.Results);
            }
            else if (u.Kind == TuneUpdateKind.CandidateStarted)
            {
                _trialCandidate = u.Candidate;
                _trialIndex = u.Index; _trialTotal = u.Total;
                SetAllRowsChecking();
                _footLabel.Text = "Стратегия " + u.Index + " из " + u.Total + " · " + u.Candidate.Name;
                _progressLine.Value = u.Total > 0 ? (float)(u.Index - 1) / u.Total : 0f;
                LogAuto("Пробую (" + u.Index + "/" + u.Total + "): " + u.Candidate.Name, Theme.Accent);
                RefreshStrategyCard();
            }
            else if (u.Kind == TuneUpdateKind.CandidateFinished)
            {
                _lastResults = u.Results;
                ApplyTargetResults(u.Results);
                if (u.Total > 0) _progressLine.Value = (float)u.Index / u.Total;
                bool perfect = u.OkCount == _activeTargets.Count;
                if (perfect)
                {
                    _footLabel.Text = "Готово: " + u.Candidate.Name;
                    _progressLine.Value = 1f;
                }
                LogAuto("Результат: " + u.Candidate.Name + " — " + BuildCandidateSummary(u),
                    perfect ? Theme.Success : (u.OkCount > 0 ? Theme.TextSecondary : Theme.TextMuted));
            }
        }

        private static string BuildCandidateSummary(TuneUpdate u)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(u.OkCount).Append('/').Append(u.Results != null ? u.Results.Length : 0).Append(" (");
            if (u.Results != null)
            {
                bool first = true;
                for (int i = 0; i < u.Results.Length; i++)
                {
                    TargetResult r = u.Results[i];
                    if (r == null) continue;
                    if (!first) sb.Append(", ");
                    first = false;
                    sb.Append(TargetName(r.TargetId)).Append(": ");
                    if (r.Ok) sb.Append("да");
                    else sb.Append("нет — ").Append(r.Detail);
                }
            }
            sb.Append(')');
            return sb.ToString();
        }

        private void ApplyFinalResult(TuneResult r)
        {
            _lastTuneAttempts = r.AttemptsTested;
            switch (r.Kind)
            {
                case TuneOutcomeKind.AlreadyOnline:
                    _trialCandidate = null;
                    _lastResults = r.Results;
                    ApplyTargetResults(r.Results);
                    SetMode(UiMode.AlreadyOnline);
                    LogAuto("Все выбранные сайты уже доступны напрямую. Подключение не требуется.", Theme.Success);
                    break;
                case TuneOutcomeKind.NoBaseInternet:
                    _trialCandidate = null;
                    _lastResults = r.Results;
                    ApplyTargetResults(r.Results);
                    SetMode(UiMode.NoBase);
                    LogAuto("Нет базового доступа в интернет. Проверьте Wi‑Fi или кабель.", Theme.Danger);
                    break;
                case TuneOutcomeKind.Connected:
                case TuneOutcomeKind.Partial:
                    _trialCandidate = null;
                    _activeCandidate = r.Candidate;
                    _activeSince = DateTime.Now;
                    _activeOk = r.OkCount;
                    _activeTotal = r.Total;
                    _activePartial = r.Kind == TuneOutcomeKind.Partial;
                    _lastResults = r.Results;
                    ApplyTargetResults(r.Results);
                    _network = NetworkIdentity.Current();
                    if (r.Candidate != null && _network.Key != "offline")
                    {
                        _state.SetSaved(_network.Key, r.Candidate.Id);
                        _state.Save();
                        _savedCandidate = StrategyCatalog.Find(r.Candidate.Id);
                    }
                    SetMode(UiMode.Connected);
                    LogAuto((r.Kind == TuneOutcomeKind.Partial ? "Частично подключено: " : "Подключено: ") + (r.Candidate != null ? r.Candidate.Name : "") +
                        " — " + r.OkCount + " из " + r.Total + ". Стратегия сохранена для сети " + _network.DisplayName + ".",
                        r.Kind == TuneOutcomeKind.Partial ? Theme.Warning : Theme.Success);
                    break;
                case TuneOutcomeKind.NoSolution:
                    _trialCandidate = null;
                    _lastResults = r.BaselineResults != null ? r.BaselineResults : r.Results;
                    ApplyTargetResults(_lastResults);
                    SetMode(UiMode.NoSolution);
                    LogAuto(String.IsNullOrEmpty(r.Message) ? "Рабочая стратегия не найдена." : r.Message, Theme.Warning);
                    break;
                case TuneOutcomeKind.Cancelled:
                    _trialCandidate = null;
                    if (r.BaselineResults == null) return;
                    _lastResults = r.BaselineResults != null ? r.BaselineResults : r.Results;
                    ApplyTargetResults(_lastResults);
                    if (!r.BaseInternet) { SetMode(UiMode.NoBase); LogAuto("Подбор остановлен. Базовый интернет недоступен.", Theme.Warning); }
                    else if (r.BaselineOk == r.Total) { SetMode(UiMode.AlreadyOnline); LogAuto("Подбор остановлен. Все сайты и так доступны напрямую.", Theme.TextSecondary); }
                    else { SetMode(UiMode.ReadyToTune); LogAuto("Подбор остановлен. Изменения не применены.", Theme.Warning); }
                    break;
                case TuneOutcomeKind.EngineError:
                    _trialCandidate = null;
                    _activeCandidate = null;
                    _activePartial = false;
                    _lastResults = r.BaselineResults != null ? r.BaselineResults : r.Results;
                    ApplyTargetResults(_lastResults);
                    string message = String.IsNullOrEmpty(r.Message) ? "winws2 завершился с ошибкой. Подробности в журнале." : r.Message;
                    LogAuto("Ошибка движка: " + message, Theme.Danger);
                    ShowError("Не удалось запустить обход", message);
                    break;
            }
        }

        private async Task DisconnectAsync()
        {
            if (_operationBusy || _closing) return;
            _watchTimer.Stop();
            _engine.Stop();
            LogAuto("Обход DPI выключен.", Theme.TextSecondary);
            _activeCandidate = null;
            _activePartial = false;
            _activeOk = 0;
            _trialCandidate = null;
            await CheckAccessAsync();
        }

        private async Task VerifyWhileConnectedAsync()
        {
            if (_operationBusy || _closing) return;
            if (_activeCandidate == null) { await CheckAccessAsync(); return; }
            StartBusy();
            CancellationToken ct = _operationCts.Token;
            _watchTimer.Stop();
            try
            {
                UpdateActionAvailability();
                _statusPill.SetState("ПРОВЕРЯЮ ДОСТУП", PillKind.Accent);
                SetAllRowsChecking();
                LogAuto("Проверяю доступ через активную стратегию…", Theme.TextSecondary);
                if (!_engine.IsRunning)
                {
                    throw new InvalidOperationException("winws2 уже не запущен. Нажмите «Попробовать снова».");
                }
                TargetResult[] results = await NetworkProbe.ProbeTargetsAsync(_activeTargets, ct);
                if (_closing) return;
                _lastResults = results;
                ApplyTargetResults(results);
                _activeOk = AutoTuner.CountOk(results);
                _activeTotal = _activeTargets.Count;
                _activePartial = _activeOk < _activeTotal;
                SetMode(UiMode.Connected);
                LogAuto("Проверка: " + _activeOk + " из " + _activeTotal + " целей доступны.", _activePartial ? Theme.Warning : Theme.Success);
            }
            catch (OperationCanceledException)
            {
                if (!_closing) SetMode(UiMode.Connected);
            }
            catch (Exception ex)
            {
                if (!_closing)
                {
                    LogAuto("Не удалось проверить доступ: " + ex.Message, Theme.Danger);
                    if (_engine.IsRunning) SetMode(UiMode.Connected);
                    else ShowError("Движок обхода остановился", ex.Message);
                }
            }
            finally
            {
                EndBusy();
                if (!_closing)
                {
                    _watchTimer.Start();
                    UpdateActionAvailability();
                    RefreshStrategyCard();
                }
            }
        }

        private void OnWatchTick(object sender, EventArgs e)
        {
            if (_closing || _operationBusy) return;
            if (_mode == UiMode.AutoActive)
            {
                AutoModeTick();
                return;
            }
            if (_mode == UiMode.AutoConnecting) return;
            if (_mode == UiMode.WarpConnecting || _mode == UiMode.WarpOn)
            {
                RefreshWarpStatusOnTick();
                return;
            }
            if (_mode == UiMode.Connected && !_engine.IsRunning)
            {
                _engine.Stop();
                string why = _engine.LastExitDescription;
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                _lastResults = null;
                SetAllRowsUnknown();
                LogAuto("Движок winws2 завершился неожиданно: " + why, Theme.Danger);
                ShowError("Движок обхода остановился", "winws2 завершился неожиданно (" + why + "). Нажмите «Попробовать снова» или откройте журнал.");
            }
        }

        // ------------------------- tunnels: Telegram and WARP -------------------------

        private void SetTelegramStatus(string text, Color color)
        {
            if (_closing || _telegramStatus == null || _telegramStatus.IsDisposed) return;
            _telegramStatus.Text = text;
            _telegramStatus.ForeColor = color;
        }

        private void SetWarpStatus(string text, Color color)
        {
            _warpStatusText = text ?? "";
            if (_closing || _warpStatus == null || _warpStatus.IsDisposed) return;
            _warpStatus.Text = _warpStatusText;
            _warpStatus.ForeColor = color;
        }

        private static string ShortText(string value, int max)
        {
            if (String.IsNullOrEmpty(value)) return "";
            string s = value.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length > max) s = s.Substring(0, max - 1) + "…";
            return s;
        }

        private async Task<string> StartTelegramCoreAsync()
        {
            if (_telegramBusy) return "";
            _telegramBusy = true;
            SetTelegramStatus("Запуск…", Theme.Accent);
            UpdateActionAvailability();
            try
            {
                string err = null;
                bool ok = await Task.Run(delegate
                {
                    string e;
                    bool r = _telegram.Start(out e);
                    err = e;
                    return r;
                });
                if (_closing) return "";
                if (ok)
                {
                    _state.TelegramProxyEnabled = true;
                    _state.Save();
                    SetTelegramStatus("Включён · 127.0.0.1:" + _telegram.Port, Theme.TextSecondary);
                    LogAuto("Telegram-прокси включён на 127.0.0.1:" + _telegram.Port + ". Нажмите «Открыть в Telegram».", Theme.TextSecondary);
                    return "";
                }
                _state.TelegramProxyEnabled = false;
                _state.Save();
                _telegramToggle.Checked = false;
                SetTelegramStatus("Не запущен", Theme.Danger);
                LogAuto("Telegram-прокси не запущен: " + err, Theme.Danger);
                return String.IsNullOrEmpty(err) ? "Неизвестная ошибка запуска Telegram-прокси." : err;
            }
            catch (Exception ex)
            {
                _state.TelegramProxyEnabled = false;
                _state.Save();
                _telegramToggle.Checked = false;
                SetTelegramStatus("Не запущен", Theme.Danger);
                LogAuto("Telegram-прокси: " + ex.Message, Theme.Danger);
                return ex.Message;
            }
            finally
            {
                _telegramBusy = false;
                if (!_closing)
                {
                    UpdateActionAvailability();
                    RefreshTelegramAvailability();
                }
            }
        }

        private void RefreshTelegramAvailability()
        {
            if (_closing || _telegramLink == null) return;
            _telegramLink.Enabled = _telegram.IsRunning && !_telegramBusy;
        }

        private async Task StartTelegramFromStateAsync()
        {
            if (!_state.TelegramProxyEnabled || _closing) return;
            string err = await StartTelegramCoreAsync();
            if (!String.IsNullOrEmpty(err) && !_closing)
            {
                LogAuto("Сохранённый Telegram-прокси не запустился: " + ShortText(err, 180), Theme.Warning);
            }
        }

        private async void OnTelegramToggleChanged(object sender, EventArgs e)
        {
            if (_closing || _telegramBusy) return;
            if (_telegramToggle.Checked)
            {
                string err = await StartTelegramCoreAsync();
                if (!String.IsNullOrEmpty(err) && !_closing)
                {
                    MessageBox.Show(this, err, "Telegram-прокси", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            else
            {
                _telegramBusy = true;
                SetTelegramStatus("Остановка…", Theme.TextSecondary);
                UpdateActionAvailability();
                try
                {
                    await Task.Run(delegate { _telegram.Stop(); });
                    _state.TelegramProxyEnabled = false;
                    _state.Save();
                    SetTelegramStatus("Выключен", Theme.TextMuted);
                    LogAuto("Telegram-прокси выключен.", Theme.TextSecondary);
                }
                catch (Exception ex)
                {
                    LogAuto("Ошибка остановки Telegram-прокси: " + ex.Message, Theme.Warning);
                }
                finally
                {
                    _telegramBusy = false;
                    if (!_closing)
                    {
                        UpdateActionAvailability();
                        RefreshTelegramAvailability();
                    }
                }
            }
        }

        private void OnTelegramLinkClick(object sender, EventArgs e)
        {
            if (_closing || _telegramBusy || !_telegram.IsRunning) return;
            string msg;
            bool ok = _telegram.OpenTelegramLink(out msg);
            if (!String.IsNullOrEmpty(msg))
            {
                LogAuto("Telegram: " + msg, ok ? Theme.TextSecondary : Theme.Warning);
                if (!ok) SetTelegramStatus("Ссылка скопирована", Theme.Warning);
                else SetTelegramStatus("Ожидает Telegram", Theme.TextSecondary);
            }
        }

        private async void OnWarpToggleChanged(object sender, EventArgs e)
        {
            if (_closing || _tunnelBusy) return;
            await SetWarpEnabledAsync(_warpToggle.Checked, false);
        }

        private string WarpFailureText(WarpStatusSnapshot st)
        {
            if (st != null && !String.IsNullOrEmpty(st.LastError)) return st.LastError;
            try
            {
                if (File.Exists(_warp.LogPath))
                {
                    string[] lines = File.ReadAllLines(_warp.LogPath, Encoding.UTF8);
                    for (int i = lines.Length - 1; i >= 0 && i >= lines.Length - 8; i--)
                    {
                        string l = lines[i].Trim();
                        if (l.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("fatal", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int idx = l.IndexOf(' ', 23);
                            return idx > 0 ? l.Substring(idx + 1).Trim() : l;
                        }
                    }
                }
            }
            catch { }
            return "не удалось установить туннель. Проверьте интернет или попробуйте позже.";
        }

        private async Task SetWarpEnabledAsync(bool want, bool startup)
        {
            if (_tunnelBusy || _closing) return;
            if (want && !WindowsCompat.SupportsWarp)
            {
                _warpToggle.Checked = false;
                SetWarpStatus("WARP недоступен на Windows 7/8: нужен Windows 10 или 11.", Theme.Warning);
                LogAuto("WARP недоступен на этой версии Windows: движок собран для Windows 10/11.", Theme.Warning);
                return;
            }
            if (!want && !_warpEnabled && !_warp.IsRunning)
            {
                _warpToggle.Checked = false;
                SetWarpStatus("Выключен. Автоподбор zapret2 работает как обычно.", Theme.TextSecondary);
                return;
            }
            bool needRecheck = false;
            bool succeeded = false;
            _tunnelBusy = true;
            try
            {
                if (want)
                {
                    _warpToggle.Checked = true;
                    _warpToggle.Enabled = false;
                    SetWarpStatus("Регистрирую устройство WARP…", Theme.Accent);
                    if (_engine.IsRunning)
                    {
                        _engine.Stop();
                        LogAuto("WARP: обход DPI остановлен, трафик переключается в туннель.", Theme.TextSecondary);
                    }
                    _activeCandidate = null;
                    _activePartial = false;
                    _activeOk = 0;
                    _trialCandidate = null;
                    _lastResults = null;
                    SetAllRowsUnknown();
                    SetMode(UiMode.WarpConnecting);
                    UpdateActionAvailability();

                    string regMessage = "";
                    bool regOk = false;
                    await Task.Run(delegate
                    {
                        string m;
                        bool ok = _warp.EnsureRegistered(out m);
                        regMessage = m;
                        regOk = ok;
                    });
                    if (_closing) return;
                    if (!String.IsNullOrEmpty(regMessage))
                        LogAuto("WARP: " + ShortText(regMessage, 260), regOk ? Theme.TextSecondary : Theme.Danger);
                    string failText = null;
                    WarpStatusSnapshot st = null;
                    if (regOk)
                    {
                        SetWarpStatus("Запускаю туннель и выбираю транспорт…", Theme.Accent);
                        string startError;
                        if (_warp.StartEngine(delegate(string msg) { LogAuto(msg, Theme.TextMuted); }, false, out startError))
                        {
                            DateTime deadline = DateTime.UtcNow.AddSeconds(78);
                            while (DateTime.UtcNow < deadline && !_closing)
                            {
                                if (_warp.ProcessExited) break;
                                st = _warp.ReadStatus();
                                if (st != null && st.Ready) break;
                                if (st != null && !String.IsNullOrEmpty(st.Endpoint))
                                    SetWarpStatus("Подключаюсь: " + st.TransportLabel + " · " + st.Endpoint, Theme.Accent);
                                await Task.Delay(400);
                            }
                            if (_closing) return;
                            if (st != null && st.Ready)
                            {
                                _warpEnabled = true;
                                _warpSummary = st.TransportLabel + " · " + st.Endpoint;
                                _state.WarpEnabled = true;
                                _state.Save();
                                SetWarpStatus("Включён · " + st.TransportLabel + "\r\nВесь IPv4-трафик ПК идёт через Cloudflare WARP.", Theme.TextSecondary);
                                LogAuto("WARP включён: " + _warpSummary + ". Весь IPv4-трафик ПК направлен в туннель.", Theme.Success);
                                succeeded = true;
                            }
                            else
                            {
                                if (_warp.ProcessExited)
                                {
                                    int code = _warp.ExitCode;
                                    LogAuto("Движок WARP завершился до подключения (код " + code + ").", Theme.Danger);
                                }
                                failText = WarpFailureText(st);
                            }
                        }
                        else
                        {
                            failText = startError;
                        }
                    }
                    else
                    {
                        failText = ShortText(regMessage, 240);
                    }

                    if (succeeded)
                    {
                        SetMode(UiMode.WarpOn);
                    }
                    else
                    {
                        try { _warp.StopAndWait(7000); } catch { }
                        _warpEnabled = false;
                        _warpSummary = "";
                        _state.WarpEnabled = false;
                        _state.Save();
                        _warpToggle.Checked = false;
                        string reason = String.IsNullOrEmpty(failText) ? "не удалось установить туннель." : failText;
                        SetWarpStatus("Не удалось подключиться. " + ShortText(reason, 150), Theme.Danger);
                        LogAuto("WARP не включён: " + ShortText(reason, 400), Theme.Danger);
                        if (!startup && !_closing)
                        {
                            MessageBox.Show(this,
                                "Не удалось подключить Cloudflare WARP.\r\n\r\n" + ShortText(reason, 500) +
                                "\r\n\r\nПроверьте интернет-соединение. Если API Cloudflare недоступен напрямую, временно включите системный HTTP-прокси или VPN и повторите.",
                                "WARP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        needRecheck = true;
                    }
                }
                else
                {
                    _warpToggle.Checked = false;
                    _warpToggle.Enabled = false;
                    SetWarpStatus("Отключаю WARP и восстанавливаю маршруты…", Theme.Accent);
                    LogAuto("WARP: отключаю туннель и возвращаю обычную маршрутизацию…", Theme.TextSecondary);
                    await Task.Run(delegate { _warp.StopAndWait(18000); });
                    if (_closing) return;
                    _warpEnabled = false;
                    _warpSummary = "";
                    _state.WarpEnabled = false;
                    _state.Save();
                    SetWarpStatus("Выключен. Автоподбор zapret2 работает как обычно.", Theme.TextSecondary);
                    LogAuto("WARP выключен. Маршруты Windows восстановлены.", Theme.TextSecondary);
                    needRecheck = true;
                }
            }
            catch (Exception ex)
            {
                LogAuto("Ошибка WARP: " + ex.Message, Theme.Danger);
                try { _warp.StopAndWait(6000); } catch { }
                _warpEnabled = false;
                _warpSummary = "";
                _state.WarpEnabled = false;
                _state.Save();
                _warpToggle.Checked = false;
                if (!_closing) SetWarpStatus("Ошибка WARP: " + ShortText(ex.Message, 160), Theme.Danger);
                needRecheck = true;
            }
            finally
            {
                _tunnelBusy = false;
                if (!_closing) UpdateActionAvailability();
            }
            if (needRecheck && !_closing)
            {
                SetMode(UiMode.Checking);
                await CheckAccessAsync();
            }
        }

        private void RefreshWarpStatusOnTick()
        {
            if (_closing || _tunnelBusy) return;
            if (_mode == UiMode.WarpConnecting) return;
            if (_mode != UiMode.WarpOn) return;
            if (_warp.ProcessExited)
            {
                LogAuto("Движок WARP завершился неожиданно (код " + _warp.ExitCode + "). Отключаю туннель.", Theme.Danger);
                _warpToggle.Checked = false;
                return;
            }
            WarpStatusSnapshot st = _warp.ReadStatus();
            if (st == null) return;
            if (st.Ready)
            {
                string summary = st.TransportLabel + " · " + st.Endpoint;
                if (summary != _warpSummary)
                {
                    _warpSummary = summary;
                    SetMode(UiMode.WarpOn);
                }
                SetWarpStatus("Включён · " + st.TransportLabel + "\r\nВесь IPv4-трафик ПК идёт через Cloudflare WARP.", Theme.TextSecondary);
            }
            else
            {
                SetWarpStatus("Переподключение: " + st.TransportLabel + (String.IsNullOrEmpty(st.Endpoint) ? "" : " · " + st.Endpoint), Theme.Warning);
            }
        }

        // ------------------------- RKN hostlist updates -------------------------

        private async void OnListsLinkClick(object sender, EventArgs e)
        {
            if (_closing || _listsBusy) return;
            await RunListsUpdateAsync(true);
        }

        private async Task RunListsUpdateAsync(bool interactive)
        {
            if (_listsBusy || _closing) return;
            _listsBusy = true;
            if (_listsLink != null) _listsLink.Text = "Обновляю…";
            UpdateActionAvailability();
            LogAuto("Списки РКН: проверяю 3 источника — z2k RKN List.txt, z2k/runetfreedom ru-blocked.txt, Antifilter community…", Theme.TextSecondary);
            RknUpdateResult result = null;
            string failure = null;
            try
            {
                IProgress<string> progress = new Progress<string>(delegate(string message)
                {
                    if (!_closing) LogAuto("Списки РКН: " + message, Theme.TextMuted);
                });
                result = await Task.Run(delegate { return RknListUpdater.Update(progress); });
            }
            catch (Exception ex) { failure = ex.Message; }
            if (_closing) return;
            _listsBusy = false;
            if (_listsLink != null) _listsLink.Text = "Списки РКН";
            UpdateActionAvailability();
            if (failure != null)
            {
                LogAuto("Списки РКН: ошибка обновления: " + failure, Theme.Danger);
                if (interactive)
                    MessageBox.Show(this, "Не удалось проверить хостлисты РКН.\r\n\r\n" + ShortText(failure, 500) + "\r\n\r\nСуществующий список не изменён.", "Хостлисты РКН", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (result == null) return;
            LogAuto("Списки РКН: " + result.Summary.Replace("\n", " | "), result.AnySuccess ? (result.AnyUpdated ? Theme.Success : Theme.TextSecondary) : Theme.Danger);
            if (result.AnyUpdated && _autoRunning && _autoCandidate != null && _engine.IsRunning)
            {
                try
                {
                    _engine.AutoModeActive = true;
                    _engine.Stop();
                    _engine.Start(_autoCandidate);
                    LogAuto("Списки РКН: DPI-движок перезапущен с новым хостлистом.", Theme.TextSecondary);
                }
                catch (Exception ex) { LogAuto("Списки РКН: не удалось перезапустить DPI: " + ex.Message, Theme.Warning); }
            }
            if (interactive)
            {
                string text = result.Summary;
                if (result.AnyUpdated && _autoRunning) text += "\r\n\r\nDPI-движок перезапущен с новым списком.";
                if (!result.AnySuccess) text += "\r\n\r\nСуществующий хостлист сохранён без изменений.";
                MessageBox.Show(this, text, "Хостлисты РКН", MessageBoxButtons.OK,
                    result.AnySuccess ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
        }

        private async Task AutoUpdateListsIfDueAsync()
        {
            if (_closing || _listsBusy) return;
            try
            {
                if (!RknListUpdater.ShouldAutoCheck()) return;
                await RunListsUpdateAsync(false);
            }
            catch (Exception ex)
            {
                if (!_closing) LogAuto("Списки РКН: автообновление не выполнено: " + ex.Message, Theme.Warning);
            }
        }

        // ------------------------- fully automatic DPI + split-WARP mode -------------------------

        private async void OnAutoButtonClick(object sender, EventArgs e)
        {
            if (_closing) return;
            if (_autoRunning)
            {
                await StopAutoModeAsync();
                return;
            }
            if (_autoStarting || _autoStopping || _operationBusy || _tunnelBusy || _warpEnabled) return;
            await StartAutoModeAsync();
        }

        private void OnAutoTuneProgress(TuneUpdate u)
        {
            if (_closing || u == null) return;
            if (u.Kind == TuneUpdateKind.CandidateStarted && u.Candidate != null)
            {
                _footLabel.Text = "Полный автомат: пробую " + u.Candidate.Name + " (" + u.Index + "/" + u.Total + ")…";
                LogAuto("Автомат: пробую " + u.Candidate.Name + " (" + u.Index + "/" + u.Total + ")…", Theme.TextSecondary);
            }
            else if (u.Kind == TuneUpdateKind.CandidateFinished && u.Candidate != null && u.OkCount > 0)
            {
                LogAuto("Автомат: " + u.Candidate.Name + " — " + u.OkCount + " из " + u.Total + ".", Theme.TextMuted);
            }
        }

        private string AutoTuneResultText(TuneResult r)
        {
            if (r == null) return "нет результата";
            if (r.Kind == TuneOutcomeKind.Connected) return "найдена стратегия " + (r.Candidate != null ? r.Candidate.Name : "?") + " (все цели открылись)";
            if (r.Kind == TuneOutcomeKind.Partial) return "лучшая стратегия " + (r.Candidate != null ? r.Candidate.Name : "?") + " открыла " + r.OkCount + " из " + r.Total;
            if (r.Kind == TuneOutcomeKind.AlreadyOnline) return "цели уже доступны напрямую";
            if (r.Kind == TuneOutcomeKind.NoSolution) return "ни одна стратегия не улучшила доступ";
            if (r.Kind == TuneOutcomeKind.NoBaseInternet) return "нет базового интернета";
            return r.Kind.ToString() + (String.IsNullOrEmpty(r.Message) ? "" : ": " + r.Message);
        }

        private async Task<bool> StartSplitWarpForAutoAsync(CancellationToken ct)
        {
            string regMessage = "";
            bool regOk = false;
            await Task.Run(delegate
            {
                string m;
                bool ok = _warp.EnsureRegistered(out m);
                regMessage = m;
                regOk = ok;
            });
            ct.ThrowIfCancellationRequested();
            if (!String.IsNullOrEmpty(regMessage))
                LogAuto("Автомат · WARP: " + ShortText(regMessage, 260), regOk ? Theme.TextSecondary : Theme.Warning);
            if (!regOk) return false;
            SetWarpStatus("Автомат: запускаю выборочный WARP…", Theme.Accent);
            string startError;
            if (!_warp.StartEngine(delegate(string msg) { LogAuto("Автомат · WARP: " + msg, Theme.TextMuted); }, true, out startError))
            {
                LogAuto("Автомат: WARP не запущен: " + startError, Theme.Warning);
                return false;
            }
            WarpStatusSnapshot st = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(78);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (_warp.ProcessExited) break;
                st = _warp.ReadStatus();
                if (st != null && st.Ready) break;
                if (st != null && !String.IsNullOrEmpty(st.Endpoint))
                    SetWarpStatus("Автомат: WARP " + st.TransportLabel + " · " + st.Endpoint, Theme.Accent);
                await Task.Delay(400, ct);
            }
            if (st != null && st.Ready)
            {
                LogAuto("Автомат: выборочный WARP готов (" + st.TransportLabel + " · " + st.Endpoint + ").", Theme.TextSecondary);
                return true;
            }
            LogAuto("Автомат: WARP не подключился — продолжаю только с DPI.", Theme.Warning);
            return false;
        }

        private async Task RestartAutoDpiAsync(CandidateDef candidate, CancellationToken ct)
        {
            if (candidate == null) return;
            try
            {
                _engine.AutoModeActive = true;
                _engine.Stop();
                ct.ThrowIfCancellationRequested();
                _engine.Start(candidate);
                await Task.Delay(1500, ct);
                if (!_engine.IsRunning)
                    LogAuto("Автомат: DPI-движок не перезапустился после обновления WARP-исключений: " + _engine.LastExitDescription, Theme.Warning);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { LogAuto("Автомат: ошибка перезапуска DPI: " + ex.Message, Theme.Warning); }
        }

        private void ProcessAutoHostlist()
        {
            string[] domains = AutoModeFiles.ReadDomainLines(AutoModeFiles.AutoHostlist);
            bool added = false;
            for (int i = 0; i < domains.Length; i++)
            {
                string d = domains[i];
                if (_autoProcessedHosts.Contains(d)) continue;
                _autoProcessedHosts.Add(d);
                LogAuto("Автохостлист: обнаружен " + d + ( _autoWarpAvailable ? " → направляю в WARP." : " (WARP-фолбэк недоступен)."), Theme.TextSecondary);
                if (_autoWarpAvailable && _autoRouter.AddDomain(d) > 0) added = true;
            }
            if (added)
            {
                string err;
                if (_autoRouter.Apply(out err))
                {
                    LogAuto("Автомат: WARP-маршруты автохостлиста обновлены: " + _autoRouter.DomainCount + " hostname, " + _autoRouter.InstalledCount + " маршрутов.", Theme.TextSecondary);
                    if (_autoCandidate != null && _engine.IsRunning)
                    {
                        _engine.AutoModeActive = true;
                        _engine.Stop();
                        try { _engine.Start(_autoCandidate); }
                        catch (Exception ex) { LogAuto("Автомат: не удалось перезапустить DPI после автохостлиста: " + ex.Message, Theme.Warning); }
                    }
                }
                else LogAuto("Автомат: WARP-маршрут не добавлен: " + err, Theme.Danger);
            }
            _autoWarpDomainCount = _autoRouter.DomainCount;
            _autoWarpRouteCount = _autoRouter.InstalledCount;
        }

        private string BuildAutoSummary()
        {
            string dpi = _autoCandidate != null ? _autoCandidate.Name : "не активен";
            string w = _autoWarpAvailable
                ? ("WARP: " + _autoWarpDomainCount + " hostname, " + _autoWarpRouteCount + " маршрутов.")
                : "WARP-фолбэк недоступен.";
            return "DPI: " + dpi + ". " + w + " Автохостлист и dynamic TTL включены.";
        }

        private async Task CleanupAutoResourcesAsync()
        {
            try { _engine.AutoModeActive = false; } catch { }
            try { if (_engine.IsRunning) _engine.Stop(); } catch { }
            try { _autoRouter.RemoveAllRoutes(); } catch { }
            try { await Task.Run(delegate { _warp.StopAndWait(14000); }); } catch { }
            _autoRunning = false;
            _autoStarting = false;
            _autoStopping = false;
            _autoWarpAvailable = false;
            _autoCandidate = null;
            _autoWarpDomainCount = 0;
            _autoWarpRouteCount = 0;
            _autoSummary = "";
            if (!_warpEnabled && !_closing) SetWarpStatus("Выключен. Автоподбор zapret2 работает как обычно.", Theme.TextMuted);
        }

        private async Task StartAutoModeAsync()
        {
            if (_operationBusy || _tunnelBusy || _closing || _autoRunning || _autoStarting || _warpEnabled || _listsBusy) return;
            if (!File.Exists(AutoModeFiles.RknHostlist))
            {
                MessageBox.Show(this, "Не найден хостлист РКН: " + AutoModeFiles.RknHostlist + ". Распакуйте архив программы полностью.", "Полный автомат", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            StartBusy();
            CancellationToken ct = _operationCts.Token;
            _autoStarting = true;
            _autoRunning = false;
            _autoStopping = false;
            _autoCandidate = null;
            _autoWarpAvailable = false;
            _autoWarpDomainCount = 0;
            _autoWarpRouteCount = 0;
            _autoSummary = "";
            _autoProcessedHosts.Clear();
            _autoRouter.ResetForAutoStart();
            AutoModeFiles.EnsureRuntimeFiles();
            bool activated = false;
            string failMessage = null;
            bool cancelled = false;
            try
            {
                _watchTimer.Stop();
                if (_engine.IsRunning) _engine.Stop();
                _activeCandidate = null;
                _activePartial = false;
                _activeOk = 0;
                _trialCandidate = null;
                _lastResults = null;
                SetAllRowsUnknown();
                SetMode(UiMode.AutoConnecting);
                UpdateActionAvailability();
                LogAuto("Полный автомат: RKN-хостлист, автохостлист, dynamic TTL и split-WARP.", Theme.TextSecondary);

                bool warpOk = false;
                if (!WindowsCompat.SupportsWarp)
                {
                    LogAuto("Автомат: WARP недоступен на Windows 7/8 — работаю только с DPI (RKN, автохостлист, dynamic TTL).", Theme.Warning);
                }
                else
                {
                    try { warpOk = await StartSplitWarpForAutoAsync(ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { LogAuto("Автомат: ошибка WARP: " + ex.Message, Theme.Warning); }
                }
                _autoWarpAvailable = warpOk;

                _engine.AutoModeActive = true;
                CandidateDef preferred = StrategyCatalog.Find(_state.GetSaved(_network.Key));
                LogAuto("Автомат: подбираю DPI-стратегию с хостлистами РКН и авто-TTL…", Theme.TextSecondary);
                TuneResult result = await _tuner.RunAsync(_activeTargets, preferred != null ? preferred.Id : null, true, new Progress<TuneUpdate>(OnAutoTuneProgress), ct);
                if (result == null) throw new InvalidOperationException("Автотюнер не вернул результат.");
                LogAuto("Автомат: DPI-этап — " + AutoTuneResultText(result) + ".", result.Candidate != null ? Theme.Success : Theme.Warning);
                if (result.Kind == TuneOutcomeKind.NoBaseInternet)
                    throw new InvalidOperationException("Нет базового доступа в интернет для автонастройки.");
                CandidateDef chosen = result.Candidate != null ? result.Candidate : (preferred != null ? preferred : StrategyCatalog.Candidates[0]);
                if (result.Candidate == null)
                    LogAuto("Автомат: подходящей стратегии не найдено; пробую запустить " + chosen.Name + " для частичного DPI-обхода.", Theme.Warning);
                if (!_engine.IsRunning)
                {
                    _engine.AutoModeActive = true;
                    _engine.Start(chosen);
                    await Task.Delay(1700, ct);
                }
                _autoCandidate = _engine.IsRunning ? chosen : null;
                if (_autoCandidate == null) LogAuto("Автомат: winws2 не запустился; DPI-этап пропущен.", Theme.Warning);

                TargetDef[] probes = AutoModeCatalog.BuildProbes(_activeTargets);
                AutoModeFiles.WriteLines(AutoModeFiles.ProbeDomains, AutoModeCatalog.ProbeDomains(_activeTargets));
                TargetResult[] probeResults = await NetworkProbe.ProbeTargetsAsync(probes, ct);
                ct.ThrowIfCancellationRequested();
                List<TargetDef> failedProbes = new List<TargetDef>();
                List<string> failedHosts = new List<string>();
                bool telegramFailed = false;
                for (int i = 0; i < probes.Length; i++)
                {
                    TargetResult tr = probeResults[i];
                    if (tr != null && tr.Ok) continue;
                    TargetDef t = probes[i];
                    failedProbes.Add(t);
                    string host = AutoModeCatalog.HostOfUrl(t.Url);
                    GeoBlockResult geo = null;
                    try { geo = await Task.Run(delegate { return GeoBlockDetector.Check(t.Url); }); } catch { }
                    bool geoBlocked = geo != null && (geo.GeoBlocked || geo.StatusCode == 403 || geo.StatusCode == 451);
                    if (String.Equals(t.Id, "auto-telegram", StringComparison.OrdinalIgnoreCase)) telegramFailed = true;
                    LogAuto("Автомат: " + t.Name + " после DPI недоступен" + (tr != null && !String.IsNullOrEmpty(tr.Detail) ? " (" + tr.Detail + ")" : "") +
                        (geoBlocked ? " — возможна геоблокировка/запрет по странице или региону" : "") + ".", geoBlocked ? Theme.Warning : Theme.TextSecondary);
                    if (host.Length > 0 && !failedHosts.Contains(host)) failedHosts.Add(host);
                }

                bool routesAdded = false;
                if (_autoWarpAvailable && (failedHosts.Count > 0 || telegramFailed))
                {
                    for (int i = 0; i < failedHosts.Count; i++)
                    {
                        string h = failedHosts[i];
                        _autoProcessedHosts.Add(h);
                        if (_autoRouter.AddDomain(h) > 0) routesAdded = true;
                    }
                    if (telegramFailed)
                    {
                        string[] ranges = TelegramIpList.ReadRanges();
                        for (int i = 0; i < ranges.Length; i++)
                            if (_autoRouter.AddDestination(ranges[i])) routesAdded = true;
                        if (ranges.Length > 0)
                            LogAuto("Автомат: Telegram недоступен после DPI — все диапазоны Telegram направляются в WARP (" + ranges.Length + ").", Theme.Warning);
                    }
                    string routeError;
                    if (_autoRouter.Apply(out routeError))
                    {
                        LogAuto("Автомат: WARP-фолбэк для " + _autoRouter.DomainCount + " hostname, установлено " + _autoRouter.InstalledCount + " маршрутов.", Theme.TextSecondary);
                        if (routesAdded && failedProbes.Count > 0)
                        {
                            await RestartAutoDpiAsync(_autoCandidate, ct);
                            await Task.Delay(900, ct);
                            TargetResult[] after = await NetworkProbe.ProbeTargetsAsync(failedProbes.ToArray(), ct);
                            int opened = 0;
                            for (int i = 0; i < after.Length; i++) if (after[i] != null && after[i].Ok) opened++;
                            LogAuto("Автомат: повторная проверка после WARP — открылось " + opened + " из " + failedProbes.Count +
                                " проблемных направлений (страницы с 403/JS-проверкой могут не проходить автоматическую проверку).", opened > 0 ? Theme.Success : Theme.Warning);
                        }
                    }
                    else LogAuto("Автомат: не удалось установить WARP-маршруты: " + routeError, Theme.Danger);
                }
                else if (failedHosts.Count > 0 && !_autoWarpAvailable)
                {
                    LogAuto("Автомат: есть недоступные направления (" + String.Join(", ", failedHosts.ToArray()) + "), но WARP-фолбэк не подключён.", Theme.Warning);
                }

                ProcessAutoHostlist();
                _autoWarpDomainCount = _autoRouter.DomainCount;
                _autoWarpRouteCount = _autoRouter.InstalledCount;
                _autoSummary = BuildAutoSummary();
                _autoLastHostScanUtc = DateTime.UtcNow;
                _autoRunning = true;
                _autoStarting = false;
                activated = true;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                _autoStarting = false;
            }
            catch (Exception ex)
            {
                _autoStarting = false;
                failMessage = ex.Message;
            }

            if (!activated)
            {
                try { await CleanupAutoResourcesAsync(); } catch { }
                EndBusy();
                if (!_closing)
                {
                    _watchTimer.Start();
                    if (cancelled) LogAuto("Автомат: настройка отменена.", Theme.Warning);
                    else
                    {
                        LogAuto("Полный автомат не запущен: " + failMessage, Theme.Danger);
                        MessageBox.Show(this, "Не удалось запустить полный автомат.\r\n\r\n" + ShortText(failMessage, 600), "Полный автомат", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    SetMode(UiMode.Checking);
                    await CheckAccessAsync();
                }
                return;
            }

            EndBusy();
            if (!_closing)
            {
                _watchTimer.Start();
                SetMode(UiMode.AutoActive);
                LogAuto("Полный автомат включён: DPI — " + (_autoCandidate != null ? _autoCandidate.Name : "не активен") +
                    "; WARP — " + (_autoWarpAvailable ? "выборочный, маршрутов " + _autoWarpRouteCount : "недоступен") + ".", _autoWarpAvailable ? Theme.Success : Theme.Warning);
            }
        }

        private async Task StopAutoModeAsync()
        {
            if (_closing || _autoStopping || (!_autoRunning && !_autoStarting)) return;
            _autoStopping = true;
            UpdateActionAvailability();
            LogAuto("Полный автомат: выключаю DPI и выборочный WARP…", Theme.TextSecondary);
            try
            {
                await CleanupAutoResourcesAsync();
                LogAuto("Полный автомат выключен. Проверяю доступ заново.", Theme.TextSecondary);
            }
            catch (Exception ex)
            {
                LogAuto("Автомат: ошибка остановки: " + ex.Message, Theme.Danger);
            }
            _autoStopping = false;
            if (!_closing)
            {
                SetMode(UiMode.Checking);
                await CheckAccessAsync();
            }
        }

        private void AutoModeTick()
        {
            if (_closing || !_autoRunning || _autoStopping || _operationBusy) return;
            if (_autoWarpAvailable && _warp.ProcessExited)
            {
                _autoWarpAvailable = false;
                LogAuto("Автомат: WARP-процесс завершился неожиданно (код " + _warp.ExitCode + "). WARP-фолбэк недоступен.", Theme.Warning);
                _autoSummary = BuildAutoSummary();
                if (_mode == UiMode.AutoActive)
                {
                    _description.Text = _autoSummary;
                    RefreshStrategyCard();
                }
            }
            if (DateTime.UtcNow < _autoLastHostScanUtc.AddSeconds(4)) return;
            _autoLastHostScanUtc = DateTime.UtcNow;
            ProcessAutoHostlist();
            string summary = BuildAutoSummary();
            if (summary != _autoSummary)
            {
                _autoSummary = summary;
                if (_mode == UiMode.AutoActive)
                {
                    _description.Text = _autoSummary;
                    RefreshStrategyCard();
                    UpdateActionAvailability();
                }
            }
        }

        // ------------------------- settings menu -------------------------

        private void OnSettingsLinkClick(object sender, EventArgs e)
        {
            if (_operationBusy || _closing || _tunnelBusy || _mode == UiMode.WarpOn || _mode == UiMode.WarpConnecting || _mode == UiMode.AutoActive || _mode == UiMode.AutoConnecting) return;
            if (_settingsMenu != null)
            {
                try { _settingsMenu.Close(); } catch { }
                _settingsMenu = null;
            }
            _settingsMenu = new ContextMenuStrip();
            _settingsMenu.ShowImageMargin = false;
            _settingsMenu.ShowCheckMargin = false;
            _settingsMenu.BackColor = Theme.SurfaceRaised;
            _settingsMenu.ForeColor = Theme.Text;
            _settingsMenu.Font = Theme.Font(9.25f, FontStyle.Regular);
            _settingsMenu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable());
            for (int i = 0; i < TargetCatalog.All.Length; i++)
            {
                TargetDef t = TargetCatalog.All[i];
                ToolStripMenuItem item = new ToolStripMenuItem();
                item.Tag = t;
                item.ForeColor = Theme.Text;
                item.Text = (_state.Enabled.Contains(t.Id) ? "✓  " : "     ") + t.Name;
                item.Click += OnTargetMenuItemClick;
                _settingsMenu.Items.Add(item);
            }
            _settingsMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem reset = new ToolStripMenuItem("Сбросить сохранённые стратегии");
            reset.ForeColor = Theme.Text;
            reset.Click += OnResetSavedClick;
            _settingsMenu.Items.Add(reset);
            _settingsMenu.Closed += OnSettingsMenuClosed;
            _settingsMenu.Show(_settingsLink, new Point(0, _settingsLink.Height + 2));
            if (_settingsDirty) SchedulePendingSettingsApply();
        }

        private void OnTargetMenuItemClick(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item == null) return;
            TargetDef t = item.Tag as TargetDef;
            if (t == null) return;
            bool enabled = _state.Enabled.Contains(t.Id);
            if (enabled && _state.Enabled.Count <= 1)
            {
                LogAuto("Должна остаться хотя бы одна цель проверки.", Theme.Warning);
                return;
            }
            if (enabled) _state.Enabled.Remove(t.Id);
            else _state.Enabled.Add(t.Id);
            item.Text = (_state.Enabled.Contains(t.Id) ? "✓  " : "     ") + t.Name;
            _settingsDirty = true;
            SchedulePendingSettingsApply();
        }

        private void OnResetSavedClick(object sender, EventArgs e)
        {
            _state.ClearSaved();
            _state.Save();
            _savedCandidate = null;
            LogAuto("Сохранённые стратегии сброшены. Активное подключение, если оно есть, продолжает работать.", Theme.TextSecondary);
            RefreshStrategyCard();
        }

        private void OnSettingsMenuClosed(object sender, ToolStripDropDownClosedEventArgs e)
        {
            ContextMenuStrip menu = sender as ContextMenuStrip;
            _settingsMenu = null;
            if (menu != null)
            {
                // Disposing a ContextMenuStrip inside its own Closed handler makes WinForms
                // touch a disposed drop-down when the item-click message unwinds. Dispose it
                // a little later, off the event path. GC would also clean it up eventually.
                System.Windows.Forms.Timer cleanup = new System.Windows.Forms.Timer();
                cleanup.Interval = 700;
                cleanup.Tick += delegate(object s, EventArgs args)
                {
                    cleanup.Stop();
                    cleanup.Dispose();
                    try { menu.Dispose(); } catch { }
                };
                cleanup.Start();
            }
            // WinForms may raise Closed before the item's Click handler. A small polling timer
            // waits for the drop-down to finish closing and for the Click to flip _settingsDirty,
            // then applies the changes once, on the UI thread.
            SchedulePendingSettingsApply();
        }

        private void SchedulePendingSettingsApply()
        {
            if (_closing || _settingsApplyTimer != null) return;
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 180;
            _settingsApplyTimer = timer;
            timer.Tick += async delegate(object s, EventArgs args)
            {
                if (_closing) { timer.Stop(); timer.Dispose(); return; }
                if (_settingsMenu != null && _settingsMenu.Visible) return;
                if (_operationBusy) return;
                timer.Stop();
                timer.Dispose();
                if (_settingsApplyTimer == timer) _settingsApplyTimer = null;
                if (_closing) return;
                await ApplyPendingSettingsAsync();
            };
            timer.Start();
        }

        private async Task ApplyPendingSettingsAsync()
        {
            if (!_settingsDirty) return;
            _settingsDirty = false;
            _state.Save();
            RebuildTargetRows(true);
            _network = NetworkIdentity.Current();
            _savedCandidate = StrategyCatalog.Find(_state.GetSaved(_network.Key));
            LogAuto("Набор целей изменён: " + ActiveTargetNames() + ".", Theme.TextSecondary);
            if (_mode == UiMode.Connected) await VerifyWhileConnectedAsync();
            else if (_mode != UiMode.Checking && _mode != UiMode.Tuning && _mode != UiMode.NoEngine && !_operationBusy)
                await CheckAccessAsync();
            else RefreshStrategyCard();
        }

        private string ActiveTargetNames()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < _activeTargets.Count; i++) names.Add(_activeTargets[i].Name);
            return String.Join(", ", names.ToArray());
        }

        // ------------------------- closing -------------------------

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_closing) return;
            _closing = true;
            try { if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; } } catch { }
            try { if (_trayMenu != null) { _trayMenu.Dispose(); _trayMenu = null; } } catch { }
            try { if (_trayIconImage != null) { _trayIconImage.Dispose(); _trayIconImage = null; } } catch { }
            try { if (_watchTimer != null) _watchTimer.Stop(); } catch { }
            try { if (_operationCts != null) _operationCts.Cancel(); } catch { }
            try { _engine.AutoModeActive = false; if (_engine.IsRunning) _engine.Stop(); } catch { }
            try { _autoRouter.RemoveAllRoutes(); } catch { }
            try { _telegram.Dispose(); } catch { }
            try { _warp.StopAndWait(12000); } catch { }
            try { _engine.Dispose(); } catch { }
            _sessionLog.Write("auto", "Программа закрыта. Обход DPI и туннели остановлены.");
            _sessionLog.Dispose();
        }
    }
}
