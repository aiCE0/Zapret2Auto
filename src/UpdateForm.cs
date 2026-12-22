using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal sealed class UpdateForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private enum NextAction { Check, Install }

        private readonly EngineService _engine;
        private readonly EngineUpdateService _service;
        private readonly SessionLog _log;
        private bool _busy;
        private bool _closeAfterOperation;
        private bool _updateInstalled;
        private CancellationTokenSource _cts;
        private EngineUpdateInfo _info;
        private NextAction _nextAction = NextAction.Check;
        private string _actionLabel = "Проверить обновления";
        private ButtonGlyph _actionGlyph = ButtonGlyph.Refresh;
        private ButtonStyle _actionStyle = ButtonStyle.Primary;
        private string _releaseUrl;
        private string _lastProgressStage;

        private StatusPill _pill;
        private Label _headline;
        private Label _description;
        private Label _installedLabel;
        private Label _installedMeta;
        private Label _latestLabel;
        private Label _latestMeta;
        private Label _notesTitle;
        private Label _footer;
        private RichTextBox _notes;
        private GradientButton _primaryButton;
        private ProgressLine _progress;
        private Label _progressText;
        private LinkLabel _releaseLink;

        public bool EngineWasUpdated { get { return _updateInstalled; } }

        public UpdateForm(EngineService engine, EngineUpdateService service, SessionLog log)
        {
            _engine = engine;
            _service = service;
            _log = log;
            _service.Log += OnServiceLog;
            BuildWindow();
            BuildUi();
            _installedLabel.Text = VersionUtil.Display(_engine.InstalledVersion);
            Shown += OnShown;
            FormClosing += OnFormClosing;
            FormClosed += OnFormClosed;
            KeyPreview = true;
        }

        private void OnServiceLog(string text)
        {
            if (_log != null) _log.Write("update", text);
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            _service.Log -= OnServiceLog;
        }

        private void BuildWindow()
        {
            Text = "Обновления zapret2";
            ClientSize = new Size(760, 590);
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
            Controls.Add(MakeLabel("Обновления zapret2", 24, 12, 560, 36, 19.5f, FontStyle.Bold, Theme.Text, Theme.BgTop, ContentAlignment.MiddleLeft));
            Controls.Add(MakeLabel("Официальные стабильные релизы bol-van/zapret2 на GitHub", 26, 47, 600, 20, 8.75f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleLeft));
            Controls.Add(MakeLabel("Zapret2 Auto " + AppInfo.AppVersion, 548, 24, 188, 20, 8.25f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleRight));

            CardPanel installed = Card(24, 78, 349, 96, 18, Theme.Surface);
            installed.Controls.Add(MakeLabel("УСТАНОВЛЕНО", 16, 10, 310, 18, 8.25f, FontStyle.Bold, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft));
            _installedLabel = MakeLabel("v—", 16, 26, 310, 33, 16.5f, FontStyle.Bold, Theme.Text, Theme.Surface, ContentAlignment.MiddleLeft);
            installed.Controls.Add(_installedLabel);
            _installedMeta = MakeLabel("движок zapret2 · winws2", 16, 62, 310, 20, 8.25f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft);
            installed.Controls.Add(_installedMeta);
            Controls.Add(installed);

            CardPanel latest = Card(387, 78, 349, 96, 18, Theme.Surface);
            latest.Controls.Add(MakeLabel("ПОСЛЕДНИЙ СТАБИЛЬНЫЙ РЕЛИЗ", 16, 10, 310, 18, 8.25f, FontStyle.Bold, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft));
            _latestLabel = MakeLabel("—", 16, 26, 310, 33, 16.5f, FontStyle.Bold, Theme.Text, Theme.Surface, ContentAlignment.MiddleLeft);
            latest.Controls.Add(_latestLabel);
            _latestMeta = MakeLabel("проверяю GitHub…", 16, 62, 310, 20, 8.25f, FontStyle.Regular, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft);
            latest.Controls.Add(_latestMeta);
            Controls.Add(latest);

            _pill = new StatusPill();
            _pill.BackColor = Theme.BgTop;
            _pill.Location = new Point(24, 188);
            Controls.Add(_pill);

            _headline = MakeLabel("Проверяю обновления…", 24, 222, 712, 38, 18.5f, FontStyle.Bold, Theme.Text, Theme.BgTop, ContentAlignment.MiddleLeft);
            Controls.Add(_headline);
            _description = MakeLabel("", 26, 260, 708, 44, 9.35f, FontStyle.Regular, Theme.TextSecondary, Theme.BgTop, ContentAlignment.TopLeft);
            Controls.Add(_description);

            _progress = new ProgressLine();
            _progress.Location = new Point(26, 305);
            _progress.Size = new Size(708, 7);
            _progress.BackColor = Theme.BgTop;
            _progress.Visible = false;
            Controls.Add(_progress);
            _progressText = MakeLabel("", 26, 316, 708, 20, 8.45f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleLeft);
            Controls.Add(_progressText);

            CardPanel notesCard = Card(24, 344, 712, 134, 18, Theme.Surface);
            _notesTitle = MakeLabel("ЧТО НОВОГО", 18, 9, 676, 20, 8.25f, FontStyle.Bold, Theme.TextMuted, Theme.Surface, ContentAlignment.MiddleLeft);
            notesCard.Controls.Add(_notesTitle);
            _notes = new RichTextBox();
            _notes.Location = new Point(12, 32);
            _notes.Size = new Size(688, 90);
            _notes.BorderStyle = BorderStyle.None;
            _notes.BackColor = Theme.Surface;
            _notes.ForeColor = Theme.TextSecondary;
            _notes.Font = Theme.Font(9.0f, FontStyle.Regular);
            _notes.ReadOnly = true;
            _notes.DetectUrls = false;
            _notes.ScrollBars = RichTextBoxScrollBars.Vertical;
            _notes.WordWrap = true;
            _notes.TabStop = true;
            _notes.Text = "Нажмите «Проверить обновления», чтобы запросить последний релиз.";
            notesCard.Controls.Add(_notes);
            Controls.Add(notesCard);

            _primaryButton = new GradientButton();
            _primaryButton.Location = new Point(24, 492);
            _primaryButton.Size = new Size(484, 56);
            _primaryButton.BackColor = Theme.BgTop;
            _primaryButton.Text = _actionLabel;
            _primaryButton.Click += OnPrimaryClick;
            Controls.Add(_primaryButton);

            _releaseLink = new LinkLabel();
            _releaseLink.Text = "Открыть страницу релиза";
            _releaseLink.Location = new Point(520, 504);
            _releaseLink.Size = new Size(216, 28);
            _releaseLink.Font = Theme.Font(9.25f, FontStyle.Regular);
            _releaseLink.BackColor = Theme.BgTop;
            _releaseLink.LinkColor = Theme.Accent;
            _releaseLink.ActiveLinkColor = Color.FromArgb(180, 198, 255);
            _releaseLink.VisitedLinkColor = Theme.Accent;
            _releaseLink.DisabledLinkColor = Theme.TextMuted;
            _releaseLink.LinkBehavior = LinkBehavior.HoverUnderline;
            _releaseLink.LinkArea = new LinkArea(0, _releaseLink.Text.Length);
            _releaseLink.UseMnemonic = false;
            _releaseLink.TextAlign = ContentAlignment.MiddleRight;
            _releaseLink.Visible = false;
            _releaseLink.TabStop = true;
            _releaseLink.Click += OnReleaseLinkClick;
            Controls.Add(_releaseLink);

            _footer = MakeLabel("Проверка идёт через официальный GitHub API bol-van/zapret2.", 26, 554, 710, 24, 8.35f, FontStyle.Regular, Theme.TextMuted, Theme.BgTop, ContentAlignment.MiddleLeft);
            Controls.Add(_footer);
        }

        private async void OnShown(object sender, EventArgs e)
        {
            await CheckAsync();
        }

        private void OnReleaseLinkClick(object sender, EventArgs e)
        {
            if (String.IsNullOrEmpty(_releaseUrl)) return;
            if (!_releaseUrl.StartsWith("https://github.com/bol-van/zapret2/releases/tag/", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _releaseUrl;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                _log.Write("update", "Open release page failed: " + ex.Message);
            }
        }

        private void BeginOperation()
        {
            _busy = true;
            if (_cts != null) { try { _cts.Dispose(); } catch { } }
            _cts = new CancellationTokenSource();
            _primaryButton.Enabled = false;
            _releaseLink.Enabled = false;
        }

        private void FinishOperation()
        {
            _busy = false;
            if (_cts != null) { try { _cts.Dispose(); } catch { } _cts = null; }
            if (IsDisposed) return;
            if (_closeAfterOperation)
            {
                _closeAfterOperation = false;
                try { BeginInvoke(new Action(Close)); } catch { }
                return;
            }
            ApplyActionButton();
            if (_releaseLink.Visible) _releaseLink.Enabled = true;
        }

        private void SetAction(string label, ButtonGlyph glyph, ButtonStyle style)
        {
            _actionLabel = label;
            _actionGlyph = glyph;
            _actionStyle = style;
            if (!_busy) ApplyActionButton();
        }

        private void ApplyActionButton()
        {
            _primaryButton.Text = _actionLabel;
            _primaryButton.SetGlyph(_actionGlyph);
            _primaryButton.SetStyle(_actionStyle);
            _primaryButton.Enabled = !_busy;
        }

        private void SetBusyButton(string text, ButtonGlyph glyph)
        {
            _primaryButton.Text = text;
            _primaryButton.SetGlyph(glyph);
            _primaryButton.SetStyle(ButtonStyle.Primary);
            _primaryButton.Enabled = false;
        }

        private void SetReleaseLink(string url)
        {
            if (!String.IsNullOrEmpty(url) &&
                url.StartsWith("https://github.com/bol-van/zapret2/releases/tag/", StringComparison.OrdinalIgnoreCase))
            {
                _releaseUrl = url;
                _releaseLink.Visible = true;
                _releaseLink.Enabled = !_busy;
            }
            else
            {
                _releaseUrl = null;
                _releaseLink.Visible = false;
            }
        }

        private void OnPrimaryClick(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_nextAction == NextAction.Install && _info != null && _info.IsNewer) { InstallCurrentUpdate(); return; }
            CheckAndShow();
        }

        private async void CheckAndShow()
        {
            await CheckAsync();
        }

        private async void InstallCurrentUpdate()
        {
            await InstallAsync();
        }

        private async Task CheckAsync()
        {
            if (_busy) return;
            BeginOperation();
            _nextAction = NextAction.Check;
            _info = null;
            _releaseUrl = null;
            _releaseLink.Visible = false;
            _installedLabel.Text = VersionUtil.Display(_engine.InstalledVersion);
            _installedMeta.Text = "движок zapret2 · winws2";
            _latestLabel.Text = "—";
            _latestMeta.Text = "проверяю GitHub…";
            _pill.SetState("ПРОВЕРЯЮ ОБНОВЛЕНИЯ", PillKind.Accent);
            _headline.Text = "Проверяю обновления…";
            _description.Text = "Запрашиваю у GitHub сведения о последнем стабильном релизе zapret2. Это безопасная операция: файлы движка не изменяются.";
            _notesTitle.Text = "ЧТО НОВОГО";
            _notes.Text = "Проверка занимает несколько секунд…";
            _progress.Visible = false;
            _progressText.Text = "";
            _footer.Text = "Проверка идёт через официальный GitHub API bol-van/zapret2.";
            SetBusyButton("Проверяю обновления…", ButtonGlyph.Refresh);
            _log.Write("update", "Checking for updates; installed=" + _engine.InstalledVersion);
            try
            {
                CancellationToken ct = _cts.Token;
                EngineUpdateInfo info = await _service.CheckForUpdatesAsync(ct);
                if (IsDisposed) return;
                _info = info;
                _latestLabel.Text = VersionUtil.Display(info.LatestVersion);
                _latestMeta.Text = info.PublishedAtUtc.HasValue
                    ? "опубликован " + info.PublishedAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                    : "стабильный релиз";
                SetReleaseLink(info.ReleaseUrl);
                ApplyCheckResult(info);
            }
            catch (OperationCanceledException)
            {
                if (!_closeAfterOperation && !IsDisposed)
                {
                    _latestLabel.Text = "—";
                    _latestMeta.Text = "проверка отменена";
                    ShowCheckError("Проверка отменена.");
                }
            }
            catch (Exception ex)
            {
                _log.Write("update", "Check error: " + ex);
                if (!_closeAfterOperation && !IsDisposed)
                {
                    _latestLabel.Text = "—";
                    _latestMeta.Text = "нет данных";
                    ShowCheckError(ex.Message);
                }
            }
            finally
            {
                FinishOperation();
            }
        }

        private void ApplyCheckResult(EngineUpdateInfo info)
        {
            _nextAction = info.IsNewer ? NextAction.Install : NextAction.Check;
            _footer.Text = "Проверка идёт через официальный GitHub API bol-van/zapret2; файлы движка до установки не меняются.";
            if (info.IsNewer)
            {
                _pill.SetState("ДОСТУПНО ОБНОВЛЕНИЕ", PillKind.Warning);
                _headline.Text = "Доступно обновление zapret2 " + VersionUtil.Display(info.LatestVersion);
                _description.Text = "Установлена версия " + VersionUtil.Display(info.InstalledVersion) + ". Новая версия " +
                    VersionUtil.Display(info.LatestVersion) + " опубликована на GitHub. Программа скачает официальный архив, проверит SHA-256, совместимость всех 20 стратегий и запуск winws2.";
                _notesTitle.Text = "ЧТО НОВОГО В " + VersionUtil.Display(info.LatestVersion).ToUpperInvariant();
                _notes.Text = String.IsNullOrWhiteSpace(info.ReleaseNotes) ? "Описание изменений не опубликовано." : info.ReleaseNotes.Trim();
                SetAction("Установить " + VersionUtil.Display(info.LatestVersion), ButtonGlyph.Bolt, ButtonStyle.Primary);
                _footer.Text = "Перед установкой обход DPI будет остановлен. Старый движок сохранится для автоматического отката.";
                _progress.Visible = false;
                _progressText.Text = "";
            }
            else
            {
                _pill.SetState(info.LatestVsInstalled < 0 ? "УСТАНОВЛЕНА БОЛЕЕ НОВАЯ ВЕРСИЯ" : "АКТУАЛЬНАЯ ВЕРСИЯ",
                    info.LatestVsInstalled < 0 ? PillKind.Neutral : PillKind.Success);
                _headline.Text = info.LatestVsInstalled < 0
                    ? "Установлена версия новее стабильной"
                    : "Установлена последняя версия zapret2";
                _description.Text = info.LatestVsInstalled < 0
                    ? "Установлена версия " + VersionUtil.Display(info.InstalledVersion) + ", последний стабильный релиз на GitHub — " +
                      VersionUtil.Display(info.LatestVersion) + ". Обновление не требуется."
                    : "Установлена версия " + VersionUtil.Display(info.InstalledVersion) + ", она совпадает с последним стабильным релизом " +
                      VersionUtil.Display(info.LatestVersion) + ". Обновление не требуется.";
                _notesTitle.Text = "ПОСЛЕДНИЙ РЕЛИЗ " + VersionUtil.Display(info.LatestVersion).ToUpperInvariant();
                _notes.Text = String.IsNullOrWhiteSpace(info.ReleaseNotes)
                    ? "Описание последнего релиза не опубликовано."
                    : info.ReleaseNotes.Trim();
                SetAction("Проверить снова", ButtonGlyph.Refresh, ButtonStyle.Primary);
                _progress.Visible = false;
                _progressText.Text = "";
            }
        }

        private void ShowCheckError(string message)
        {
            _pill.SetState("НЕ УДАЛОСЬ ПРОВЕРИТЬ", PillKind.Danger);
            _headline.Text = "Не удалось проверить обновления";
            _description.Text = "Установленный движок не изменён. Проверьте подключение к интернету и повторите попытку.";
            _notesTitle.Text = "ПОДРОБНОСТИ";
            _notes.Text = (message ?? "Неизвестная ошибка.") + "\r\n\r\nЕсли GitHub недоступен напрямую, включите системный прокси Windows или повторите позже.";
            _releaseLink.Visible = false;
            _nextAction = NextAction.Check;
            SetAction("Повторить проверку", ButtonGlyph.Refresh, ButtonStyle.Primary);
            _progress.Visible = false;
            _progressText.Text = "";
        }

        private void OnUpdateProgress(UpdateProgress p)
        {
            if (p == null || IsDisposed) return;
            _progress.Visible = true;
            _progress.Value = Math.Max(0f, Math.Min(1f, p.Percent / 100f));
            _progressText.Text = p.Message ?? "";
            if (!String.Equals(_lastProgressStage, p.Stage, StringComparison.Ordinal))
            {
                _lastProgressStage = p.Stage;
                _notes.Text = p.Message ?? "";
            }
            else if (p.Stage != "download" && p.Stage != "extract" && p.Stage != "validate")
            {
                _notes.Text = p.Message ?? "";
            }
            else if (p.Stage == "extract" || p.Stage == "validate")
            {
                _notes.Text = p.Message ?? "";
            }
        }

        private async Task InstallAsync()
        {
            if (_busy || _info == null || !_info.IsNewer) return;
            BeginOperation();
            _log.Write("update", "Install requested; from=" + _info.InstalledVersion + " to=" + _info.LatestVersion);
            _nextAction = NextAction.Install;
            _releaseLink.Visible = false;
            _releaseLink.Enabled = false;
            _progress.Visible = true;
            _progress.Value = 0f;
            _progressText.Text = "Подготовка…";
            _lastProgressStage = null;
            _notesTitle.Text = "ХОД УСТАНОВКИ";
            _notes.Text = "Подготовка…";
            _pill.SetState("УСТАНОВКА ОБНОВЛЕНИЯ", PillKind.Accent);
            _headline.Text = "Устанавливаю zapret2 " + VersionUtil.Display(_info.LatestVersion);
            _description.Text = "Скачиваю официальный архив, проверяю SHA-256 каждого файла и совместимость 20 стратегий. После проверки новый движок будет установлен с резервной копией и откатом при ошибке.";
            _footer.Text = "Не закрывайте окно во время установки. Если закрыть его, загрузка отменится, а текущий движок останется без изменений.";
            SetBusyButton("Устанавливаю…", ButtonGlyph.Bolt);

            Progress<UpdateProgress> progress = new Progress<UpdateProgress>(OnUpdateProgress);
            try
            {
                if (_engine.IsRunning)
                {
                    _engine.Stop();
                    _log.Write("update", "Engine stopped before update install.");
                }
                CancellationToken ct = _cts.Token;
                EngineInstallResult res = await _service.InstallAsync(_info, progress, ct);
                if (IsDisposed) return;
                _updateInstalled = true;
                _progress.Visible = false;
                _progressText.Text = "";
                _installedLabel.Text = VersionUtil.Display(res.InstalledVersion);
                _installedMeta.Text = "обновлён " + DateTime.Now.ToString("HH:mm");
                _latestLabel.Text = VersionUtil.Display(res.InstalledVersion);
                _latestMeta.Text = "установлен сейчас";
                _pill.SetState("ОБНОВЛЕНИЕ УСТАНОВЛЕНО", PillKind.Success);
                _headline.Text = "zapret2 " + VersionUtil.Display(res.InstalledVersion) + " установлен";
                _description.Text = "Новый движок проверен: архив и каждый файл сверены по SHA-256, все 20 стратегий совместимы, реальный запуск winws2 с WinDivert подтверждён. Обход DPI сейчас выключен.";
                _notesTitle.Text = "РЕЗЕРВНАЯ КОПИЯ";
                _notes.Text = "Предыдущая версия сохранена:\r\n" + res.BackupDirectory +
                    "\r\n\r\nПри ошибке установки программа автоматически возвращает эту копию. Хранятся до трёх последних резервных копий.";
                SetReleaseLink(_info.ReleaseUrl);
                _footer.Text = "Обход DPI остановлен. Закройте окно — главный экран заново проверит доступ к сайтам.";
                _nextAction = NextAction.Check;
                SetAction("Проверить снова", ButtonGlyph.Refresh, ButtonStyle.Primary);
                _log.Write("update", "Update installed: " + res.InstalledVersion + "; backup=" + res.BackupDirectory);
            }
            catch (OperationCanceledException)
            {
                _log.Write("update", "Update canceled by user/close.");
                if (!_closeAfterOperation && !IsDisposed)
                {
                    _installedLabel.Text = VersionUtil.Display(_engine.InstalledVersion);
                    _installedMeta.Text = "текущий движок";
                    _latestLabel.Text = VersionUtil.Display(_info.LatestVersion);
                    _latestMeta.Text = "доступно обновление";
                    _progress.Visible = false;
                    _progressText.Text = "";
                    ShowInstallError("Установка отменена. Текущий движок не изменён.");
                }
            }
            catch (Exception ex)
            {
                _log.Write("update", "Install error: " + ex);
                if (!_closeAfterOperation && !IsDisposed)
                {
                    _installedLabel.Text = VersionUtil.Display(_engine.InstalledVersion);
                    _installedMeta.Text = "текущий движок";
                    _latestLabel.Text = VersionUtil.Display(_info.LatestVersion);
                    _latestMeta.Text = "доступно обновление";
                    _progress.Visible = false;
                    _progressText.Text = "";
                    ShowInstallError(ex.Message);
                }
            }
            finally
            {
                FinishOperation();
            }
        }

        private void ShowInstallError(string message)
        {
            _pill.SetState("ОШИБКА УСТАНОВКИ", PillKind.Danger);
            _headline.Text = "Не удалось установить обновление";
            _description.Text = "Установленный движок не изменён или восстановлен из резервной копии. Можно повторить попытку или закрыть окно.";
            _notesTitle.Text = "ПОДРОБНОСТИ";
            _notes.Text = (message ?? "Неизвестная ошибка.") + "\r\n\r\nЕсли ошибка повторяется, проверьте журнал обновления в папке логов и подключение к GitHub.";
            _nextAction = (_info != null && _info.IsNewer) ? NextAction.Install : NextAction.Check;
            SetAction(_nextAction == NextAction.Install ? "Повторить установку" : "Повторить проверку", ButtonGlyph.Refresh, ButtonStyle.Primary);
            _footer.Text = "Текущая версия движка остаётся рабочей. После закрытия окна можно продолжить пользоваться программой.";
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                _closeAfterOperation = true;
                try { if (_cts != null) _cts.Cancel(); } catch { }
                if (!IsDisposed) _progressText.Text = "Отмена…";
                return;
            }
        }
    }
}
