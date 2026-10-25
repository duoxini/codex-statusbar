using System.Drawing.Drawing2D;

namespace CodexStatusbar;

// Matches the Desktop context donut's parameters (12-DIP viewbox, 2-DIP stroke,
// current description color, .16 track opacity, round progress cap, -90-degree start).
// Rendered locally so Desktop package paths or frontend module names are not runtime dependencies.
internal static class DesktopContextRing
{
    internal static void Draw(Graphics graphics, RectangleF bounds, double? percent, Color color)
    {
        var scale=bounds.Width/12f;
        var stroke=2*scale;
        var circle=new RectangleF(bounds.X+stroke/2,bounds.Y+stroke/2,
            bounds.Width-stroke,bounds.Height-stroke);
        using var track=new Pen(Color.FromArgb((int)Math.Round(color.A*.16),color),stroke);
        graphics.DrawEllipse(track,circle);
        if(percent is not { } value || !double.IsFinite(value) || value<=0)return;
        using var progress=new Pen(color,stroke){StartCap=LineCap.Round,EndCap=LineCap.Round};
        var sweep=(float)Math.Clamp(value,0,100)*3.6f;
        if(value>=100)graphics.DrawEllipse(progress,circle);
        else graphics.DrawArc(progress,circle,-90,sweep);
    }
}
