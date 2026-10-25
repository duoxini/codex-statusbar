using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexStatusbar;

// Same per-pixel alpha upload used by the strip; popup text, rounded edge and shadow share one
// PArgb surface. No native drop-shadow class or integer window-region clipping is combined with it.
internal static class AlphaPopupSurface
{
    internal static Bitmap Bitmap(Size size)=>new(Math.Max(1,size.Width),Math.Max(1,size.Height),PixelFormat.Format32bppPArgb);
    internal static bool Upload(Form form,Bitmap bitmap)
    {
        var screen=GetDC(IntPtr.Zero);if(screen==IntPtr.Zero)return false;
        var dc=CreateCompatibleDC(screen);var native=bitmap.GetHbitmap(Color.FromArgb(0));var old=SelectObject(dc,native);
        try
        {
            var destination=new Pair{X=form.Left,Y=form.Top};var source=new Pair();
            var size=new Pair{X=bitmap.Width,Y=bitmap.Height};
            var blend=new Blend{Alpha=255,Format=1};
            return UpdateLayeredWindow(form.Handle,screen,ref destination,ref size,dc,ref source,0,ref blend,2);
        }
        finally{SelectObject(dc,old);DeleteObject(native);DeleteDC(dc);ReleaseDC(IntPtr.Zero,screen);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct Pair{public int X,Y;}
    [StructLayout(LayoutKind.Sequential,Pack=1)]private struct Blend{public byte Operation,Flags,Alpha,Format;}
    [DllImport("user32.dll")]private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")]private static extern int ReleaseDC(IntPtr h,IntPtr dc);
    [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr o);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool UpdateLayeredWindow(IntPtr h,IntPtr dc,
        ref Pair dst,ref Pair size,IntPtr srcDc,ref Pair src,int key,ref Blend blend,int flags);
}
