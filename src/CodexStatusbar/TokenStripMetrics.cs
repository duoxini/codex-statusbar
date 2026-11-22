using System.Drawing.Drawing2D;

namespace CodexStatusbar;

internal sealed partial class TokenStripForm
{
    // Report the actual fitted speed cell, including the case where a narrow layout hides it.
    internal string? CurrentTpsText => _presentation.MetricVariants is { Count: > 0 } variants
        ? variants[Math.Clamp(_capsuleVariantIndex, 0, variants.Count - 1)]
            .FirstOrDefault(m => m.Icon == StripIcon.Speed && !m.ChildAgent && !m.IconOnly)?.Value : null;

    private readonly record struct MetricCell(StripMetric Metric, Rectangle Bounds, Rectangle RateBounds);
    private int _metricCellsVersion = -1;
    private MetricCell[] _metricCells = [];
    private Rectangle _hoveredMetric;

    internal Rectangle ChildAgentScreenBounds() => ToScreen(GetMetricCells().FirstOrDefault(cell => cell.Metric.ChildAgent).Bounds);
    internal Rectangle TpsScreenBounds() => ToScreen(GetMetricCells().FirstOrDefault(cell =>
        cell.Metric.Icon == StripIcon.Speed && !cell.Metric.ChildAgent).Bounds);
    internal Rectangle ChildTpsScreenBounds() => ToScreen(GetMetricCells().FirstOrDefault(cell =>
        cell.Metric.Icon == StripIcon.Speed && cell.Metric.ChildAgent).RateBounds);
    internal Rectangle DetailScreenBounds(StripIcon icon) => ToScreen(GetMetricCells().FirstOrDefault(cell => cell.Metric.Icon == icon).Bounds);
    internal (StripIcon Icon, MetricDetailKind Kind, Rectangle Bounds)? DetailAt(Point screenPoint)
    {
        var local = new Point(screenPoint.X - Left, screenPoint.Y - Top);
        foreach (var cell in GetMetricCells())
        {
            if (!cell.Bounds.Contains(local)) continue;
            return cell.Metric.Icon switch
            {
                StripIcon.Tokens or StripIcon.Input or StripIcon.Output or StripIcon.Cache =>
                    (cell.Metric.Icon, MetricDetailKind.Usage, ToScreen(cell.Bounds)),
                StripIcon.Context or StripIcon.Clock or StripIcon.Calendar =>
                    (cell.Metric.Icon, MetricDetailKind.ContextQuota, ToScreen(cell.Bounds)),
                _ => null
            };
        }
        return null;
    }

    internal void SetHoveredMetric(Rectangle screenBounds)
    {
        var local = screenBounds.IsEmpty ? Rectangle.Empty
            : new Rectangle(screenBounds.X - Left, screenBounds.Y - Top, screenBounds.Width, screenBounds.Height);
        if (_hoveredMetric == local) return;
        _hoveredMetric = local;
        InvalidateSurface();
    }

    private Rectangle ToScreen(Rectangle bounds) => bounds.IsEmpty ? Rectangle.Empty
        : new Rectangle(Left + bounds.X, Top + bounds.Y, bounds.Width, bounds.Height);

    private MetricCell[] GetMetricCells()
    {
        if (CurrentLayout is null || CurrentLayout.State == OverlayVisualState.HiddenForSpace || IsEditMode ||
            _presentation.MetricVariants is not { Count: > 0 } variants)
            return [];
        if (_metricCellsVersion == _presentationVersion) return _metricCells;

        var items = variants[Math.Clamp(_capsuleVariantIndex, 0, variants.Count - 1)];
        using var bitmap = new Bitmap(1, 1);
        bitmap.SetResolution(EffectiveDpi, EffectiveDpi);
        using var graphics = Graphics.FromImage(bitmap);
        ConfigureSurfaceGraphics(graphics);
        using var font = CreateStripFont((float)StripFontPoints);
        using var valueFont = new Font("Segoe UI Semibold", font.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        var factor = (float)(EffectiveDpi / 96d * EffectiveScalePercent / 100d);
        var bounds = CurrentLayout.CapsuleBounds.ToRectangle();
        var cells = new MetricCell[items.Count];
        var index = 0;
        foreach (var run in ArrangeMetricLine(graphics, items, font, valueFont, bounds, factor))
        {
            Rectangle Hit(float start, float end) => Rectangle.Intersect(bounds,
                Rectangle.FromLTRB((int)Math.Floor(start), bounds.Top, (int)Math.Ceiling(end), bounds.Bottom));
            var metric = run.Metric;
            var rate = Rectangle.Empty;
            if (metric.Icon == StripIcon.Speed && metric.ChildAgent && !metric.IconOnly && run.ValueWidth > 0)
            {
                var suffix = metric.Value.IndexOf("  +", StringComparison.Ordinal);
                var width = suffix >= 0 ? MeasureWidth(graphics, metric.Value[..suffix], valueFont) : run.ValueWidth;
                rate = Hit(run.ValueX, run.ValueX + width);
            }
            cells[index++] = new(metric, Hit(run.X, run.ValueX + run.ValueWidth), rate);
        }
        _metricCellsVersion = _presentationVersion;
        return _metricCells = cells;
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
    private static float MetricIconAdvance(StripMetric item, float factor) => item.ShowIcon
        ? (float)Math.Ceiling((item.IconOnly ? 18 : item.AvatarThreadIds is { Count: > 0 } ids
            ? 18 + 8 * (Math.Min(3, ids.Count) - 1) : item.Condensed ? 16 : 18) * factor) : 0;
    private static float MetricLabelGap(StripMetric item, float factor) =>
        item.IconOnly || string.IsNullOrEmpty(item.Label) ? 0 : (float)Math.Ceiling(4 * factor);
    private static float MetricWidth(Graphics graphics, StripMetric item, Font labelFont, Font valueFont, float factor) =>
        MetricIconAdvance(item, factor) + (item.IconOnly ? 0 : MeasureWidth(graphics, item.Label, labelFont)
        + MetricLabelGap(item, factor) + MeasureWidth(graphics, item.Value, valueFont));

    private readonly record struct MetricRun(StripMetric Metric, float X, float LabelX, float LabelWidth,
        float ValueX, float ValueWidth, float Gap);

    private static IEnumerable<MetricRun> ArrangeMetricLine(Graphics graphics, IReadOnlyList<StripMetric> items,
        Font labelFont, Font valueFont, Rectangle bounds, float factor)
    {
        var padding = (float)Math.Ceiling(OverlayLayoutCalculator.CapsulePaddingXDip * factor);
        var x = bounds.Left + padding;
        var gap = items.Count > 1 ? ResolveMetricGroupGap(MetricGroupGap(items, factor),
            (bounds.Width - 2 * padding - items.Sum(item => MetricWidth(graphics, item, labelFont, valueFont, factor))) /
            (items.Count - 1), factor) : 0;
        foreach (var item in items)
        {
            var labelX = x + MetricIconAdvance(item, factor);
            var labelWidth = item.IconOnly ? 0 : MeasureWidth(graphics, item.Label, labelFont);
            var valueX = labelX + labelWidth + MetricLabelGap(item, factor);
            var valueWidth = item.IconOnly ? 0 : MeasureWidth(graphics, item.Value, valueFont);
            yield return new(item, x, labelX, labelWidth, valueX, valueWidth, gap);
            x = valueX + valueWidth + gap;
        }
    }

    private void DrawMetricLine(Graphics graphics, IReadOnlyList<StripMetric> items, Font labelFont,
        Rectangle bounds, bool shadow, OverlayRenderMetrics metrics)
    {
        if (items.Count == 0) return;
        var factor = (float)(EffectiveDpi / 96d * EffectiveScalePercent / 100d);
        using var valueFont = new Font("Segoe UI Semibold", labelFont.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        var center = bounds.Top + bounds.Height / 2f;
        if (!_hoveredMetric.IsEmpty)
        {
            var highlight = Rectangle.Intersect(bounds, Rectangle.Inflate(_hoveredMetric, (int)Math.Ceiling(3 * factor), 0));
            if (highlight.Width > 0 && highlight.Height > 4 * factor)
            {
                using var path = PopupChrome.Rounded(RectangleF.Inflate(highlight, 0, -2 * factor), 5 * factor);
                using var fill = new SolidBrush(Color.FromArgb(24, _palette.Accent));
                graphics.FillPath(fill, path);
            }
        }
        using var divider = new Pen(Color.FromArgb(75, _palette.Divider), Math.Max(1, factor));
        var first = true;
        foreach (var run in ArrangeMetricLine(graphics, items, labelFont, valueFont, bounds, factor))
        {
            var item = run.Metric;
            if (!first)
            {
                var dividerX = run.X - run.Gap / 2;
                graphics.DrawLine(divider, dividerX, center - 5 * factor, dividerX, center + 5 * factor);
            }
            first = false;
            var accentIcon = item.Available && (item.Icon == StripIcon.Speed
                || item.Icon == StripIcon.Status && item.Progress == 1);
            var quotaColor = item.Icon is StripIcon.Clock or StripIcon.Calendar && item.Progress is { } remaining
                ? PopupChrome.MeterColor(_palette, remaining, remaining: true) : (Color?)null;
            var iconColor = quotaColor ?? (accentIcon ? _palette.Accent : item.IconOnly ? _palette.Value : _palette.Label);
            var iconX = run.X + (item.IconOnly ? (run.LabelX - run.X - 13 * factor) / 2 : 0);
            if (item.ShowIcon) DrawMetricIcon(graphics, item, iconX, center - 6.5f * factor, 13 * factor, iconColor);
            if (item.IconOnly) continue;
            if (run.LabelWidth > 0)
                DrawAlignedText(graphics, item.Label, labelFont,
                    new Rectangle((int)Math.Round(run.LabelX), bounds.Top, (int)run.LabelWidth + 1, bounds.Height),
                    _palette.Label, TextAlignment.Near, shadow, metrics);
            var valueColor = item.Available ? quotaColor ?? _palette.Value : _palette.Label;
            DrawAlignedText(graphics, item.Value, valueFont,
                new Rectangle((int)Math.Round(run.ValueX), bounds.Top, (int)run.ValueWidth + 1, bounds.Height),
                valueColor, TextAlignment.Near, shadow, metrics);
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
            // When the ring is the only visible label, lift its contrast against the host.
            var description = Color.FromArgb(item.IconOnly ? 205 : 128,
                _palette.Background.GetBrightness() > .5f ? _palette.Value : Color.White);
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
