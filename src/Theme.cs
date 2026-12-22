using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal static class Theme
    {
        public static readonly Color BgTop = Color.FromArgb(9, 13, 23);
        public static readonly Color BgBottom = Color.FromArgb(12, 18, 32);
        public static readonly Color Surface = Color.FromArgb(17, 25, 42);
        public static readonly Color SurfaceHero = Color.FromArgb(20, 31, 53);
        public static readonly Color SurfaceRaised = Color.FromArgb(25, 37, 62);
        public static readonly Color Border = Color.FromArgb(39, 53, 80);
        public static readonly Color BorderSoft = Color.FromArgb(29, 41, 63);
        public static readonly Color Text = Color.FromArgb(244, 247, 255);
        public static readonly Color TextSecondary = Color.FromArgb(173, 186, 210);
        public static readonly Color TextMuted = Color.FromArgb(120, 135, 161);
        public static readonly Color Accent = Color.FromArgb(110, 140, 255);
        public static readonly Color Accent2 = Color.FromArgb(157, 124, 255);
        public static readonly Color Success = Color.FromArgb(62, 220, 155);
        public static readonly Color Warning = Color.FromArgb(255, 180, 84);
        public static readonly Color Danger = Color.FromArgb(255, 102, 126);
        public static readonly Color LogEngine = Color.FromArgb(125, 146, 180);

        public static Font Font(float size, FontStyle style)
        {
            return new Font("Segoe UI", size, style, GraphicsUnit.Point);
        }

        public static Font Mono(float size)
        {
            return new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        public static Color Mix(Color from, Color to, float amount)
        {
            if (amount < 0f) amount = 0f;
            if (amount > 1f) amount = 1f;
            return Color.FromArgb(
                (int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        public static Color Alpha(Color c, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }

        public static GraphicsPath RoundedPath(RectangleF r, float radius)
        {
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            GraphicsPath p = new GraphicsPath();
            if (d <= 0.1f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180f, 90f);
            p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            p.CloseFigure();
            return p;
        }

        public static void FillRounded(Graphics g, RectangleF r, float radius, Color color)
        {
            using (GraphicsPath p = RoundedPath(r, radius))
            using (SolidBrush b = new SolidBrush(color))
            {
                g.FillPath(b, p);
            }
        }

        public static void StrokeRounded(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            using (GraphicsPath p = RoundedPath(r, radius))
            using (Pen pen = new Pen(color, width))
            {
                pen.Alignment = PenAlignment.Inset;
                g.DrawPath(pen, p);
            }
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, RectangleF rect,
            StringAlignment align, StringAlignment lineAlign)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(color))
            {
                sf.Alignment = align;
                sf.LineAlignment = lineAlign;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.LineLimit;
                g.DrawString(text, font, b, rect, sf);
            }
        }

        /// <summary>Rounded square with a white lightning bolt. Used for the brand mark.</summary>
        public static void DrawBoltMark(Graphics g, RectangleF rect, float radius)
        {
            using (GraphicsPath p = RoundedPath(rect, radius))
            using (LinearGradientBrush bg = new LinearGradientBrush(rect,
                Color.FromArgb(104, 140, 255), Color.FromArgb(150, 107, 255), 45f))
            {
                g.FillPath(bg, p);
            }
            // Soft top highlight
            using (GraphicsPath hl = RoundedPath(new RectangleF(rect.X + 1f, rect.Y + 1f, rect.Width - 2f, rect.Height * 0.48f), radius * 0.8f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
            {
                g.FillPath(b, hl);
            }
            float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
            PointF[] bolt = new PointF[]
            {
                new PointF(x + w * 0.57f, y + h * 0.15f),
                new PointF(x + w * 0.25f, y + h * 0.55f),
                new PointF(x + w * 0.48f, y + h * 0.55f),
                new PointF(x + w * 0.40f, y + h * 0.85f),
                new PointF(x + w * 0.76f, y + h * 0.43f),
                new PointF(x + w * 0.53f, y + h * 0.43f)
            };
            using (SolidBrush b = new SolidBrush(Color.White))
            {
                g.FillPolygon(b, bolt);
            }
        }
    }
}
