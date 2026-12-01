using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MichrevoFan
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(19, 21, 26);
        public static readonly Color Card = Color.FromArgb(30, 33, 40);
        public static readonly Color Border = Color.FromArgb(46, 50, 59);
        public static readonly Color Well = Color.FromArgb(23, 25, 31);
        public static readonly Color Hover = Color.FromArgb(43, 47, 56);
        public static readonly Color Text = Color.FromArgb(230, 232, 236);
        public static readonly Color Muted = Color.FromArgb(145, 152, 161);
        public static readonly Color Faint = Color.FromArgb(100, 107, 117);
        public static readonly Color Grid = Color.FromArgb(41, 45, 53);
        public static readonly Color Accent = Color.FromArgb(47, 129, 247);
        public static readonly Color AccentHover = Color.FromArgb(78, 150, 250);
        public static readonly Color Good = Color.FromArgb(63, 185, 80);
        public static readonly Color Warm = Color.FromArgb(222, 158, 45);
        public static readonly Color Hot = Color.FromArgb(248, 81, 73);
        public static readonly Color Rpm = Color.FromArgb(88, 166, 255);
        public static readonly Color DutyLine = Color.FromArgb(171, 125, 248);
        public static readonly Color TempLine = Color.FromArgb(240, 136, 62);

        static float scale;

        // Layout factor that matches how fonts are rendered in this process: the system DPI when the
        // process is DPI-aware (manifest), 96 otherwise. Control.DeviceDpi stays 96 unless WinForms'
        // per-monitor mode is enabled, so it must not be used for layout here.
        public static float Scale
        {
            get
            {
                if (scale <= 0)
                    using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                return scale;
            }
        }

        public static Color ForTemp(int t)
        {
            if (t <= 0) return Muted;
            if (t >= 80) return Hot;
            if (t >= 65) return Warm;
            return Good;
        }

        public static NumericUpDown MakeNumber(int min, int max)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                BackColor = Well,
                ForeColor = Text,
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Center
            };
        }

        public static Button MakeButton(string text, bool primary)
        {
            var button = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                UseMnemonic = false,
                BackColor = primary ? Accent : Hover,
                ForeColor = primary ? Color.White : Text,
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? AccentHover : Color.FromArgb(55, 60, 71);
            button.FlatAppearance.MouseDownBackColor = primary ? Accent : Border;
            return button;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void UseDarkTitleBar(IntPtr handle)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 1)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color border)
        {
            using (GraphicsPath p = Round(r, radius))
            {
                if (!fill.IsEmpty)
                    using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!border.IsEmpty)
                    using (var pen = new Pen(border)) g.DrawPath(pen, p);
            }
        }
    }

    // Owner-drawn, double-buffered control with the dark palette and a DPI factor.
    class DarkControl : Control
    {
        public DarkControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
        }

        protected float K { get { return Theme.Scale; } }
    }

    // Rounded card with a title; child controls sit on Theme.Card.
    sealed class Card : Panel
    {
        readonly string title;
        Font titleFont;

        public Card(string title)
        {
            this.title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Back;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float k = Theme.Scale;
            Graphics g = e.Graphics;
            g.Clear(Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10 * k, Theme.Card, Theme.Border);
            if (titleFont == null) titleFont = new Font("Segoe UI Semibold", 10.5f);
            TextRenderer.DrawText(g, title, titleFont, new Point((int)(16 * k), (int)(12 * k)), Theme.Text, Theme.Card);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && titleFont != null) titleFont.Dispose();
            base.Dispose(disposing);
        }
    }

    // Big number with a caption: temperature, RPM, duty, power mode.
    sealed class StatTile : DarkControl
    {
        readonly string title;
        string value = "—";
        string sub;
        Color valueColor = Theme.Text;
        Font titleFont, valueFont;

        public StatTile(string title)
        {
            this.title = title;
            BackColor = Theme.Back;
        }

        public void Set(string text, Color color, string subText)
        {
            if (text == value && color == valueColor && subText == sub) return;
            value = text;
            valueColor = color;
            sub = subText;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float k = K;
            g.Clear(Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10 * k, Theme.Card, Theme.Border);
            if (titleFont == null) titleFont = new Font("Segoe UI", 9f);
            if (valueFont == null) valueFont = new Font("Segoe UI Semibold", 21f);
            int x = (int)(16 * k);
            TextRenderer.DrawText(g, title, titleFont, new Point(x, (int)(11 * k)), Theme.Muted, Theme.Card, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, value, valueFont, new Point(x, (int)(29 * k)), valueColor, Theme.Card, TextFormatFlags.NoPadding);
            if (!string.IsNullOrEmpty(sub))
                TextRenderer.DrawText(g, sub, titleFont, new Rectangle(x, Height - (int)(27 * k), Width - 2 * x, (int)(18 * k)),
                    Theme.Muted, Theme.Card, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (titleFont != null) titleFont.Dispose();
                if (valueFont != null) valueFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Segmented switch; Committed fires only on user clicks.
    sealed class ToggleGroup : DarkControl
    {
        readonly string[] items;
        int selected = -1, hover = -1;

        public event EventHandler Committed;

        public ToggleGroup(params string[] labels)
        {
            items = labels;
            Cursor = Cursors.Hand;
        }

        public int Selected
        {
            get { return selected; }
            set
            {
                if (value == selected) return;
                selected = value;
                Invalidate();
            }
        }

        Rectangle Segment(int i)
        {
            int n = Math.Max(1, items.Length);
            int x0 = i * ClientSize.Width / n, x1 = (i + 1) * ClientSize.Width / n;
            return new Rectangle(x0, 0, x1 - x0, ClientSize.Height);
        }

        int HitTest(Point p)
        {
            for (int i = 0; i < items.Length; i++)
                if (Segment(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float k = K;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * k, Theme.Well, Theme.Border);
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle seg = Segment(i);
                Color fill = i == selected ? Theme.Accent : i == hover ? Theme.Hover : Color.Empty;
                Color textBack = Theme.Well;
                if (!fill.IsEmpty)
                {
                    Theme.FillRound(g, new RectangleF(seg.X + 4 * k, seg.Y + 4 * k, seg.Width - 8 * k, seg.Height - 8 * k), 6 * k, fill, Color.Empty);
                    textBack = fill;
                }
                // multi-line labels: centre vertically by hand
                const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
                Size size = TextRenderer.MeasureText(g, items[i], Font, new Size(seg.Width, seg.Height), flags);
                var r = new Rectangle(seg.X, seg.Y + (seg.Height - size.Height) / 2, seg.Width, size.Height);
                TextRenderer.DrawText(g, items[i], Font, r, i == selected ? Color.White : Theme.Text, textBack, flags);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            if (h == hover) return;
            hover = h;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitTest(e.Location);
            if (h < 0) return;
            selected = h;
            Invalidate();
            EventHandler c = Committed;
            if (c != null) c(this, EventArgs.Empty);
        }
    }

    // Horizontal slider: ValueChanged while dragging, Committed on release.
    sealed class Slider : DarkControl
    {
        int minimum, maximum = 100, current = 50;
        bool dragging;

        public event EventHandler ValueChanged;
        public event EventHandler Committed;

        public Slider() { Cursor = Cursors.Hand; }

        public bool Dragging { get { return dragging; } }

        public int Minimum
        {
            get { return minimum; }
            set
            {
                minimum = value;
                if (maximum < minimum) maximum = minimum;
                Change(current, false);
                Invalidate();
            }
        }

        public int Maximum
        {
            get { return maximum; }
            set
            {
                maximum = Math.Max(value, minimum);
                Change(current, false);
                Invalidate();
            }
        }

        public int Value
        {
            get { return current; }
            set { Change(value, false); }
        }

        void Change(int v, bool byUser)
        {
            v = Math.Max(minimum, Math.Min(maximum, v));
            if (v == current) return;
            current = v;
            Invalidate();
            EventHandler h = ValueChanged;
            if (byUser && h != null) h(this, EventArgs.Empty);
        }

        float Pad { get { return 10 * K; } }

        float XOf(int v)
        {
            float w = Math.Max(1, Width - 2 * Pad);
            return Pad + (maximum == minimum ? 0 : (float)(v - minimum) / (maximum - minimum)) * w;
        }

        int ValueAt(int x)
        {
            float w = Math.Max(1, Width - 2 * Pad);
            double t = Math.Max(0, Math.Min(1, (x - Pad) / w));
            return (int)Math.Round(minimum + t * (maximum - minimum));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float k = K;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cy = Height / 2f, h = 6 * k, x = XOf(current);
            Theme.FillRound(g, new RectangleF(Pad, cy - h / 2, Width - 2 * Pad, h), h / 2, Theme.Well, Theme.Border);
            if (x > Pad + 1) Theme.FillRound(g, new RectangleF(Pad, cy - h / 2, x - Pad, h), h / 2, Theme.Accent, Color.Empty);
            float r = 8.5f * k;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x - r, cy - r, 2 * r, 2 * r);
            using (var pen = new Pen(Theme.Accent, 2.5f * k)) g.DrawEllipse(pen, x - r, cy - r, 2 * r, 2 * r);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            Capture = true;
            Change(ValueAt(e.X), true);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) Change(ValueAt(e.X), true);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            EndDrag();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            EndDrag();
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            Capture = false;
            EventHandler h = Committed;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    // Temperature -> duty curve with draggable points and the live operating point.
    sealed class CurveEditor : DarkControl
    {
        sealed class Pt
        {
            public int T, D;
            public Pt(int t, int d) { T = t; D = d; }
        }

        readonly List<Pt> pts = new List<Pt>();
        int tMin = 30, tMax = 100;
        int minDuty = 30, emergencyTemp = 90, liveTemp = -1, liveDuty = -1;
        bool curveActive;
        int drag = -1, hover = -1;
        Font small;

        public event EventHandler CurveChanged;

        public CurveEditor() { BackColor = Theme.Card; }

        public void SetCurve(FanCurve curve)
        {
            pts.Clear();
            foreach (CurvePoint p in curve.GetPoints()) pts.Add(new Pt(p.Temp, p.Duty));
            tMin = Math.Min(30, pts[0].T / 10 * 10);
            tMax = Math.Max(100, pts[pts.Count - 1].T);
            drag = hover = -1;
            Invalidate();
        }

        public FanCurve GetCurve()
        {
            var list = new List<CurvePoint>();
            foreach (Pt p in pts) list.Add(new CurvePoint(p.T, p.D));
            return new FanCurve(list);
        }

        public int MinDuty
        {
            get { return minDuty; }
            set { minDuty = value; Invalidate(); }
        }

        public int EmergencyTemp
        {
            get { return emergencyTemp; }
            set { emergencyTemp = value; Invalidate(); }
        }

        public void SetLive(int temp, int duty, bool active)
        {
            if (temp == liveTemp && duty == liveDuty && active == curveActive) return;
            liveTemp = temp;
            liveDuty = duty;
            curveActive = active;
            Invalidate();
        }

        int Eval(int t)
        {
            if (t <= pts[0].T) return pts[0].D;
            for (int i = 1; i < pts.Count; i++)
                if (t <= pts[i].T)
                {
                    double f = (double)(t - pts[i - 1].T) / (pts[i].T - pts[i - 1].T);
                    return (int)Math.Round(pts[i - 1].D + f * (pts[i].D - pts[i - 1].D), MidpointRounding.AwayFromZero);
                }
            return pts[pts.Count - 1].D;
        }

        RectangleF Plot
        {
            get
            {
                float k = K;
                return new RectangleF(44 * k, 12 * k, Math.Max(20, Width - 44 * k - 24 * k), Math.Max(20, Height - 12 * k - 30 * k));
            }
        }

        PointF ToScreen(float t, float d)
        {
            RectangleF r = Plot;
            return new PointF(r.Left + (t - tMin) * r.Width / (tMax - tMin), r.Bottom - d * r.Height / 100f);
        }

        void FromScreen(Point p, out int t, out int d)
        {
            RectangleF r = Plot;
            t = (int)Math.Round(tMin + (p.X - r.Left) * (tMax - tMin) / r.Width);
            d = (int)Math.Round((r.Bottom - p.Y) * 100f / r.Height);
            t = Math.Max(tMin, Math.Min(tMax, t));
            d = Math.Max(0, Math.Min(100, d));
        }

        int HitTest(Point p)
        {
            float r = 10 * K;
            for (int i = pts.Count - 1; i >= 0; i--)
            {
                PointF s = ToScreen(pts[i].T, pts[i].D);
                float dx = s.X - p.X, dy = s.Y - p.Y;
                if (dx * dx + dy * dy <= r * r) return i;
            }
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float k = K;
            g.Clear(BackColor);
            if (pts.Count == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (small == null) small = new Font("Segoe UI", 8.25f);
            RectangleF r = Plot;
            using (var b = new SolidBrush(Theme.Well)) g.FillRectangle(b, r);

            // below min_duty the controller never goes: hatch it
            float yMin = ToScreen(tMin, minDuty).Y;
            if (minDuty > 0)
                using (var hb = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(34, 255, 255, 255), Theme.Well))
                    g.FillRectangle(hb, r.Left, yMin, r.Width, r.Bottom - yMin);

            using (var pen = new Pen(Theme.Grid))
            {
                for (int t = (tMin + 9) / 10 * 10; t <= tMax; t += 10)
                {
                    float x = ToScreen(t, 0).X;
                    g.DrawLine(pen, x, r.Top, x, r.Bottom);
                    bool last = t + 10 > tMax;
                    var lr = last
                        ? new Rectangle((int)(x - 40 * k), (int)(r.Bottom + 7 * k), (int)(40 * k + 4 * k), (int)(16 * k))
                        : new Rectangle((int)(x - 20 * k), (int)(r.Bottom + 7 * k), (int)(40 * k), (int)(16 * k));
                    TextRenderer.DrawText(g, t + "°", small, lr, Theme.Muted, BackColor,
                        (last ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter) | TextFormatFlags.NoPadding);
                }
                for (int d = 0; d <= 100; d += 20)
                {
                    float y = ToScreen(tMin, d).Y;
                    g.DrawLine(pen, r.Left, y, r.Right, y);
                    TextRenderer.DrawText(g, d + " %", small, new Rectangle(0, (int)(y - 8 * k), (int)(38 * k), (int)(16 * k)),
                        Theme.Muted, BackColor, TextFormatFlags.Right | TextFormatFlags.NoPadding);
                }
            }
            if (minDuty > 0)
                TextRenderer.DrawText(g, "ниже минимума " + minDuty + " %", small, new Point((int)(r.Left + 8 * k), (int)(r.Bottom - 20 * k)), Theme.Faint, Theme.Well);

            if (liveTemp >= tMin && liveTemp <= tMax)
            {
                int want = Math.Max(minDuty, Math.Min(100, Eval(liveTemp)));
                string label = liveTemp + " °C → " + want + " %";
                if (curveActive && liveDuty >= 0 && liveDuty <= 100 && liveDuty != want)
                    label += ", держу " + liveDuty + " % (гистерезис)";
                var position = new Point((int)(r.Left + 10 * k), (int)(r.Top + 8 * k));
                TextRenderer.DrawText(g, label, small, position, Theme.ForTemp(liveTemp), Theme.Well);
            }

            if (emergencyTemp > tMin && emergencyTemp < tMax)
            {
                float x = ToScreen(emergencyTemp, 0).X;
                using (var pen = new Pen(Color.FromArgb(170, Theme.Hot), 1.5f * k))
                {
                    pen.DashStyle = DashStyle.Dash;
                    g.DrawLine(pen, x, r.Top, x, r.Bottom);
                }
                TextRenderer.DrawText(g, "авария", small, new Point((int)(x + 5 * k), (int)(r.Top + 46 * k)), Theme.Hot, Theme.Well);
            }

            // curve: area + line, flat beyond the end points
            var line = new List<PointF>();
            line.Add(ToScreen(tMin, pts[0].D));
            foreach (Pt p in pts) line.Add(ToScreen(p.T, p.D));
            line.Add(ToScreen(tMax, pts[pts.Count - 1].D));
            using (var area = new GraphicsPath())
            {
                area.AddLines(line.ToArray());
                area.AddLine(line[line.Count - 1], new PointF(r.Right, r.Bottom));
                area.AddLine(new PointF(r.Right, r.Bottom), new PointF(r.Left, r.Bottom));
                area.CloseFigure();
                using (var b = new LinearGradientBrush(r, Color.FromArgb(80, Theme.Accent), Color.FromArgb(6, Theme.Accent), LinearGradientMode.Vertical))
                    g.FillPath(b, area);
            }
            using (var pen = new Pen(Theme.Accent, 2.5f * k))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, line.ToArray());
            }

            // live operating point
            if (liveTemp >= tMin && liveTemp <= tMax)
            {
                float x = ToScreen(liveTemp, 0).X;
                Color tc = Theme.ForTemp(liveTemp);
                using (var pen = new Pen(Color.FromArgb(180, tc), 1.2f * k))
                {
                    pen.DashStyle = DashStyle.Dot;
                    g.DrawLine(pen, x, r.Top, x, r.Bottom);
                }
                int want = Math.Max(minDuty, Math.Min(100, Eval(liveTemp)));
                PointF c = ToScreen(liveTemp, want);
                float rr = 5.5f * k;
                using (var b = new SolidBrush(tc)) g.FillEllipse(b, c.X - rr, c.Y - rr, 2 * rr, 2 * rr);
                if (curveActive && liveDuty >= 0 && liveDuty <= 100 && liveDuty != want)
                {
                    PointF a = ToScreen(liveTemp, liveDuty);
                    using (var pen = new Pen(Color.White, 1.6f * k)) g.DrawEllipse(pen, a.X - rr - 2 * k, a.Y - rr - 2 * k, 2 * rr + 4 * k, 2 * rr + 4 * k);
                }
            }

            for (int i = 0; i < pts.Count; i++)
            {
                PointF s = ToScreen(pts[i].T, pts[i].D);
                bool hot = i == drag || i == hover;
                float pr = (hot ? 7.5f : 6f) * k;
                using (var b = new SolidBrush(i == drag ? Theme.Accent : Theme.Card)) g.FillEllipse(b, s.X - pr, s.Y - pr, 2 * pr, 2 * pr);
                using (var pen = new Pen(hot ? Color.White : Theme.Accent, 2.2f * k)) g.DrawEllipse(pen, s.X - pr, s.Y - pr, 2 * pr, 2 * pr);
            }

            int shown = drag >= 0 ? drag : hover;
            if (shown >= 0)
            {
                PointF s = ToScreen(pts[shown].T, pts[shown].D);
                string txt = pts[shown].T + " °C → " + pts[shown].D + " %";
                Size sz = TextRenderer.MeasureText(txt, small);
                int bw = sz.Width + (int)(14 * k), bh = sz.Height + (int)(8 * k);
                var box = new Rectangle((int)(s.X - bw / 2f), (int)(s.Y - 14 * k - bh), bw, bh);
                if (box.Left < r.Left) box.X = (int)r.Left;
                if (box.Right > r.Right) box.X = (int)(r.Right - bw);
                if (box.Top < r.Top) box.Y = (int)(s.Y + 14 * k);
                Color tipBack = Color.FromArgb(12, 14, 18);
                Theme.FillRound(g, box, 5 * k, tipBack, Theme.Border);
                TextRenderer.DrawText(g, txt, small, box, Color.White, tipBack,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = HitTest(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0)
            {
                drag = i;
                Capture = true;
                Invalidate();
            }
            else if (e.Button == MouseButtons.Right && i >= 0 && pts.Count > 2)
            {
                pts.RemoveAt(i);
                hover = -1;
                Invalidate();
                Changed();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag >= 0)
            {
                int t, d;
                FromScreen(e.Location, out t, out d);
                int lo = drag > 0 ? pts[drag - 1].T + 1 : tMin;
                int hi = drag < pts.Count - 1 ? pts[drag + 1].T - 1 : tMax;
                t = Math.Max(lo, Math.Min(hi, t));
                if (t == pts[drag].T && d == pts[drag].D) return;
                pts[drag].T = t;
                pts[drag].D = d;
                Invalidate();
                Changed();
                return;
            }
            int h = HitTest(e.Location);
            if (h == hover) return;
            hover = h;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (drag < 0) return;
            drag = -1;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover < 0 || drag >= 0) return;
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || HitTest(e.Location) >= 0 || !Plot.Contains(e.Location)) return;
            int t, d;
            FromScreen(e.Location, out t, out d);
            foreach (Pt p in pts)
                if (p.T == t) return;
            int at = 0;
            while (at < pts.Count && pts[at].T < t) at++;
            pts.Insert(at, new Pt(t, d));
            hover = at;
            Invalidate();
            Changed();
        }

        void Changed()
        {
            EventHandler h = CurveChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && small != null) small.Dispose();
            base.Dispose(disposing);
        }
    }

    // Last 10 minutes: CPU temperature, fan RPM and the commanded duty.
    sealed class HistoryChart : DarkControl
    {
        struct Sample
        {
            public DateTime At;
            public int Temp, Rpm, Duty;
        }

        public static readonly TimeSpan Span = TimeSpan.FromMinutes(10);
        readonly List<Sample> samples = new List<Sample>();
        Font small;

        public void Add(int temp, int rpm, int duty) { AddSample(DateTime.UtcNow, temp, rpm, duty); }

        public void AddSample(DateTime at, int temp, int rpm, int duty)
        {
            var s = new Sample();
            s.At = at;
            s.Temp = temp;
            s.Rpm = rpm;
            s.Duty = duty;
            samples.Add(s);
            DateTime cut = DateTime.UtcNow - Span - TimeSpan.FromSeconds(30);
            int drop = 0;
            while (drop < samples.Count && samples[drop].At < cut) drop++;
            if (drop > 0) samples.RemoveRange(0, drop);
            if (Visible) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float k = K;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (small == null) small = new Font("Segoe UI", 8.25f);
            var r = new RectangleF(34 * k, 26 * k, Math.Max(20, Width - 34 * k - 46 * k), Math.Max(20, Height - 26 * k - 22 * k));
            using (var b = new SolidBrush(Theme.Well)) g.FillRectangle(b, r);

            int rpmMax = 3000;
            foreach (Sample s in samples)
                if (s.Rpm > rpmMax) rpmMax = s.Rpm;
            rpmMax = (rpmMax + 999) / 1000 * 1000;

            using (var pen = new Pen(Theme.Grid))
            {
                for (int i = 0; i <= 4; i++)
                {
                    float y = r.Bottom - i * r.Height / 4;
                    g.DrawLine(pen, r.Left, y, r.Right, y);
                    TextRenderer.DrawText(g, (i * 25).ToString(CultureInfo.InvariantCulture), small,
                        new Rectangle(0, (int)(y - 8 * k), (int)(30 * k), (int)(16 * k)), Theme.Muted, BackColor, TextFormatFlags.Right | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, (rpmMax * i / 4).ToString(CultureInfo.InvariantCulture), small,
                        new Rectangle((int)(r.Right + 5 * k), (int)(y - 8 * k), (int)(44 * k), (int)(16 * k)), Theme.Rpm, BackColor, TextFormatFlags.Left | TextFormatFlags.NoPadding);
                }
                float xm = r.Left + r.Width / 2;
                g.DrawLine(pen, xm, r.Top, xm, r.Bottom);
            }
            const TextFormatFlags below = TextFormatFlags.NoPadding;
            int ly = (int)(r.Bottom + 5 * k);
            TextRenderer.DrawText(g, "−10 мин", small, new Point((int)r.Left, ly), Theme.Muted, BackColor, below);
            Size mid = TextRenderer.MeasureText("−5 мин", small);
            TextRenderer.DrawText(g, "−5 мин", small, new Point((int)(r.Left + r.Width / 2 - mid.Width / 2f), ly), Theme.Muted, BackColor, below);
            Size end = TextRenderer.MeasureText("сейчас", small);
            TextRenderer.DrawText(g, "сейчас", small, new Point((int)(r.Right - end.Width), ly), Theme.Muted, BackColor, below);

            float lx = r.Left;
            lx = Legend(g, lx, 6 * k, Theme.TempLine, "CPU, °C");
            lx = Legend(g, lx, 6 * k, Theme.DutyLine, "мощность, %");
            Legend(g, lx, 6 * k, Theme.Rpm, "обороты, об/мин");

            DateTime now = DateTime.UtcNow;
            DrawSeries(g, r, now, 0, 100, Theme.TempLine, false);
            DrawSeries(g, r, now, 2, 100, Theme.DutyLine, true);
            DrawSeries(g, r, now, 1, rpmMax, Theme.Rpm, false);
            if (samples.Count < 2)
                TextRenderer.DrawText(g, "график появится через несколько секунд", small, Rectangle.Round(r), Theme.Muted, Theme.Well,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        float Legend(Graphics g, float x, float y, Color c, string text)
        {
            float k = K;
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y + 5 * k, 10 * k, 3 * k);
            TextRenderer.DrawText(g, text, small, new Point((int)(x + 14 * k), (int)y), Theme.Muted, BackColor);
            return x + 14 * k + TextRenderer.MeasureText(text, small).Width + 14 * k;
        }

        void DrawSeries(Graphics g, RectangleF r, DateTime now, int which, int max, Color color, bool dashed)
        {
            var seg = new List<PointF>();
            using (var pen = new Pen(color, 1.8f * K))
            {
                pen.LineJoin = LineJoin.Round;
                if (dashed) pen.DashStyle = DashStyle.Dash;
                foreach (Sample s in samples)
                {
                    int v = which == 0 ? s.Temp : which == 1 ? s.Rpm : (s.Duty >= 0 && s.Duty <= 100 ? s.Duty : -1);
                    double age = (now - s.At).TotalSeconds;
                    if (v < 0 || age > Span.TotalSeconds)
                    {
                        Flush(g, pen, seg);
                        continue;
                    }
                    float x = r.Right - (float)(age / Span.TotalSeconds) * r.Width;
                    float y = r.Bottom - Math.Min(1f, (float)v / max) * r.Height;
                    seg.Add(new PointF(x, y));
                }
                Flush(g, pen, seg);
            }
        }

        static void Flush(Graphics g, Pen pen, List<PointF> seg)
        {
            if (seg.Count >= 2) g.DrawLines(pen, seg.ToArray());
            seg.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && small != null) small.Dispose();
            base.Dispose(disposing);
        }
    }
}
