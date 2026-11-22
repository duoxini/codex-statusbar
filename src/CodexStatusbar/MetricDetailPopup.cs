using System.Runtime.InteropServices;

namespace CodexStatusbar;

internal sealed class MetricDetailPopup : Form
{
    private MetricDetailContent? _content;
    private OverlayThemePalette _palette = OverlayThemePalette.For(OverlayThemeKind.Light);
    private float _factor = 1;
    private bool _dirty = true;

    internal MetricDetailPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle = (parameters.ExStyle & ~0x40000) | 0x08000000 | 0x80 | 0x80000;
            parameters.ClassStyle &= ~0x20000;
            parameters.Parent = IntPtr.Zero;
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x21) // WM_MOUSEACTIVATE
        {
            message.Result = new IntPtr(3); // MA_NOACTIVATE
            return;
        }
        base.WndProc(ref message);
    }

    internal void RaiseWithoutActivation() => SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x213);

    internal static Rectangle CalculateBounds(Rectangle anchor, Rectangle area, MetricDetailContent content, float factor)
    {
        if (anchor.IsEmpty || !area.IntersectsWith(anchor) || !float.IsFinite(factor) || factor <= 0)
            return Rectangle.Empty;

        var margin = (int)Math.Ceiling(6 * factor);
        var gap = (int)Math.Ceiling(2 * factor);
        var width = Math.Min((int)Math.Ceiling(364 * factor), area.Width - 2 * margin);
        var height = (int)Math.Ceiling((content.Kind == MetricDetailKind.Usage
            ? 222 : 135 + 53 * content.Quotas.Count) * factor) + 2 * PopupChrome.Inset(factor);
        if (width < 270 * factor) return Rectangle.Empty;

        var x = Math.Clamp(anchor.Left - PopupChrome.Inset(factor), area.Left + margin, area.Right - margin - width);
        var y = anchor.Bottom + gap;
        if (y + height > area.Bottom - margin) y = anchor.Top - gap - height;
        return y < area.Top + margin ? Rectangle.Empty : new Rectangle(x, y, width, height);
    }

    internal void UpdateContent(MetricDetailContent content, OverlayThemePalette palette, float factor)
    {
        if (_content is { } current && _palette == palette && _factor == factor &&
            content.Quotas.SequenceEqual(current.Quotas) && (content with { Quotas = current.Quotas }) == current)
            return;

        _content = content;
        _palette = palette;
        _factor = factor;
        AccessibleName = content.Kind == MetricDetailKind.Usage ? "会话 Token 用量" : "上下文与账号额度";
        AccessibleDescription = content.Kind == MetricDetailKind.Usage
            ? $"总 Token {content.Total}，输入 {content.Input}，输出 {content.Output}，缓存命中 {Percent(content.CachePercent)}，" +
                $"缓存读取 {content.Cached}，未缓存输入 {content.Uncached}。"
            : $"上下文占用 {Percent(content.ContextPercent)}，{content.ContextTokens} Token。账号额度剩余。" +
                string.Join("。", content.Quotas.Select(quota => $"{quota.Label} {Percent(quota.RemainingPercent)}，{quota.ResetText}"));
        MarkDirty();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); MarkDirty(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) RefreshSurface(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); MarkDirty(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) => RefreshSurface();

    private void MarkDirty()
    {
        _dirty = true;
        if (Visible) RefreshSurface();
    }

    private void RefreshSurface()
    {
        if (!_dirty || !IsHandleCreated || _content is null || Width < 1 || Height < 1) return;
        using var bitmap = RenderPreview();
        if (AlphaPopupSurface.Upload(this, bitmap)) _dirty = false;
    }

    internal Bitmap RenderPreview()
    {
        var bitmap = AlphaPopupSurface.Bitmap(Size);
        using var graphics = Graphics.FromImage(bitmap);
        PopupChrome.Draw(graphics, Size, _palette, _factor);
        if (_content is { } content) DrawContent(graphics, content);
        return bitmap;
    }

    private void DrawContent(Graphics graphics, MetricDetailContent content)
    {
        graphics.ScaleTransform(_factor, _factor);
        var width = (Width - 2 * PopupChrome.Inset(_factor)) / _factor;
        const float pad = 16;
        var span = width - 2 * pad;
        var column = (span - 16) / 2;
        var second = pad + column + 16;
        using var title = new Font("Segoe UI Semibold", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var normal = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        using var large = new Font("Segoe UI Semibold", 25, FontStyle.Regular, GraphicsUnit.Pixel);
        using var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        using var right = (StringFormat)left.Clone();
        right.Alignment = StringAlignment.Far;
        using var divider = new Pen(Color.FromArgb(30, _palette.Value), 1 / _factor);

        void Text(string text, Font font, Color color, float x, float y, float w, float h, bool alignRight = false)
        {
            using var brush = new SolidBrush(color);
            graphics.DrawString(text, font, brush, new RectangleF(x, y, w, h), alignRight ? right : left);
        }

        void Rule(float y) => graphics.DrawLine(divider, pad, y, width - pad, y);

        void Meter(float y, double? percent, Color color)
        {
            var track = new RectangleF(pad, y, span, 5);
            using var shape = PopupChrome.Rounded(track, 2.5f);
            using var background = new SolidBrush(Color.FromArgb(27, _palette.Value));
            graphics.FillPath(background, shape);
            if (percent is not > 0) return;
            var fill = track with { Width = (float)(track.Width * Math.Clamp(percent.Value, 0, 100) / 100) };
            using var fillShape = PopupChrome.Rounded(fill, 2.5f);
            using var brush = new SolidBrush(color);
            graphics.FillPath(brush, fillShape);
        }

        void Stat(string label, string value, float x, float y)
        {
            Text(label, small, _palette.Label, x, y, column, 17);
            Text(value, title, _palette.Value, x, y + 17, column, 19);
        }

        if (content.Kind == MetricDetailKind.Usage)
        {
            Text("会话 Token 用量", title, _palette.Value, pad, 10, span, 22);
            Text("总 Token", small, _palette.Label, pad, 40, column, 17);
            Text("缓存命中率", small, _palette.Label, second, 40, column, 17);
            // Keep exact totals readable when they need more room than the headline type allows.
            Text(content.Total, content.Total.Length > 11 ? title : large, _palette.Value, pad, 57, column, 35);
            Text(Percent(content.CachePercent), large, content.CachePercent is null ? _palette.Label : _palette.Accent,
                second, 57, column, 35);
            Meter(100, content.CachePercent, _palette.Accent);
            Rule(120);
            Stat("输入", content.Input, pad, 132);
            Stat("输出", content.Output, second, 132);
            Stat("缓存读取", content.Cached, pad, 176);
            Stat("未缓存输入", content.Uncached, second, 176);
            return;
        }

        Text("上下文占用", title, _palette.Value, pad, 10, span, 22);
        var contextColor = content.ContextPercent is { } used
            ? PopupChrome.MeterColor(_palette, used, remaining: false) : _palette.Label;
        Text(Percent(content.ContextPercent), large, contextColor, pad, 35, 100, 38);
        Text(content.ContextPercent is null ? "容量未知" : content.ContextTokens + " tok", small, _palette.Label,
            pad + 100, 37, span - 100, 35, alignRight: true);
        Meter(82, content.ContextPercent, contextColor);
        Rule(101);
        Text("账号额度剩余", title, _palette.Value, pad, 107, span, 22);
        for (var index = 0; index < content.Quotas.Count; index++)
        {
            var quota = content.Quotas[index];
            var y = 134 + index * 53;
            var color = quota.RemainingPercent is { } remaining
                ? PopupChrome.MeterColor(_palette, remaining, remaining: true) : _palette.Label;
            Text(quota.Label, normal, _palette.Value, pad, y, span - 64, 18);
            Text(Percent(quota.RemainingPercent), title, color, width - pad - 64, y, 64, 18, alignRight: true);
            Meter(y + 20, quota.RemainingPercent, color);
            Text(quota.ResetText, small, _palette.Label, pad, y + 27, span, 18);
        }
    }

    private static string Percent(double? value) => MetricDetailContent.FormatPercent(value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
