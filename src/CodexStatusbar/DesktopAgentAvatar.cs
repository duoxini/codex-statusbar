using System.Collections.Concurrent;
using System.Drawing.Drawing2D;

namespace CodexStatusbar;

// Desktop 26.1013.4894.0 Codex palette, extracted from its installed SVG resources.
// The conversation ID is the seed, so names, ordering and speed updates never change the avatar.
internal static class DesktopAgentAvatar
{
    internal const int PaletteCount=28;
    private static readonly ConcurrentDictionary<(int Index,bool Dark),Bitmap> Images=new();
    internal static int IndexFor(string seed)
    {
        long hash=0;
        foreach(var codeUnit in seed)hash=(hash*31+codeUnit)%2147483647;
        return (int)(hash%PaletteCount);
    }
    internal static Bitmap Get(string seed,bool dark)=>Images.GetOrAdd((IndexFor(seed),dark),key=>
    {
        var name=$"CodexStatusbar.Assets.DesktopAgentAvatars.avatar-{key.Index:00}-{(key.Dark?"dark":"light")}.png";
        using var stream=typeof(DesktopAgentAvatar).Assembly.GetManifestResourceStream(name)
            ??throw new InvalidOperationException("Desktop avatar resource missing: "+name);
        using var original=new Bitmap(stream);
        return new Bitmap(original);
    });
    internal static void Draw(Graphics graphics,string seed,RectangleF bounds,bool dark)
    {
        var state=graphics.Save();graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(Get(seed,dark),bounds);graphics.Restore(state);
    }
}
