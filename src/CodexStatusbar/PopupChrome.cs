using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CodexStatusbar;

internal static class PopupChrome
{
    internal static int Inset(float factor) => (int)Math.Ceiling(8 * factor);

    internal static void Draw(Graphics graphics, Size size, OverlayThemePalette palette, float factor)
    {
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var inset = Inset(factor);
        var width = Math.Max(1, size.Width - 2 * inset);
        var height = Math.Max(1, size.Height - 2 * inset);
        var radius = 12 * factor;
        var light = palette.Background.GetBrightness() > .5f;
        for (var layer = 6; layer >= 1; layer--)
        {
            var spread = layer * factor;
            var alpha = (int)Math.Round((light ? 10 : 15) * Math.Exp(-layer * layer / 18d));
            using var shadow = Rounded(new(inset - spread, inset + 2 * factor - spread,
                width + 2 * spread, height + 2 * spread), radius + spread);
            using var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            graphics.FillPath(brush, shadow);
        }

        graphics.TranslateTransform(inset, inset);
        using var outline = Rounded(new(.5f, .5f, Math.Max(1, width - 1), Math.Max(1, height - 1)), radius);
        using var surface = new SolidBrush(light ? Color.White : Color.FromArgb(35, 36, 41));
        using var border = new Pen(Color.FromArgb(light ? 30 : 38, palette.Value), Math.Max(1, factor));
        graphics.FillPath(surface, outline);
        graphics.DrawPath(border, outline);
    }

    internal static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    // Remaining quota is high-good while context occupancy is high-warning.
    internal static Color MeterColor(OverlayThemePalette palette, double percent, bool remaining)
    {
        var light = palette.Background.GetBrightness() > .5f;
        var critical = remaining ? percent < 15 : percent >= 90;
        var warning = remaining ? percent < 35 : percent >= 75;
        if (critical) return light ? Color.FromArgb(174, 49, 66) : Color.FromArgb(255, 153, 160);
        if (warning) return light ? Color.FromArgb(133, 83, 7) : Color.FromArgb(244, 193, 108);
        return palette.Accent;
    }
}
