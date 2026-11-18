using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CodexStatusbar;

// A non-owned per-pixel-alpha popup; the caller controls its visibility and position.
internal sealed class TpsHistoryPopup : Form
{
    private string _title = "";
    private IReadOnlyList<TpsHistoryPoint> _points = [];
    private OverlayThemePalette _palette = OverlayThemePalette.For(OverlayThemeKind.Light);
    private float _factor = 1;
    private DateTime _now;
    private bool _dirty = true;
    private Point? _pointer;
    private int Inset => (int)Math.Ceiling(8 * _factor);
    private Color Surface => _palette.Background.GetBrightness() > .5f ? Color.White : Color.FromArgb(35, 35, 35);

    internal TpsHistoryPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        AccessibleName = "最近响应吞吐历史";
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle = (p.ExStyle & ~0x40000) | 0x08000000 | 0x80 | 0x80000;
            p.ClassStyle &= ~0x20000; p.Parent = IntPtr.Zero; return p; }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
        base.WndProc(ref m);
    }
    internal void RaiseWithoutActivation() => SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200);

    // The returned rectangle includes the shadow, so no part of the popup escapes the work area.
    internal static Rectangle CalculateBounds(Rectangle anchor, Rectangle area, float factor)
    {
        if (anchor.IsEmpty || area.IsEmpty || !float.IsFinite(factor) || factor <= 0) return Rectangle.Empty;
        var margin = (int)Math.Ceiling(8 * factor);
        var width = Math.Min((int)Math.Ceiling(380 * factor), area.Width - 2 * margin);
        var height = Math.Min((int)Math.Ceiling(260 * factor), area.Height - 2 * margin);
        if (width < 280 * factor || height < 210 * factor) return Rectangle.Empty;
        var x = Math.Clamp(anchor.Left, area.Left + margin, area.Right - margin - width);
        var gap = (int)Math.Ceiling(4 * factor);
        var y = anchor.Bottom + gap;
        if (y + height > area.Bottom - margin && anchor.Top - area.Top > area.Bottom - anchor.Bottom)
            y = anchor.Top - gap - height;
        y = Math.Clamp(y, area.Top + margin, area.Bottom - margin - height);
        return new Rectangle(x, y, width, height);
    }
    internal void UpdateContent(string title, IReadOnlyList<TpsHistoryPoint> points, OverlayThemePalette palette, float factor, DateTime now)
    {
        if (_title == title && _palette == palette && _factor == factor
            && _now.Ticks / TimeSpan.TicksPerSecond == now.Ticks / TimeSpan.TicksPerSecond
            && _points.SequenceEqual(points)) return;
        _title = title; _points = points.ToArray(); _palette = palette; _factor = factor; _now = now;
        var latest = VisibleSamples().LastOrDefault();
        AccessibleDescription = title + "，最近10分钟，最近响应吞吐近似值。"
            + (latest is null ? "暂无采样。" : "最新采样 " + SampleLabel(latest) + "。") + "采样点，空白表示无采样。";
        InvalidateSurface();
    }
    internal static Rectangle CalculateDetailsBounds(Rectangle panel, Rectangle area, float factor)
    {
        var bounds = CalculateBounds(panel, area, factor);
        if (bounds.IsEmpty) return bounds;
        var gap = (int)Math.Ceiling(4 * factor);
        var margin = (int)Math.Ceiling(8 * factor);
        var x = panel.Right + gap;
        if (x + bounds.Width > area.Right - margin) x = panel.Left - gap - bounds.Width;
        if (x >= area.Left + margin)
            return new Rectangle(x, Math.Clamp(panel.Top, area.Top + margin, area.Bottom - margin - bounds.Height), bounds.Width, bounds.Height);
        // On narrow hosts use the whole list as the anchor, rather than covering later rows.
        return bounds.IntersectsWith(panel) ? Rectangle.Empty : bounds;
    }
    private void InvalidateSurface() { _dirty = true; if (IsHandleCreated && Visible) RefreshSurface(); else Invalidate(); }
    private void RefreshSurface()
    {
        if (!_dirty || !IsHandleCreated || Width < 1 || Height < 1) return;
        using var bitmap = RenderPreview();
        if (AlphaPopupSurface.Upload(this, bitmap)) _dirty = false;
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); _dirty = true; RefreshSurface(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); RefreshSurface(); }
    // OnShown runs only once. A reused layered popup must upload content changed while hidden.
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) RefreshSurface();
        else _pointer = null;
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); InvalidateSurface(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _pointer = e.Location;
        InvalidateSurface();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        InvalidateSurface();
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { RefreshSurface(); }
    internal Bitmap RenderPreview()
    {
        var bitmap = AlphaPopupSurface.Bitmap(Size);
        using var g = Graphics.FromImage(bitmap);
        Draw(g);
        return bitmap;
    }
    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath(); var d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.Left, r.Top, d, d, 180, 90); path.AddArc(r.Right-d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right-d, r.Bottom-d, d, d, 0, 90); path.AddArc(r.Left, r.Bottom-d, d, d, 90, 90);
        path.CloseFigure(); return path;
    }
    private TpsHistoryPoint[] VisibleSamples() => _points.Where(p => p.AtUtc >= _now.AddMinutes(-10)
        && p.AtUtc <= _now && double.IsFinite(p.Tps) && p.Tps >= 0).OrderBy(p => p.AtUtc).ToArray();
    internal static IReadOnlyList<TpsHistoryPoint[]> ConnectedSegments(IReadOnlyList<TpsHistoryPoint> samples)
    {
        var segments = new List<TpsHistoryPoint[]>();
        var current = new List<TpsHistoryPoint>();
        foreach (var sample in samples.OrderBy(p => p.AtUtc))
        {
            if (current.Count > 0 && (sample.AtUtc - current[^1].AtUtc).TotalSeconds > 90)
            { segments.Add(current.ToArray()); current.Clear(); }
            current.Add(sample);
        }
        if (current.Count > 0) segments.Add(current.ToArray());
        return segments;
    }
    private RectangleF PlotBounds => new(52 * _factor, 65 * _factor,
        Math.Max(1, ClientSize.Width - 2 * Inset - 70 * _factor), Math.Max(1, ClientSize.Height - 2 * Inset - 125 * _factor));
    private static double AxisMaximum(TpsHistoryPoint[] samples)
    {
        var max = samples.Length == 0 ? 1 : Math.Max(1, samples.Max(p => p.Tps));
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(max)));
        var normalized = max / magnitude;
        return (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10) * magnitude;
    }
    private PointF SamplePosition(TpsHistoryPoint sample, double max)
    {
        var plot = PlotBounds;
        return new(plot.Left + (float)((sample.AtUtc - _now.AddMinutes(-10)).TotalSeconds / 600) * plot.Width,
            plot.Bottom - (float)(sample.Tps / max) * plot.Height);
    }
    internal TpsHistoryPoint? SampleAt(Point pointer)
    {
        var samples = VisibleSamples(); var max = AxisMaximum(samples);
        var radius = 9 * _factor;
        TpsHistoryPoint? nearest = null; var best = radius * radius;
        foreach (var sample in samples)
        {
            var position = SamplePosition(sample, max);
            var dx = pointer.X - Inset - position.X; var dy = pointer.Y - Inset - position.Y;
            var distance = dx * dx + dy * dy;
            if (distance <= best) { best = distance; nearest = sample; }
        }
        return nearest;
    }
    internal Point SampleClientPosition(TpsHistoryPoint sample)
    {
        var position = SamplePosition(sample, AxisMaximum(VisibleSamples()));
        return Point.Round(new PointF(position.X + Inset, position.Y + Inset));
    }
    internal void SetPreviewPointer(Point? pointer) { _pointer = pointer; }
    private static string SampleLabel(TpsHistoryPoint point) =>
        $"{point.Tps.ToString("0.##", CultureInfo.InvariantCulture)} tok/s · {point.AtUtc.ToLocalTime():HH:mm:ss}";
    private void Draw(Graphics g)
    {
        g.Clear(Color.Transparent); g.SmoothingMode = SmoothingMode.AntiAlias;
        var f = _factor; var width = Math.Max(1, ClientSize.Width - 2 * Inset); var height = Math.Max(1, ClientSize.Height - 2 * Inset);
        for (var i = 7; i >= 1; i--)
        {
            var spread = i * f; var alpha = (int)Math.Round(8 * Math.Exp(-i * i / 18d));
            using var shadow = Rounded(new(Inset-spread, Inset+2*f-spread, width+2*spread, height+2*spread), 12*f+spread);
            using var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)); g.FillPath(brush, shadow);
        }
        g.TranslateTransform(Inset, Inset);
        using var card = Rounded(new(.5f, .5f, Math.Max(1, width-1), Math.Max(1, height-1)), 12*f);
        using var background = new SolidBrush(Surface); g.FillPath(background, card);
        using var border = new Pen(Color.FromArgb(22, _palette.Value), Math.Max(1, f)); g.DrawPath(border, card);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var heading = new Font("Segoe UI Semibold", 13*f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 11*f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var label = new SolidBrush(_palette.Label); using var value = new SolidBrush(_palette.Value);
        using var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        using var right = (StringFormat)left.Clone(); right.Alignment = StringAlignment.Far;
        g.DrawString(_title, heading, value, new RectangleF(16*f, 8*f, width-130*f, 25*f), left);
        g.DrawString("最近10分钟", small, label, new RectangleF(width-112*f, 8*f, 96*f, 25*f), right);
        var samples = VisibleSamples();
        var latest = samples.LastOrDefault();
        g.DrawString(latest is null ? "最近响应吞吐 ≈ · 暂无采样" : "最新 ≈ " + SampleLabel(latest), small, label,
            new RectangleF(16*f, 35*f, width-32*f, 18*f), left);
        var plot = PlotBounds;
        var max = AxisMaximum(samples);
        var selected = _pointer is { } pointer ? SampleAt(pointer) : null;
        using var grid = new Pen(Color.FromArgb(35, _palette.Value), Math.Max(1, f));
        for (var i = 0; i <= 2; i++)
        {
            var y = plot.Bottom - plot.Height*i/2;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString((max*i/2).ToString("0.##", CultureInfo.InvariantCulture), small, label,
                new RectangleF(4*f, y-9*f, 42*f, 18*f), right);
        }
        g.DrawString("-10分", small, label, new RectangleF(plot.Left, plot.Bottom+4*f, 55*f, 18*f), left);
        g.DrawString("现在", small, label, new RectangleF(plot.Right-55*f, plot.Bottom+4*f, 55*f, 18*f), right);
        if (samples.Length == 0)
        {
            using var center = (StringFormat)left.Clone(); center.Alignment = StringAlignment.Center;
            g.DrawString("暂无采样", small, label,
                new RectangleF(plot.Left, plot.Top + plot.Height * .25f - 10*f, plot.Width, 20*f), center);
        }
        else
        {
            using var line = new Pen(_palette.Accent, Math.Max(1, 1.5f*f))
                { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            foreach (var segment in ConnectedSegments(samples))
                if (segment.Length > 1) g.DrawLines(line, segment.Select(sample => SamplePosition(sample, max)).ToArray());
            using var dot = new SolidBrush(_palette.Accent);
            var radius = 3*f;
            foreach (var sample in samples)
            {
                var point = SamplePosition(sample, max);
                if (sample == selected)
                {
                    using var halo = new SolidBrush(Color.FromArgb(45, _palette.Accent));
                    g.FillEllipse(halo, point.X-6*f, point.Y-6*f, 12*f, 12*f);
                }
                g.FillEllipse(dot, point.X-radius, point.Y-radius, 2*radius, 2*radius);
            }
        }
        g.DrawString(selected is null ? "相邻点连线 · 超过90秒断开" : "采样 ≈ " + SampleLabel(selected), small,
            selected is null ? label : value, new RectangleF(16*f, height-25*f, width-32*f, 18*f), left);
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}
