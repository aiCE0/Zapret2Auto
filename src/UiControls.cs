using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal enum PillKind
    {
        Neutral,
        Accent,
        Success,
        Warning,
        Danger
    }

    internal enum ButtonStyle
    {
        Primary,
        Danger,
        Secondary
    }

    internal enum ButtonGlyph
    {
        Bolt,
        Stop,
        Refresh,
        PowerOff
    }

    /// <summary>Rounded dark card. Its background is painted in OnPaint, so it uses no transparency.</summary>
    internal class CardPanel : Panel
    {
        public int Radius = 20;
        public Color FillColor = Theme.Surface;
        public Color BorderColor = Theme.Border;
        public bool ShowBorder = true;

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = FillColor;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Intentionally empty: the rounded surface is painted in OnPaint.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.Prepare(e.Graphics);
            RectangleF r = new RectangleF(0, 0, Width, Height);
            Theme.FillRounded(e.Graphics, r, Radius, FillColor);
            if (ShowBorder)
            {
                Theme.StrokeRounded(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Radius, BorderColor, 1f);
            }
            base.OnPaint(e);
        }
    }

    internal sealed class LogoMark : Control
    {
        public LogoMark()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.BgTop;
            Size = new Size(38, 38);
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Theme.Prepare(e.Graphics);
            Theme.DrawBoltMark(e.Graphics, new RectangleF(0, 0, Width, Height), 11f);
        }
    }

    internal sealed class StatusPill : Control
    {
        private string _text = "";
        private Color _color = Theme.TextMuted;
        private readonly Font _font = Theme.Font(8.25f, FontStyle.Bold);

        public StatusPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.SurfaceHero;
            TabStop = false;
            Height = 28;
            Width = 180;
        }

        public void SetState(string text, PillKind kind)
        {
            _text = (text ?? "").ToUpperInvariant();
            switch (kind)
            {
                case PillKind.Accent: _color = Theme.Accent; break;
                case PillKind.Success: _color = Theme.Success; break;
                case PillKind.Warning: _color = Theme.Warning; break;
                case PillKind.Danger: _color = Theme.Danger; break;
                default: _color = Theme.TextMuted; break;
            }
            Size textSize = TextRenderer.MeasureText(_text, _font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            Width = 14 + 7 + 9 + textSize.Width + 14;
            Height = 28;
            AccessibleName = _text;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Theme.Prepare(e.Graphics);
            Color fill = Theme.Mix(BackColor, _color, 0.16f);
            Color border = Theme.Mix(BackColor, _color, 0.34f);
            Theme.FillRounded(e.Graphics, new RectangleF(0, 0, Width, Height), 14f, fill);
            Theme.StrokeRounded(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 14f, border, 1f);
            using (SolidBrush dot = new SolidBrush(_color))
            {
                e.Graphics.FillEllipse(dot, 14f, (Height - 7f) / 2f, 7f, 7f);
            }
            Color textColor = Theme.Mix(_color, Color.White, 0.26f);
            TextRenderer.DrawText(e.Graphics, _text, _font, new Point(30, (Height - _font.Height) / 2), textColor,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class GradientButton : Control
    {
        private ButtonStyle _style = ButtonStyle.Primary;
        private ButtonGlyph _glyph = ButtonGlyph.Bolt;
        private bool _hover;
        private bool _pressed;
        private readonly Font _font = Theme.Font(13.5f, FontStyle.Bold);

        public GradientButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick, false);
            BackColor = Theme.SurfaceHero;
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(400, 62);
            AccessibleRole = AccessibleRole.PushButton;
        }

        public void SetStyle(ButtonStyle style)
        {
            _style = style;
            Invalidate();
        }

        public void SetGlyph(ButtonGlyph glyph)
        {
            _glyph = glyph;
            Invalidate();
        }

        private void GetPalette(out Color from, out Color to)
        {
            if (_style == ButtonStyle.Danger)
            {
                from = Color.FromArgb(213, 72, 98);
                to = Color.FromArgb(229, 92, 115);
                if (_hover) { from = Theme.Mix(from, Color.White, 0.08f); to = Theme.Mix(to, Color.White, 0.08f); }
                if (_pressed) { from = Theme.Mix(from, Color.Black, 0.12f); to = Theme.Mix(to, Color.Black, 0.12f); }
            }
            else if (_style == ButtonStyle.Secondary)
            {
                from = Color.FromArgb(26, 78, 94);
                to = Color.FromArgb(35, 108, 126);
                if (_hover) { from = Color.FromArgb(36, 94, 112); to = Color.FromArgb(47, 128, 148); }
                if (_pressed) { from = Color.FromArgb(20, 66, 80); to = Color.FromArgb(28, 92, 108); }
            }
            else
            {
                from = Color.FromArgb(91, 124, 255);
                to = Color.FromArgb(139, 100, 255);
                if (_hover) { from = Color.FromArgb(108, 140, 255); to = Color.FromArgb(156, 119, 255); }
                if (_pressed) { from = Color.FromArgb(79, 110, 230); to = Color.FromArgb(122, 86, 235); }
            }
            if (!Enabled)
            {
                from = Color.FromArgb(36, 48, 72);
                to = Color.FromArgb(39, 51, 76);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Prepare(g);
            Color from, to;
            GetPalette(out from, out to);
            RectangleF r = new RectangleF(0, 0, Width, Height);
            using (GraphicsPath path = Theme.RoundedPath(r, 16f))
            using (LinearGradientBrush bg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), from, to, 0f))
            {
                g.FillPath(bg, path);
                // soft gloss in the upper half
                using (GraphicsPath gloss = Theme.RoundedPath(new RectangleF(1f, 1f, Width - 2f, Height * 0.48f), 14f))
                using (SolidBrush h = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
                {
                    g.FillPath(h, gloss);
                }
            }
            Theme.StrokeRounded(g, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 16f,
                Enabled ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(20, 255, 255, 255), 1f);

            Color ink = Enabled ? Color.White : Theme.TextMuted;
            Size textSize = TextRenderer.MeasureText(Text, _font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            float groupWidth = 22f + 12f + textSize.Width;
            float x = (Width - groupWidth) / 2f;
            float cy = Height / 2f + (_pressed ? 1f : 0f);
            DrawGlyph(g, new RectangleF(x, cy - 11f, 22f, 22f), ink);
            TextRenderer.DrawText(g, Text, _font, new Point((int)Math.Round(x + 34f), (int)Math.Round(cy - _font.Height / 2f)), ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            if (Focused && Enabled)
            {
                Theme.StrokeRounded(g, new RectangleF(3.5f, 3.5f, Width - 7f, Height - 7f), 12.5f, Color.FromArgb(150, 255, 255, 255), 1.5f);
            }
        }

        private void DrawGlyph(Graphics g, RectangleF r, Color color)
        {
            using (Pen pen = new Pen(color, 2.2f))
            using (SolidBrush brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (_glyph)
                {
                    case ButtonGlyph.Bolt:
                        PointF[] bolt = new PointF[]
                        {
                            new PointF(r.X + r.Width * 0.58f, r.Y + r.Height * 0.04f),
                            new PointF(r.X + r.Width * 0.16f, r.Y + r.Height * 0.55f),
                            new PointF(r.X + r.Width * 0.45f, r.Y + r.Height * 0.55f),
                            new PointF(r.X + r.Width * 0.38f, r.Y + r.Height * 0.97f),
                            new PointF(r.X + r.Width * 0.85f, r.Y + r.Height * 0.42f),
                            new PointF(r.X + r.Width * 0.54f, r.Y + r.Height * 0.42f)
                        };
                        g.FillPolygon(brush, bolt);
                        break;
                    case ButtonGlyph.Stop:
                        Theme.FillRounded(g, new RectangleF(r.X + 5f, r.Y + 5f, r.Width - 10f, r.Height - 10f), 2.5f, color);
                        break;
                    case ButtonGlyph.Refresh:
                        RectangleF arcRect = new RectangleF(r.X + 3f, r.Y + 3f, r.Width - 6f, r.Height - 6f);
                        g.DrawArc(pen, arcRect, -55f, 280f);
                        PointF tip = new PointF(r.X + r.Width - 4.5f, r.Y + r.Height * 0.40f);
                        PointF[] arrow = new PointF[]
                        {
                            new PointF(tip.X + 3.5f, tip.Y - 5f),
                            new PointF(tip.X - 5.5f, tip.Y - 0.5f),
                            new PointF(tip.X + 2.5f, tip.Y + 4.5f)
                        };
                        g.FillPolygon(brush, arrow);
                        break;
                    case ButtonGlyph.PowerOff:
                        g.DrawArc(pen, new RectangleF(r.X + 2.5f, r.Y + 3.5f, r.Width - 5f, r.Height - 5f), -55f, 290f);
                        g.DrawLine(pen, r.X + r.Width / 2f, r.Y + 1f, r.X + r.Width / 2f, r.Y + r.Height * 0.52f);
                        break;
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled) { _pressed = true; Focus(); Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool fire = _pressed && Enabled && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location);
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
            if (fire) OnClick(EventArgs.Empty);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _pressed = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            _hover = false; _pressed = false;
            Invalidate();
            base.OnEnabledChanged(e);
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class ProgressLine : Control
    {
        private float _value;

        public float Value
        {
            get { return _value; }
            set
            {
                float v = value;
                if (v < 0f) v = 0f;
                if (v > 1f) v = 1f;
                if (Math.Abs(v - _value) > 0.0001f) { _value = v; Invalidate(); }
            }
        }

        public ProgressLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.SurfaceHero;
            Height = 6;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Prepare(g);
            RectangleF track = new RectangleF(0, 0, Width, Height);
            Theme.FillRounded(g, track, Height / 2f, Color.FromArgb(35, 48, 74));
            float w = Width * _value;
            if (w > 0.1f)
            {
                if (w < Height) w = Height;
                using (GraphicsPath clip = Theme.RoundedPath(track, Height / 2f))
                {
                    GraphicsState st = g.Save();
                    g.SetClip(clip);
                    using (LinearGradientBrush bg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.Accent, Theme.Accent2, 0f))
                    {
                        g.FillRectangle(bg, 0, 0, w, Height);
                    }
                    g.Restore(st);
                }
            }
        }
    }

    internal sealed class TargetRowControl : Control
    {
        private readonly TargetDef _target;
        private TargetStatus _status = TargetStatus.Unknown;
        private TargetResult _result;
        private readonly Font _nameFont = Theme.Font(9.75f, FontStyle.Bold);
        private readonly Font _detailFont = Theme.Font(8.25f, FontStyle.Regular);
        private readonly Font _badgeFont = Theme.Font(8.25f, FontStyle.Bold);
        private readonly Font _statusFont = Theme.Font(8.4f, FontStyle.Bold);

        public TargetDef Target { get { return _target; } }

        public TargetRowControl(TargetDef target)
        {
            _target = target;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Height = 45;
            TabStop = false;
            AccessibleName = target.Name + ": не проверялся";
        }

        public void SetUnknown() { _status = TargetStatus.Unknown; _result = null; AccessibleName = _target.Name + ": не проверялся"; Invalidate(); }

        public void SetChecking() { _status = TargetStatus.Checking; _result = null; AccessibleName = _target.Name + ": проверяется"; Invalidate(); }

        public void SetResult(TargetResult result)
        {
            _result = result;
            _status = result != null && result.Ok ? TargetStatus.Ok : TargetStatus.Fail;
            string w = _status == TargetStatus.Ok ? "доступен" : "не открывается";
            AccessibleName = _target.Name + ": " + w + (result != null && !String.IsNullOrEmpty(result.Detail) ? ", " + result.Detail : "");
            Invalidate();
        }

        private static string FormatMs(int ms)
        {
            if (ms < 1000) return ms.ToString() + " мс";
            return (ms / 1000.0).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) + " с";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Prepare(g);

            using (Pen line = new Pen(Theme.BorderSoft, 1f))
            {
                g.DrawLine(line, 4f, Height - 0.5f, Width - 4f, Height - 0.5f);
            }

            RectangleF badge = new RectangleF(6f, (Height - 30f) / 2f, 30f, 30f);
            Color badgeBg = Theme.Mix(Theme.Surface, _target.BadgeColor, 0.18f);
            Color badgeInk = Theme.Mix(_target.BadgeColor, Color.White, 0.24f);
            Theme.FillRounded(g, badge, 9f, badgeBg);
            TextRenderer.DrawText(g, _target.Badge, _badgeFont,
                Rectangle.Round(badge), badgeInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, _target.Name, _nameFont, new Point(48, 4), Theme.Text,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            string detail;
            Color detailColor = Theme.TextMuted;
            string statusText;
            Color statusColor;
            switch (_status)
            {
                case TargetStatus.Checking:
                    detail = "проверяю соединение…";
                    detailColor = Theme.Accent;
                    statusText = "Проверяю";
                    statusColor = Theme.Accent;
                    break;
                case TargetStatus.Ok:
                    int ms = _result != null ? _result.LatencyMs : 0;
                    detail = FormatMs(ms) + (_result != null && !String.IsNullOrEmpty(_result.Detail) ? " · " + _result.Detail : "");
                    statusText = "Доступен";
                    statusColor = Theme.Success;
                    break;
                case TargetStatus.Fail:
                    detail = _result != null && !String.IsNullOrEmpty(_result.Detail) ? _result.Detail : "сервис не ответил";
                    detailColor = Theme.Mix(Theme.Danger, Theme.TextSecondary, 0.35f);
                    statusText = "Не открывается";
                    statusColor = Theme.Danger;
                    break;
                default:
                    detail = "ещё не проверялся";
                    statusText = "—";
                    statusColor = Theme.TextMuted;
                    break;
            }
            TextRenderer.DrawText(g, detail, _detailFont, new Rectangle(48, 21, Width - 166, 19), detailColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            Size st = TextRenderer.MeasureText(statusText, _statusFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int tx = Width - 8 - st.Width;
            TextRenderer.DrawText(g, statusText, _statusFont, new Point(tx, (Height - _statusFont.Height) / 2), statusColor,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            if (_status == TargetStatus.Ok || _status == TargetStatus.Fail || _status == TargetStatus.Checking)
            {
                using (SolidBrush dot = new SolidBrush(statusColor))
                {
                    g.FillEllipse(dot, tx - 12f, (Height - 6f) / 2f, 6f, 6f);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _nameFont.Dispose(); _detailFont.Dispose(); _badgeFont.Dispose(); _statusFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class DarkCheckBox : Control
    {
        private bool _checked;
        private bool _hover;
        private Font _textFont = Theme.Font(9.25f, FontStyle.Regular);

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                bool v = value;
                if (_checked == v) return;
                _checked = v;
                Invalidate();
                try { AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); } catch { }
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public DarkCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            BackColor = Theme.Surface;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = 28;
            AccessibleRole = AccessibleRole.CheckButton;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            AccessibleName = Text;
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new DarkCheckBoxAccessibleObject(this);
        }

        private sealed class DarkCheckBoxAccessibleObject : ControlAccessibleObject
        {
            private readonly DarkCheckBox _owner;

            public DarkCheckBoxAccessibleObject(DarkCheckBox owner) : base(owner)
            {
                _owner = owner;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.CheckButton; }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates s = base.State;
                    if (_owner.Checked) s |= AccessibleStates.Checked;
                    return s;
                }
            }

            public override string DefaultAction
            {
                get { return _owner.Checked ? "Снять отметку" : "Поставить отметку"; }
            }

            public override void DoDefaultAction()
            {
                if (_owner.Enabled) _owner.Toggle();
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            if (_textFont != null) _textFont.Dispose();
            _textFont = new Font(Font, FontStyle.Regular);
            Invalidate();
            base.OnFontChanged(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (Enabled && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) Toggle();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && e.KeyCode == Keys.Space) { e.Handled = true; Toggle(); }
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private void Toggle()
        {
            Checked = !Checked;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Prepare(g);
            float boxSize = 18f;
            float by = (Height - boxSize) / 2f;
            RectangleF box = new RectangleF(2f, by, boxSize, boxSize);
            if (_checked)
            {
                Color fill = Enabled ? Theme.Accent : Theme.Mix(Theme.Surface, Theme.Accent, 0.30f);
                Theme.FillRounded(g, box, 5f, fill);
                using (Pen pen = new Pen(Enabled ? Color.White : Theme.TextMuted, 2.2f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[]
                    {
                        new PointF(box.X + 4.2f, box.Y + 9.1f),
                        new PointF(box.X + 7.7f, box.Y + 12.5f),
                        new PointF(box.X + 13.8f, box.Y + 5.7f)
                    });
                }
            }
            else
            {
                Theme.FillRounded(g, box, 5f, Color.FromArgb(19, 29, 47));
                Theme.StrokeRounded(g, box, 5f, _hover && Enabled ? Theme.Accent : Theme.Border, 1.3f);
            }
            Color ink = Enabled ? Theme.Text : Theme.TextMuted;
            Rectangle textRect = new Rectangle(28, 0, Math.Max(0, Width - 28), Height);
            TextRenderer.DrawText(g, Text, _textFont, textRect, ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (Focused && Enabled)
            {
                Theme.StrokeRounded(g, new RectangleF(box.X - 2f, box.Y - 2f, box.Width + 4f, box.Height + 4f), 7f,
                    Color.FromArgb(120, Theme.Accent), 1f);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _textFont != null) _textFont.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.SurfaceRaised; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Theme.Mix(Theme.SurfaceRaised, Theme.Accent, 0.38f); } }
        public override Color MenuItemSelected { get { return Theme.Mix(Theme.SurfaceRaised, Theme.Accent, 0.16f); } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Mix(Theme.SurfaceRaised, Theme.Accent, 0.16f); } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Mix(Theme.SurfaceRaised, Theme.Accent, 0.16f); } }
        public override Color ImageMarginGradientBegin { get { return Theme.SurfaceRaised; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.SurfaceRaised; } }
        public override Color ImageMarginGradientEnd { get { return Theme.SurfaceRaised; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.SurfaceRaised; } }
    }
}
