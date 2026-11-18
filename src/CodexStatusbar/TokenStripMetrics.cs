using System.Drawing.Drawing2D;

namespace CodexStatusbar;

internal sealed partial class TokenStripForm
{
    // Report the actual fitted speed cell, including the case where a narrow layout hides it.
    internal string? CurrentTpsText => _presentation.MetricVariants is { Count: > 0 } variants
        ? variants[Math.Clamp(_capsuleVariantIndex, 0, variants.Count - 1)]
            .FirstOrDefault(m => m.Icon == StripIcon.Speed && !m.ChildAgent)?.Value : null;
    private int _childAnchorVersion = -1;
    private Rectangle _childAnchor;
    private int _speedAnchorVersion = -1;
    private Rectangle _speedAnchor;
    // Same font metrics and gap policy as DrawMetricLine, including the current responsive variant.
    internal Rectangle ChildAgentScreenBounds() => MetricScreenBounds(false);
    internal Rectangle TpsScreenBounds() => MetricScreenBounds(true);
    internal Rectangle ChildTpsScreenBounds() => MetricScreenBounds(true, true);
    private Rectangle MetricScreenBounds(bool speed, bool childSpeed = false)
    {
        if (CurrentLayout is null || _presentation.MetricVariants is not { Count: > 0 } variants)
            return Rectangle.Empty;
        if (!speed && _childAnchorVersion == _presentationVersion)
            return _childAnchor.IsEmpty ? Rectangle.Empty : new Rectangle(Left+_childAnchor.X,Top+_childAnchor.Y,_childAnchor.Width,_childAnchor.Height);
        if (speed && !childSpeed && _speedAnchorVersion == _presentationVersion)
            return _speedAnchor.IsEmpty ? Rectangle.Empty : new Rectangle(Left+_speedAnchor.X,Top+_speedAnchor.Y,_speedAnchor.Width,_speedAnchor.Height);
        if (!speed) { _childAnchorVersion = _presentationVersion; _childAnchor = Rectangle.Empty; }
        else if (!childSpeed) { _speedAnchorVersion = _presentationVersion; _speedAnchor = Rectangle.Empty; }
        var items = variants[Math.Clamp(_capsuleVariantIndex, 0, variants.Count - 1)];
        using var bitmap = new Bitmap(1, 1);
        bitmap.SetResolution(EffectiveDpi, EffectiveDpi);
        using var graphics = Graphics.FromImage(bitmap);
        ConfigureSurfaceGraphics(graphics);
        using var font = CreateStripFont((float)StripFontPoints);
        using var valueFont = new Font("Segoe UI Semibold", font.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        var factor = (float)(EffectiveDpi / 96d * EffectiveScalePercent / 100d);
        var bounds = CurrentLayout.CapsuleBounds.ToRectangle();
        var padding = (float)Math.Ceiling(OverlayLayoutCalculator.CapsulePaddingXDip * factor);
        var widths = items.Select(item => MetricWidth(graphics, item, font, valueFont, factor)).ToArray();
        var gap = items.Count > 1 ? ResolveMetricGroupGap(MetricGroupGap(items, factor),
            (bounds.Width - 2 * padding - widths.Sum()) / (items.Count - 1), factor) : 0;
        var x = bounds.Left + padding;
        for (var i = 0; i < items.Count; i++)
        {
            if (speed ? items[i].Icon == StripIcon.Speed && items[i].ChildAgent == childSpeed : items[i].ChildAgent)
            {
                var start = speed ? x + MetricIconAdvance(items[i], factor) + MeasureWidth(graphics, items[i].Label, font) + MetricLabelGap(items[i], factor) : x;
                var end = x + widths[i];
                if (childSpeed && items[i].Value.IndexOf("  +", StringComparison.Ordinal) is var suffix && suffix >= 0)
                    end = start + MeasureWidth(graphics, items[i].Value[..suffix], valueFont);
                var local = Rectangle.Intersect(bounds, Rectangle.FromLTRB((int)Math.Floor(start), bounds.Top,
                    (int)Math.Ceiling(end), bounds.Bottom));
                if (!speed) _childAnchor = local;
                else if (!childSpeed) _speedAnchor = local;
                return new Rectangle(Left + local.X, Top + local.Y, local.Width, local.Height);
            }
            x += widths[i] + gap;
        }
        return Rectangle.Empty;
    }

    // Shared measurement and drawing keep each icon, label and value inside the fitted lane.
    private static double MeasureMetricLine(Graphics graphics, IReadOnlyList<StripMetric> items,
        Font labelFont, float factor)
    {
        using var valueFont = new Font("Segoe UI Semibold", labelFont.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        return items.Sum(item => MetricWidth(graphics, item, labelFont, valueFont, factor))
            + Math.Max(0, items.Count - 1) * MetricGroupGap(items, factor);
    }

    private static float MetricGroupGap(IReadOnlyList<StripMetric> items, float factor) =>
        (float)Math.Ceiling((items.All(item => item.Condensed) ? 10 : 18) * factor);
    internal static float ResolveMetricGroupGap(float naturalGap, float availableGap, float factor) =>
        Math.Clamp(availableGap, naturalGap, Math.Max(naturalGap, (float)Math.Ceiling(26 * factor)));
    private static float MetricIconAdvance(StripMetric item, float factor) =>
        item.ShowIcon ? (float)Math.Ceiling((item.AvatarThreadIds is { Count: >0 } ids
            ? 18+8*(Math.Min(3,ids.Count)-1) : item.Condensed ? 16 : 18) * factor) : 0;
    private static float MetricLabelGap(StripMetric item, float factor) =>
        string.IsNullOrEmpty(item.Label) ? 0 : (float)Math.Ceiling(4 * factor);
    private static float MetricWidth(Graphics graphics, StripMetric item, Font labelFont, Font valueFont, float factor) =>
        MetricIconAdvance(item, factor) + MeasureWidth(graphics, item.Label, labelFont)
        + MetricLabelGap(item, factor) + MeasureWidth(graphics, item.Value, valueFont);

    private void DrawMetricLine(Graphics graphics, IReadOnlyList<StripMetric> items, Font labelFont,
        Rectangle bounds, bool shadow, OverlayRenderMetrics metrics)
    {
        if (items.Count == 0) return;
        var factor = (float)(EffectiveDpi / 96d * EffectiveScalePercent / 100d);
        using var valueFont = new Font("Segoe UI Semibold", labelFont.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        var padding = (float)Math.Ceiling(OverlayLayoutCalculator.CapsulePaddingXDip * factor);
        var widths = items.Select(item => MetricWidth(graphics, item, labelFont, valueFont, factor)).ToArray();
        var center = bounds.Top + bounds.Height / 2f;
        var groupGap = items.Count > 1
            ? ResolveMetricGroupGap(MetricGroupGap(items, factor),
                (bounds.Width - 2 * padding - widths.Sum()) / (items.Count - 1), factor) : 0;
        var x = bounds.Left + padding;
        using var divider = new Pen(Color.FromArgb(75, _palette.Divider), Math.Max(1, factor));
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (index > 0)
            {
                var dividerX = x - groupGap / 2;
                graphics.DrawLine(divider, dividerX, center - 5 * factor, dividerX, center + 5 * factor);
            }
            var accentIcon = item.Available && (item.Icon == StripIcon.Speed
                || item.Icon == StripIcon.Status && item.Progress == 1);
            var iconColor = accentIcon ? _palette.Accent : _palette.Label;
            if (item.ShowIcon) DrawMetricIcon(graphics, item, x, center - 6.5f * factor, 13 * factor, iconColor);
            var labelX = x + MetricIconAdvance(item, factor);
            var labelWidth = MeasureWidth(graphics, item.Label, labelFont);
            DrawAlignedText(graphics, item.Label, labelFont,
                new Rectangle((int)Math.Round(labelX), bounds.Top, labelWidth + 1, bounds.Height),
                _palette.Label, TextAlignment.Near, shadow, metrics);
            var valueX = labelX + labelWidth + MetricLabelGap(item, factor);
            var valueWidth = MeasureWidth(graphics, item.Value, valueFont);
            DrawAlignedText(graphics, item.Value, valueFont,
                new Rectangle((int)Math.Round(valueX), bounds.Top, valueWidth + 1, bounds.Height),
                item.Available && item.Icon is not (StripIcon.Input or StripIcon.Output or StripIcon.Cache)
                    ? _palette.Value : _palette.Label, TextAlignment.Near, shadow, metrics);
            x += MetricWidth(graphics, item, labelFont, valueFont, factor) + groupGap;
        }
    }

    /// <summary>Small monochrome paths, with consistent strokes at every DPI; no emoji fallback.</summary>
    private void DrawMetricIcon(Graphics graphics, StripMetric item, float x, float y, float size, Color color)
    {
        if(item.AvatarThreadIds is {Count:>0} ids)
        {
            for(var i=0;i<Math.Min(3,ids.Count);i++)
                DesktopAgentAvatar.Draw(graphics,ids[i],new(x+i*size*8/13,y,size,size),_palette.Background.GetBrightness()<=.5f);
            return;
        }
        if(item.Icon==StripIcon.Context)
        {
            var nativeSize=size*12/13;var inset=(size-nativeSize)/2;
            // Desktop's standalone description token is 50% foreground (white in dark mode).
            var description=Color.FromArgb(128,_palette.Background.GetBrightness()>.5f?_palette.Value:Color.White);
            DesktopContextRing.Draw(graphics,new(x+inset,y+inset,nativeSize,nativeSize),item.Progress,description);
            return;
        }
        var state = graphics.Save();
        graphics.TranslateTransform(x, y);
        graphics.ScaleTransform(size / 14, size / 14);
        using var pen = new Pen(color, 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        switch (item.Icon)
        {
            case StripIcon.Speed:
                graphics.DrawPolygon(pen, [new PointF(8, 1), new(3, 8), new(6.5f, 8),
                    new(5.5f, 13), new(11, 6), new(7.5f, 6)]);
                break;
            case StripIcon.Tokens:
                graphics.DrawRectangle(pen, 2, 2, 8, 8);
                graphics.DrawLines(pen, [new PointF(5, 12), new(12, 12), new(12, 5)]);
                graphics.DrawLine(pen, 4, 5, 8, 5);
                graphics.DrawLine(pen, 4, 7, 7, 7);
                break;
            case StripIcon.Input:
            case StripIcon.Output:
                var down = item.Icon == StripIcon.Input;
                graphics.DrawLine(pen, 7, 2, 7, 12);
                graphics.DrawLines(pen, down
                    ? [new PointF(3.5f, 8.5f), new(7, 12), new(10.5f, 8.5f)]
                    : [new PointF(3.5f, 5.5f), new(7, 2), new(10.5f, 5.5f)]);
                break;
            case StripIcon.Cache:
                graphics.DrawEllipse(pen, 2, 1.5f, 10, 4);
                graphics.DrawLine(pen, 2, 3.5f, 2, 10.5f);
                graphics.DrawLine(pen, 12, 3.5f, 12, 10.5f);
                graphics.DrawArc(pen, 2, 5, 10, 4, 0, 180);
                graphics.DrawArc(pen, 2, 8.5f, 10, 4, 0, 180);
                break;
            case StripIcon.Clock:
                graphics.DrawEllipse(pen, 1.5f, 1.5f, 11, 11);
                graphics.DrawLines(pen, [new PointF(7, 3.5f), new(7, 7), new(9.5f, 8.5f)]);
                break;
            case StripIcon.Calendar:
                graphics.DrawRectangle(pen, 1.5f, 3, 11, 9.5f);
                graphics.DrawLine(pen, 1.5f, 6, 12.5f, 6);
                graphics.DrawLine(pen, 4.5f, 1.5f, 4.5f, 4);
                graphics.DrawLine(pen, 9.5f, 1.5f, 9.5f, 4);
                graphics.DrawLines(pen, [new PointF(4.5f, 9), new(6, 10.5f), new(9.5f, 7.5f)]);
                break;
            case StripIcon.Status:
                if (item.Progress == 1) graphics.FillEllipse(brush, 4, 4, 6, 6);
                else graphics.DrawEllipse(pen, 4, 4, 6, 6);
                break;
        }
        graphics.Restore(state);
    }
}
