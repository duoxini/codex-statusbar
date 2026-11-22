using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CodexStatusbar;

internal sealed record TpsOverview(int Count, TpsHistoryPoint? Latest, double? Average, double? Peak)
{
    internal static TpsOverview From(IReadOnlyList<TpsHistoryPoint> samples) => samples.Count == 0
        ? new(0, null, null, null)
        : new(samples.Count, samples[^1], samples.Average(sample => sample.Tps), samples.Max(sample => sample.Tps));
}

// A non-owned per-pixel-alpha popup; the caller controls its visibility and position.
internal sealed class TpsHistoryPopup : Form
{
    private string _title = "";
    private IReadOnlyList<TpsHistoryPoint> _points = [];
    private TpsHistoryPoint[] _visibleSamples = [];
    private OverlayThemePalette _palette = OverlayThemePalette.For(OverlayThemeKind.Light);
    private float _factor = 1;
    private DateTime _now;
    private bool _dirty = true;
    private Point? _pointer;
    private int Inset => PopupChrome.Inset(_factor);
    private float ContentWidth => Math.Max(1, (ClientSize.Width - 2 * Inset) / _factor);
    private float ContentHeight => Math.Max(1, (ClientSize.Height - 2 * Inset) / _factor);
    private const float MinimumHeight = 183;
    internal bool ShowingHistory { get; private set; }
    internal TpsOverview Overview { get; private set; } = TpsOverview.From([]);

    internal Rectangle ViewSwitchClientBounds
    {
        get
        {
            var button = new RectangleF(ContentWidth - 118, 8, 102, 27);
            return Rectangle.Round(new RectangleF(Inset + button.X * _factor, Inset + button.Y * _factor,
                button.Width * _factor, button.Height * _factor));
        }
    }

    internal TpsHistoryPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        AccessibleName = "速度概览";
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
    internal static Rectangle CalculateBounds(Rectangle anchor, Rectangle area, float factor, bool history = false)
    {
        var size = CalculateSize(area, factor, history);
        if (!area.IntersectsWith(anchor) || size.IsEmpty) return Rectangle.Empty;
        var margin = PopupChrome.Inset(factor);
        var gap = (int)Math.Ceiling(4 * factor);
        var below = area.Bottom - margin - anchor.Bottom - gap;
        var above = anchor.Top - gap - area.Top - margin;
        var openAbove = below < size.Height && above > below;
        var height = Math.Min(size.Height, openAbove ? above : below);
        if (height < MinimumHeight * factor) return Rectangle.Empty;
        var x = Math.Clamp(anchor.Left, area.Left + margin, area.Right - margin - size.Width);
        return new Rectangle(x, openAbove ? anchor.Top - gap - height : anchor.Bottom + gap, size.Width, height);
    }

    private static Size CalculateSize(Rectangle area, float factor, bool history)
    {
        if (area.IsEmpty || !float.IsFinite(factor) || factor <= 0) return Size.Empty;
        var margin = PopupChrome.Inset(factor);
        var width = Math.Min((int)Math.Ceiling(380 * factor), area.Width - 2 * margin);
        var preferredHeight = history ? 260 : 194;
        var height = Math.Min((int)Math.Ceiling(preferredHeight * factor), area.Height - 2 * margin);
        return width < 280 * factor || height < MinimumHeight * factor ? Size.Empty : new Size(width, height);
    }
    internal void UpdateContent(string title, IReadOnlyList<TpsHistoryPoint> points, OverlayThemePalette palette, float factor, DateTime now)
    {
        if (_title == title && _palette == palette && _factor == factor
            && _now.Ticks / TimeSpan.TicksPerSecond == now.Ticks / TimeSpan.TicksPerSecond
            && _points.SequenceEqual(points)) return;
        _title = title;
        _points = points.ToArray();
        _palette = palette;
        _factor = factor;
        _now = now;
        _visibleSamples = _points.Where(p => p.AtUtc >= now.AddMinutes(-10) && p.AtUtc <= now &&
            double.IsFinite(p.Tps) && p.Tps > 0).OrderBy(p => p.AtUtc).ToArray();
        Overview = TpsOverview.From(_visibleSamples);
        UpdateAccessibility();
        InvalidateSurface();
    }
    internal static Rectangle CalculateDetailsBounds(Rectangle panel, Rectangle area, float factor, bool history = false)
    {
        var size = CalculateSize(area, factor, history);
        if (panel.IsEmpty || size.IsEmpty) return Rectangle.Empty;
        var gap = (int)Math.Ceiling(4 * factor);
        var margin = PopupChrome.Inset(factor);
        var x = panel.Right + gap;
        if (x + size.Width > area.Right - margin) x = panel.Left - gap - size.Width;
        if (x >= area.Left + margin)
            return new Rectangle(x, Math.Clamp(panel.Top, area.Top + margin, area.Bottom - margin - size.Height), size.Width, size.Height);
        return CalculateBounds(panel, area, factor, history);
    }

    private void UpdateAccessibility()
    {
        AccessibleName = ShowingHistory ? "10 分钟速度历史" : "速度概览";
        AccessibleDescription = _title + "。" + (Overview.Latest is { } latest
            ? "最新采样 " + SampleLabel(latest) + "。"
            : "暂无采样。");
        if (ShowingHistory)
        {
            AccessibleDescription += "最近 10 分钟，空白表示无采样。可切换到速度概览。";
            return;
        }
        if (Overview.Average is { } average && Overview.Peak is { } peak)
            AccessibleDescription += $"近 10 分钟 {Overview.Count} 个样本，平均 {Rate(average)} tok/s，峰值 {Rate(peak)} tok/s。";
        if (Overview.Latest?.FirstTokenMs is { } latency)
            AccessibleDescription += $"最新采样所在轮的首 Token 延迟 {Latency(latency)}。";
        AccessibleDescription += "可切换到 10 分钟速度历史。";
    }

    internal void SetView(bool history)
    {
        if (ShowingHistory == history) return;
        ShowingHistory = history;
        UpdateAccessibility();
        InvalidateSurface();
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
        else
        {
            _pointer = null;
            Cursor = Cursors.Default;
            SetView(false);
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); InvalidateSurface(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pointer == e.Location) return;
        _pointer = e.Location;
        Cursor = ViewSwitchClientBounds.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        InvalidateSurface();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        Cursor = Cursors.Default;
        InvalidateSurface();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && ViewSwitchClientBounds.Contains(e.Location))
            SetView(!ShowingHistory);
        base.OnMouseDown(e);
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
    private RectangleF PlotBounds => new(48, 100, Math.Max(1, ContentWidth - 64), Math.Max(1, ContentHeight - 143));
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
        var pointerX = (pointer.X - Inset) / _factor;
        var pointerY = (pointer.Y - Inset) / _factor;
        var plot = RectangleF.Inflate(PlotBounds, 2, 2);
        if (!plot.Contains(pointerX, pointerY)) return null;

        var max = AxisMaximum(_visibleSamples);
        TpsHistoryPoint? nearest = null;
        var bestX = 10f;
        var bestY = float.MaxValue;
        foreach (var sample in _visibleSamples)
        {
            var position = SamplePosition(sample, max);
            var dx = Math.Abs(pointerX - position.X);
            var dy = Math.Abs(pointerY - position.Y);
            if (dx > bestX || dx == bestX && dy >= bestY) continue;
            bestX = dx;
            bestY = dy;
            nearest = sample;
        }
        return nearest;
    }
    internal Point SampleClientPosition(TpsHistoryPoint sample)
    {
        var position = SamplePosition(sample, AxisMaximum(_visibleSamples));
        return Point.Round(new PointF(position.X * _factor + Inset, position.Y * _factor + Inset));
    }
    internal void SetPreviewPointer(Point? pointer) { _pointer = pointer; }
    private static string Rate(double rate) => rate.ToString("0.#", CultureInfo.InvariantCulture);
    private static string Latency(double milliseconds) => (milliseconds / 1000d).ToString("0.00", CultureInfo.InvariantCulture) + " s";
    private static string SampleLabel(TpsHistoryPoint point) => $"{Rate(point.Tps)} tok/s · {point.AtUtc.ToLocalTime():HH:mm:ss}";

    private void Draw(Graphics g)
    {
        PopupChrome.Draw(g, Size, _palette, _factor);
        g.ScaleTransform(_factor, _factor);
        using var heading = new Font("Segoe UI Semibold", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var hero = new Font("Segoe UI Semibold", 30, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        using var statistic = new Font("Segoe UI Semibold", 14, FontStyle.Regular, GraphicsUnit.Pixel);

        DrawText(g, _title, heading, _palette.Value, new(16, 9, ContentWidth - 146, 26));
        var toggle = new RectangleF(ContentWidth - 118, 8, 102, 27);
        var hovered = _pointer is { } mouse && ViewSwitchClientBounds.Contains(mouse);
        using (var shape = PopupChrome.Rounded(toggle, 6))
        using (var fill = new SolidBrush(Color.FromArgb(hovered ? 36 : 18, _palette.Accent)))
            g.FillPath(fill, shape);
        DrawText(g, ShowingHistory ? "‹ 速度概览" : "10 分钟历史 ›", small, _palette.Accent, toggle, StringAlignment.Center);

        if (ShowingHistory) DrawHistory(g, hero, small);
        else DrawOverview(g, hero, small, statistic);
    }

    private void DrawOverview(Graphics graphics, Font hero, Font labelFont, Font statFont)
    {
        var latest = Overview.Latest;
        var spark = new RectangleF(ContentWidth * .53f, 53, ContentWidth * .47f - 18, 33);
        DrawLatest(graphics, latest, hero, labelFont, spark.Left - 21, false);
        DrawSparkline(graphics, spark, labelFont);

        var width = ContentWidth - 32;
        var y = ContentHeight - 74;
        using var divider = new Pen(Color.FromArgb(36, _palette.Value), 1);
        graphics.DrawLine(divider, 16, y, ContentWidth - 16, y);
        DrawText(graphics, $"近 10 分钟 · {Overview.Count} 个速度样本", labelFont, _palette.Label, new(16, y + 6, width, 15));
        var cell = width / 3;
        void Stat(int column, string label, string? value, string? unit = null)
        {
            var x = 16 + cell * column;
            DrawText(graphics, label, labelFont, _palette.Label, new(x, y + 26, cell - 4, 15));
            if (value is null) return;
            var numberWidth = Math.Min(cell - 4, MathF.Ceiling(graphics.MeasureString(value, statFont).Width));
            DrawText(graphics, value, statFont, _palette.Value, new(x, y + 44, numberWidth, 19));
            if (unit is not null && cell - numberWidth >= 29)
                DrawText(graphics, unit, labelFont, _palette.Label, new(x + numberWidth, y + 45, cell - numberWidth - 2, 18));
        }
        Stat(0, "样本平均", Overview.Average is { } average ? Rate(average) : null, "tok/s");
        Stat(1, "峰值", Overview.Peak is { } peak ? Rate(peak) : null, "tok/s");
        Stat(2, ContentWidth < 288 ? "首 Token" : "首 Token 延迟", latest?.FirstTokenMs is { } latency ? Latency(latency) : null);
    }

    private void DrawLatest(Graphics graphics, TpsHistoryPoint? sample, Font hero, Font small,
        float width, bool selected)
    {
        if (sample is null)
        {
            DrawText(graphics, "暂无采样", small, _palette.Label, new(16, 49, width, 26));
            return;
        }
        var rate = Rate(sample.Tps);
        var rateWidth = Math.Min(width - 36, graphics.MeasureString(rate, hero).Width);
        DrawText(graphics, rate, hero, _palette.Value, new(16, 35, rateWidth + 2, 39));
        DrawText(graphics, "tok/s", small, _palette.Label, new(17 + rateWidth, 52, 36, 18));
        var note = (selected ? "已选 · " : "最新 · ") + sample.AtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        DrawText(graphics, note, small, _palette.Label, new(16, 73, width, 16));
    }

    private void DrawSparkline(Graphics graphics, RectangleF bounds, Font labelFont)
    {
        if (Overview.Average is not { } average) return;
        var recent = _visibleSamples.TakeLast(12).ToArray();
        var maximum = Math.Max(recent.Max(sample => sample.Tps), average);
        var minimum = Math.Min(recent.Min(sample => sample.Tps), Math.Min(average, maximum * .8));
        var range = Math.Max(1, maximum - minimum);
        float Y(double rate) => bounds.Bottom - 4 - (float)((rate - minimum) / range) * (bounds.Height - 8);
        var legendX = bounds.Right - 45;
        DrawText(graphics, $"近 {recent.Length} 点", labelFont, _palette.Label,
            new(bounds.Left, bounds.Top - 16, legendX - bounds.Left, 15));
        using var baseline = new Pen(Color.FromArgb(31, _palette.Value), 1);
        graphics.DrawLine(baseline, bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom);
        using var averageLine = new Pen(Color.FromArgb(96, _palette.Label), 1) { DashStyle = DashStyle.Dash };
        graphics.DrawLine(averageLine, bounds.Left, Y(average), bounds.Right, Y(average));
        graphics.DrawLine(averageLine, legendX, bounds.Top - 8, legendX + 9, bounds.Top - 8);
        DrawText(graphics, "均值", labelFont, _palette.Label, new(legendX + 11, bounds.Top - 16, 34, 15));

        // Each step occupies a sample slot. The detailed chart supplies the real time axis.
        var right = bounds.Right - 4;
        var step = (right - bounds.Left) / Math.Max(4, recent.Length);
        var start = right - step * recent.Length;
        var points = new PointF[recent.Length * 2];
        for (var index = 0; index < recent.Length; index++)
        {
            var y = Y(recent[index].Tps);
            points[2 * index] = new PointF(start + step * index, y);
            points[2 * index + 1] = new PointF(start + step * (index + 1), y);
        }
        using var tint = new SolidBrush(Color.FromArgb(38, _palette.Accent));
        graphics.FillPolygon(tint, [new(start, bounds.Bottom), ..points, new(right, bounds.Bottom)]);
        using var line = new Pen(_palette.Accent, 1.6f) { LineJoin = LineJoin.Round };
        graphics.DrawLines(line, points);
        var last = points[^1];
        using var halo = new SolidBrush(Color.FromArgb(54, _palette.Accent));
        using var dot = new SolidBrush(_palette.Accent);
        graphics.FillEllipse(halo, last.X - 4.5f, last.Y - 4.5f, 9, 9);
        graphics.FillEllipse(dot, last.X - 2.3f, last.Y - 2.3f, 4.6f, 4.6f);
    }

    private void DrawHistory(Graphics g, Font hero, Font small)
    {
        var selected = _pointer is { } pointer ? SampleAt(pointer) : null;
        DrawLatest(g, selected ?? Overview.Latest, hero, small, ContentWidth - 32, selected is not null);
        var plot = PlotBounds;
        var max = AxisMaximum(_visibleSamples);
        using var grid = new Pen(Color.FromArgb(35, _palette.Value), 1);
        var steps = plot.Height >= 50 ? 2 : 1;
        for (var index = 0; index <= steps; index++)
        {
            var y = plot.Bottom - plot.Height * index / steps;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            DrawText(g, Rate(max * index / steps), small, _palette.Label, new(5, y - 9, 36, 18), StringAlignment.Far);
        }
        DrawText(g, "10 分前", small, _palette.Label, new(plot.Left, plot.Bottom + 3, 58, 18));
        DrawText(g, "5 分前", small, _palette.Label, new(plot.Left + (plot.Width - 58) / 2, plot.Bottom + 3, 58, 18), StringAlignment.Center);
        DrawText(g, "现在", small, _palette.Label, new(plot.Right - 58, plot.Bottom + 3, 58, 18), StringAlignment.Far);
        if (_visibleSamples.Length > 0)
        {
            if (selected is not null)
            {
                var x = SamplePosition(selected, max).X;
                using var guide = new Pen(Color.FromArgb(95, _palette.Accent), 1) { DashStyle = DashStyle.Dash };
                g.DrawLine(guide, x, plot.Top, x, plot.Bottom);
            }
            using var line = new Pen(_palette.Accent, 1.5f)
                { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            foreach (var segment in ConnectedSegments(_visibleSamples))
                if (segment.Length > 1) g.DrawLines(line, segment.Select(sample => SamplePosition(sample, max)).ToArray());
            using var dot = new SolidBrush(_palette.Accent);
            foreach (var sample in _visibleSamples)
            {
                var point = SamplePosition(sample, max);
                if (sample == selected)
                {
                    using var halo = new SolidBrush(Color.FromArgb(50, _palette.Accent));
                    g.FillEllipse(halo, point.X - 6, point.Y - 6, 12, 12);
                }
                g.FillEllipse(dot, point.X - 2.7f, point.Y - 2.7f, 5.4f, 5.4f);
            }
        }
        DrawText(g, "采样间隔超过 90 秒时断线", small, _palette.Label, new(16, ContentHeight - 21, ContentWidth - 32, 17));
    }

    private static void DrawText(Graphics graphics, string? text, Font font, Color color, RectangleF bounds,
        StringAlignment alignment = StringAlignment.Near)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = alignment, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        graphics.DrawString(text, font, brush, bounds, format);
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}
