using System.Drawing.Drawing2D;

namespace CodexStatusbar;

// The native ToolStrip still supplies menu navigation, input and accessibility. This renderer
// changes only the drawing and spacing of the entries, including the nested drop-downs.
internal sealed class TrayMenuStyle(Func<OverlayThemePalette> getPalette) : ToolStripProfessionalRenderer
{
    internal enum Icon
    {
        Status = 0xe9d2,
        Settings = 0xe713,
        List = 0xea37,
        Hide = 0xe921,
        Show = 0xe922,
        Power = 0xe7e8,
        Refresh = 0xe72c,
        Close = 0xe8bb,
        Color = 0xe790
    }

    private const int CornerRadius = 9;
    private const string IconFont = "Segoe MDL2 Assets";
    private OverlayThemePalette Palette => getPalette();
    private bool IsLight => Palette.Background.GetBrightness() > 0.5f;
    private Color Surface => IsLight ? Color.White : Palette.Background;
    private Color Selection => Color.FromArgb(IsLight ? 20 : 35, Palette.Accent);
    private Color Border => IsLight ? Color.FromArgb(225, 226, 232) : Palette.Divider;

    public void Apply(ToolStripDropDownMenu menu)
    {
        menu.ShowImageMargin = true;
        menu.ShowCheckMargin = false;
        menu.ShowItemToolTips = true;
        menu.Opening += (_, _) => Refresh(menu);
        menu.SizeChanged += (_, _) => UpdateOutline(menu);
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
        {
            if (item.HasDropDownItems && item.DropDown is ToolStripDropDownMenu submenu)
            {
                Apply(submenu);
            }
        }
        Refresh(menu);
    }

    private void Refresh(ToolStripDropDownMenu menu)
    {
        var native = SystemInformation.HighContrast;
        if (native)
        {
            menu.RenderMode = ToolStripRenderMode.System;
        }
        else
        {
            menu.Renderer = this;
        }

        var extraHeight = menu.LogicalToDeviceUnits(5);
        var padding = native ? Padding.Empty : new Padding(0, extraHeight, 0, extraHeight);
        menu.SuspendLayout();
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
        {
            item.Padding = padding;
        }
        menu.ResumeLayout();
        UpdateOutline(menu);
    }

    private static void UpdateOutline(ToolStripDropDownMenu menu)
    {
        if (SystemInformation.HighContrast || menu.Width < 2 || menu.Height < 2)
        {
            menu.Region = null;
            return;
        }

        using var outline = Rounded(menu.ClientRectangle, menu.LogicalToDeviceUnits(CornerRadius));
        menu.Region = new Region(outline);
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill = new SolidBrush(Surface);
        e.Graphics.FillRectangle(fill, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var bounds = e.ToolStrip.ClientRectangle;
        if (bounds.Width <= 1 || bounds.Height <= 1) return;

        PaintSmooth(e.Graphics, () =>
        {
            using var outline = Rounded(new RectangleF(.5f, .5f, bounds.Width - 1, bounds.Height - 1),
                e.ToolStrip.LogicalToDeviceUnits(CornerRadius));
            using var stroke = new Pen(Border);
            e.Graphics.DrawPath(stroke, outline);
        });
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item is not ToolStripMenuItem item || item.Owner is not ToolStripDropDownMenu menu) return;

        var size = item.Size;
        var inset = menu.LogicalToDeviceUnits(5);
        if (item.Enabled && (item.Selected || item.Pressed))
        {
            PaintSmooth(e.Graphics, () =>
            {
                using var highlight = Rounded(new RectangleF(inset, 1, size.Width - 2 * inset, size.Height - 2),
                    menu.LogicalToDeviceUnits(6));
                using var fill = new SolidBrush(Selection);
                e.Graphics.FillPath(fill, highlight);
            });
        }

        if (item.CheckOnClick)
        {
            PaintSmooth(e.Graphics, () => DrawToggle(e.Graphics, item, menu));
        }

        if (item.Tag is Icon icon)
        {
            DrawGlyph(e.Graphics, menu, size, (char)icon, item.Enabled ? Palette.Label : MutedText);
        }
        else if (item.Checked && !item.CheckOnClick)
        {
            DrawGlyph(e.Graphics, menu, size, '\ue73e', Palette.Accent);
        }
    }

    private void DrawToggle(Graphics graphics, ToolStripMenuItem item, ToolStripDropDownMenu menu)
    {
        var scale = menu.DeviceDpi / 96f;
        var width = 24 * scale;
        var height = 14 * scale;
        var bounds = new RectangleF(item.Width - 9 * scale - width, (item.Height - height) / 2, width, height);
        var active = item.Enabled && item.Checked;
        var color = active ? (IsLight ? Palette.Accent : Palette.ProgressStart) : Palette.Label;
        using var track = Rounded(bounds, height / 2);
        if (active)
        {
            using var fill = new SolidBrush(color);
            graphics.FillPath(fill, track);
        }
        else
        {
            using var stroke = new Pen(color, scale);
            graphics.DrawPath(stroke, track);
        }

        var inset = 3 * scale;
        var diameter = height - 2 * inset;
        var knobLeft = item.Checked ? bounds.Right - inset - diameter : bounds.Left + inset;
        using var thumb = new SolidBrush(active ? (IsLight ? Color.White : Surface) : color);
        graphics.FillEllipse(thumb, knobLeft, bounds.Top + inset, diameter, diameter);
    }

    private static void DrawGlyph(Graphics graphics, ToolStripDropDownMenu menu, Size row, char glyph, Color color)
    {
        var size = menu.LogicalToDeviceUnits(14);
        using var font = new Font(IconFont, size, GraphicsUnit.Pixel);
        var bounds = new Rectangle(menu.LogicalToDeviceUnits(5), 0, menu.LogicalToDeviceUnits(24), row.Height);
        TextRenderer.DrawText(graphics, glyph.ToString(), font, bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private Color MutedText => IsLight ? Color.FromArgb(106, 109, 120) : Palette.Label;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Palette.Value : MutedText;
        e.TextRectangle = e.TextRectangle with { Y = (e.Item.Height - e.TextRectangle.Height) / 2 };
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Item is null || e.Item.Owner is not ToolStripDropDownMenu menu) return;

        var scale = menu.DeviceDpi / 96f;
        var x = e.Item.Width - 15 * scale;
        var y = e.Item.Height / 2f;
        var direction = e.Direction == ArrowDirection.Left ? -1 : 1;
        PaintSmooth(e.Graphics, () =>
        {
            using var stroke = new Pen(Palette.Label, 1.4f * scale)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            e.Graphics.DrawLines(stroke,
            [
                new PointF(x - direction * 2 * scale, y - 3.5f * scale),
                new PointF(x + direction * 1.5f * scale, y),
                new PointF(x - direction * 2 * scale, y + 3.5f * scale)
            ]);
        });
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var inset = e.ToolStrip?.LogicalToDeviceUnits(12) ?? 12;
        using var stroke = new Pen(Border);
        e.Graphics.DrawLine(stroke, inset, e.Item.Height / 2, e.Item.Width - inset, e.Item.Height / 2);
    }

    private static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddRoundedRectangle(bounds, new SizeF(diameter, diameter));
        return path;
    }

    private static void PaintSmooth(Graphics graphics, Action action)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            action();
        }
        finally
        {
            graphics.Restore(state);
        }
    }
}
