using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal sealed class MaintenanceForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly EngineService _engine;
        private readonly SessionLog _log;
        private bool _busy;
        private bool _serviceRemoved;
        private bool _uninstallScheduled;
        private string _lastResultMessage = "";
        private StatusPill _servicePill;
        private Label _serviceStatus;
        private Label _resultLabel;
        private GradientButton _removeServiceButton;
        private GradientButton _removeProgramButton;
        private DarkCheckBox _removeDataCheck;

        public bool UninstallScheduled { get { return _uninstallScheduled; } }
        public bool ServiceRemoved { get { return _serviceRemoved; } }
        public string LastResultMessage { get { return _lastResultMessage; } }

        public MaintenanceForm(EngineService engine, SessionLog log)
        {
            _engine = engine;
            _log = log;
            BuildWindow();
            BuildUi();
            Shown += OnShown;
            KeyPreview = true;
        }

        private void BuildWindow()
        {
            Text = "Сервис и удаление — Zapret2 Auto";
            ClientSize = new Size(760, 524);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgTop;
            ForeColor = Theme.Text;
            Font = Theme.Font(9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            DoubleBuffered = true;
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
                    DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.BgTop);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        private static Label MakeLabel(string text, int x, int y, int w, int h, float size, FontStyle style,
            Color fore, Color back, ContentAlignment align)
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
            l.TextAlign = align;
            l.TabStop = false;
            return l;
        }

        private static CardPanel Card(int x, int y, int w, int h, int radius, Color fill)
        {
            CardPanel p = new CardPanel();
            p.Location = new Point(x, y);
            p.Size = new Size(w, h);
            p.Radius = radius;
            p.FillColor = fill;
            p.BackColor = fill;
            p.BorderColor = Theme.Border;
            return p;
        }

        private void BuildUi()
        {
            Controls.Add(MakeLabel("Сервис и удаление", 24, 12, 560, 36, 19.5f, FontStyle.Bold, Theme.Text, Theme.BgTop, ContentAlignment.MiddleLeft));
            Controls.Add(MakeLabel("Управление драйвером WinDivert и удаление Zapret2 Auto", 26, 47, 620, 20, 8.75f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleLeft));
            Controls.Add(MakeLabel("Zapret2 Auto " + AppInfo.AppVersion, 548, 24, 188, 20, 8.25f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleRight));

            // ----- WinDivert service -----
            CardPanel service = Card(24, 78, 712, 176, 18, Theme.Surface);
            service.Controls.Add(MakeLabel("СЛУЖБА WINDIVERT", 20, 12, 400, 20, 8.5f, FontStyle.Bold, Theme.Warning, Theme.Surface, ContentAlignment.MiddleLeft));
            Label svcDesc = MakeLabel(
                "Драйвер WinDivert устанавливается движком winws2 при запуске обхода. Кнопка ниже останавливает обход (если он включён), затем останавливает и удаляет системную службу WinDivert. Файлы программы остаются на месте. При следующем запуске обхода winws2 снова установит службу.",
                20, 34, 672, 68, 9.15f, FontStyle.Regular, Theme.TextSecondary, Theme.Surface, ContentAlignment.TopLeft);
            service.Controls.Add(svcDesc);

            _removeServiceButton = new GradientButton();
            _removeServiceButton.Location = new Point(20, 111);
            _removeServiceButton.Size = new Size(340, 46);
            _removeServiceButton.BackColor = Theme.Surface;
            _removeServiceButton.Text = "Удалить службу WinDivert";
            _removeServiceButton.SetGlyph(ButtonGlyph.PowerOff);
            _removeServiceButton.SetStyle(ButtonStyle.Danger);
            _removeServiceButton.Click += OnRemoveServiceClick;
            service.Controls.Add(_removeServiceButton);

            _servicePill = new StatusPill();
            _servicePill.BackColor = Theme.Surface;
            _servicePill.Location = new Point(378, 106);
            service.Controls.Add(_servicePill);

            _serviceStatus = MakeLabel("Проверяю состояние службы…", 378, 137, 316, 34, 8.15f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.TopLeft);
            service.Controls.Add(_serviceStatus);
            Controls.Add(service);

            // ----- Program uninstall -----
            CardPanel uninstall = Card(24, 266, 712, 206, 18, Theme.Surface);
            uninstall.Controls.Add(MakeLabel("УДАЛЕНИЕ ПРОГРАММЫ", 20, 12, 400, 20, 8.5f, FontStyle.Bold, Theme.Danger, Theme.Surface, ContentAlignment.MiddleLeft));
            string appDir;
            try { appDir = Path.GetFullPath(AppPaths.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { appDir = AppPaths.BaseDirectory; }
            Label unDesc = MakeLabel(
                "Будут остановлены обход и служба WinDivert, удалены файлы программы:\r\n" + appDir +
                "\r\nПосле подтверждения программа закроется и удалится. Действие нельзя отменить.",
                20, 34, 672, 66, 9.1f, FontStyle.Regular, Theme.TextSecondary, Theme.Surface, ContentAlignment.TopLeft);
            uninstall.Controls.Add(unDesc);

            _removeDataCheck = new DarkCheckBox();
            _removeDataCheck.Location = new Point(20, 100);
            _removeDataCheck.Size = new Size(500, 28);
            _removeDataCheck.BackColor = Theme.Surface;
            _removeDataCheck.Font = Theme.Font(9.25f, FontStyle.Regular);
            _removeDataCheck.Text = "Удалить настройки, журналы и резервные копии";
            _removeDataCheck.Checked = true;
            uninstall.Controls.Add(_removeDataCheck);

            Label dataPath = MakeLabel(Path.GetFullPath(AppPaths.DataDirectory) + "  ·  state.ini, logs, updates, backups",
                48, 128, 640, 20, 8.15f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft);
            uninstall.Controls.Add(dataPath);

            _removeProgramButton = new GradientButton();
            _removeProgramButton.Location = new Point(20, 154);
            _removeProgramButton.Size = new Size(340, 46);
            _removeProgramButton.BackColor = Theme.Surface;
            _removeProgramButton.Text = "Удалить программу…";
            _removeProgramButton.SetGlyph(ButtonGlyph.Bolt);
            _removeProgramButton.SetStyle(ButtonStyle.Danger);
            _removeProgramButton.Click += OnRemoveProgramClick;
            uninstall.Controls.Add(_removeProgramButton);

            _resultLabel = MakeLabel("", 378, 146, 316, 52, 8.6f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.TopLeft);
            uninstall.Controls.Add(_resultLabel);
            Controls.Add(uninstall);

            Controls.Add(MakeLabel("Действия выполняются с правами администратора. Закрытие окна ничего не удаляет.", 26, 487, 580, 24, 8.35f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleLeft));
            LinkLabel closeLink = new LinkLabel();
            closeLink.Text = "Закрыть";
            closeLink.Location = new Point(650, 487);
            closeLink.Size = new Size(86, 24);
            closeLink.Font = Theme.Font(9.25f, FontStyle.Regular);
            closeLink.BackColor = Theme.BgTop;
            closeLink.LinkColor = Theme.Accent;
            closeLink.ActiveLinkColor = Color.FromArgb(180, 198, 255);
            closeLink.VisitedLinkColor = Theme.Accent;
            closeLink.LinkBehavior = LinkBehavior.HoverUnderline;
            closeLink.LinkArea = new LinkArea(0, closeLink.Text.Length);
            closeLink.UseMnemonic = false;
            closeLink.TextAlign = ContentAlignment.MiddleRight;
            closeLink.Click += delegate(object s, EventArgs e) { Close(); };
            Controls.Add(closeLink);
        }

        private void OnShown(object sender, EventArgs e)
        {
            RefreshServiceState();
        }

        private void RefreshServiceState()
        {
            string detail;
            WinDivertServiceState state = MaintenanceService.QueryWinDivert(out detail);
            if (!String.IsNullOrEmpty(detail)) _log.Write("maintenance", "WinDivert query: " + detail);
            if (state == WinDivertServiceState.NotInstalled)
            {
                _servicePill.SetState("НЕ УСТАНОВЛЕНА", PillKind.Neutral);
                _serviceStatus.Text = "Служба WinDivert не установлена. Она появится при первом запуске обхода.";
                _serviceStatus.ForeColor = Theme.TextMuted;
                _removeServiceButton.Enabled = false;
                _removeServiceButton.Text = "Служба WinDivert не установлена";
            }
            else if (state == WinDivertServiceState.Running)
            {
                _servicePill.SetState("УСТАНОВЛЕНА", PillKind.Accent);
                _serviceStatus.Text = "Служба установлена и загружена. Она может работать и при выключенном обходе.";
                _serviceStatus.ForeColor = Theme.TextSecondary;
                _removeServiceButton.Enabled = true;
                _removeServiceButton.Text = "Удалить службу WinDivert";
            }
            else if (state == WinDivertServiceState.Stopped)
            {
                _servicePill.SetState("ОСТАНОВЛЕНА", PillKind.Neutral);
                _serviceStatus.Text = "Служба установлена, но остановлена. Её можно удалить.";
                _serviceStatus.ForeColor = Theme.TextSecondary;
                _removeServiceButton.Enabled = true;
                _removeServiceButton.Text = "Удалить службу WinDivert";
            }
            else if (state == WinDivertServiceState.Pending)
            {
                _servicePill.SetState("ПЕРЕХОДНОЕ СОСТОЯНИЕ", PillKind.Warning);
                _serviceStatus.Text = "Служба сейчас запускается или останавливается. Повторите через несколько секунд.";
                _serviceStatus.ForeColor = Theme.Warning;
            }
            else
            {
                _servicePill.SetState("НЕ УДАЛОСЬ ПРОВЕРИТЬ", PillKind.Warning);
                _serviceStatus.Text = "Не удалось проверить состояние службы WinDivert. Откройте окно ещё раз.";
                _serviceStatus.ForeColor = Theme.Warning;
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _removeProgramButton.Enabled = !busy;
            _removeServiceButton.Enabled = !busy && !_serviceRemoved && _removeServiceButton.Text != "Служба WinDivert не установлена";
            _removeDataCheck.Enabled = !busy;
        }

        private async void OnRemoveServiceClick(object sender, EventArgs e)
        {
            if (_busy || _serviceRemoved) return;
            string confirm =
                "Остановить обход DPI (если он запущен), затем остановить и удалить службу WinDivert?\r\n\r\n" +
                "Файлы Zapret2 Auto останутся на месте. Другие программы, использующие WinDivert, могут потерять соединение. " +
                "При следующем запуске обхода winws2 снова установит службу.";
            DialogResult answer = MessageBox.Show(this, confirm, "Удаление службы WinDivert", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            SetBusy(true);
            _resultLabel.Text = "";
            _lastResultMessage = "";
            try
            {
                if (_engine.IsRunning)
                {
                    _engine.Stop();
                    _log.Write("maintenance", "Engine stopped before WinDivert service removal.");
                }
                _serviceStatus.Text = "Останавливаю и удаляю службу WinDivert…";
                _serviceStatus.ForeColor = Theme.Accent;
                ServiceRemoveResult res = await Task.Run(delegate { return MaintenanceService.RemoveWinDivertService(); });
                _lastResultMessage = res.Message;
                _log.Write("maintenance", "Remove WinDivert service: " + res.Message);
                _serviceStatus.Text = res.Message;
                _serviceStatus.ForeColor = res.Success ? Theme.TextSecondary : Theme.Danger;
                _resultLabel.Text = res.Message;
                _resultLabel.ForeColor = res.Success ? Theme.TextSecondary : Theme.Danger;
                if (res.Success)
                {
                    _serviceRemoved = res.ServiceExisted;
                    if (_serviceRemoved)
                    {
                        _servicePill.SetState("УДАЛЕНА", PillKind.Success);
                        _removeServiceButton.Text = "Служба WinDivert удалена";
                    }
                    else
                    {
                        _servicePill.SetState("НЕ УСТАНОВЛЕНА", PillKind.Neutral);
                        _removeServiceButton.Text = "Служба WinDivert не установлена";
                    }
                }
                else
                {
                    _servicePill.SetState("ОШИБКА", PillKind.Danger);
                }
                SetBusy(false);
            }
            catch (Exception ex)
            {
                _lastResultMessage = "Не удалось удалить службу WinDivert: " + ex.Message;
                _log.Write("maintenance", "Service removal exception: " + ex);
                _serviceStatus.Text = _lastResultMessage;
                _serviceStatus.ForeColor = Theme.Danger;
                _resultLabel.Text = _lastResultMessage;
                _resultLabel.ForeColor = Theme.Danger;
                SetBusy(false);
            }
        }

        private void OnRemoveProgramClick(object sender, EventArgs e)
        {
            if (_busy) return;
            string appDir;
            try { appDir = Path.GetFullPath(AppPaths.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { appDir = AppPaths.BaseDirectory; }
            string dataDir = Path.GetFullPath(AppPaths.DataDirectory);
            string dataText = _removeDataCheck.Checked
                ? "Также будут удалены настройки, журналы, кеш обновлений и резервные копии:\r\n" + dataDir
                : "Настройки, журналы и резервные копии будут сохранены:\r\n" + dataDir;
            string confirm =
                "Удалить программу Zapret2 Auto?\r\n\r\nПапка программы:\r\n" + appDir + "\r\n\r\n" + dataText +
                "\r\n\r\nСлужба WinDivert будет остановлена и удалена (если установлена). Обход DPI будет отключён. Действие нельзя отменить.";
            DialogResult answer = MessageBox.Show(this, confirm, "Удаление Zapret2 Auto", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            SetBusy(true);
            _resultLabel.Text = "Подготовка к удалению…";
            _resultLabel.ForeColor = Theme.Accent;
            try
            {
                if (_engine.IsRunning)
                {
                    _engine.Stop();
                    _log.Write("maintenance", "Engine stopped before program uninstall.");
                }
                string error;
                bool ok = MaintenanceService.TryScheduleUninstall(_removeDataCheck.Checked, out error);
                if (!ok)
                {
                    _lastResultMessage = error;
                    _log.Write("maintenance", "Uninstall scheduling failed: " + error);
                    _resultLabel.Text = error;
                    _resultLabel.ForeColor = Theme.Danger;
                    SetBusy(false);
                    MessageBox.Show(this, error, "Удаление Zapret2 Auto", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                _log.Write("maintenance", "Uninstall scheduled. removeData=" + _removeDataCheck.Checked + "; appDir=" + appDir);
                _lastResultMessage = "Удаление запущено. Программа закроется и будет удалена.";
                _resultLabel.Text = _lastResultMessage;
                _resultLabel.ForeColor = Theme.TextSecondary;
                _uninstallScheduled = true;
                _busy = false;
                Close();
            }
            catch (Exception ex)
            {
                _lastResultMessage = "Не удалось запустить удаление: " + ex.Message;
                _log.Write("maintenance", "Uninstall exception: " + ex);
                _resultLabel.Text = _lastResultMessage;
                _resultLabel.ForeColor = Theme.Danger;
                SetBusy(false);
                MessageBox.Show(this, _lastResultMessage, "Удаление Zapret2 Auto", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
