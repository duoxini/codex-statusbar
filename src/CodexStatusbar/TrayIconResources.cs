using System.Drawing;
using System.Reflection;

namespace CodexStatusbar;

/// <summary>Loads the multi-resolution CodexStatusbar tray icon embedded in the assembly.</summary>
internal static class TrayIconResources
{
    private const string ResourceName = "CodexStatusbar.Assets.CodexStatusbar.ico";

    /// <summary>Returns an independent icon instance suitable for a NotifyIcon.</summary>
    internal static Icon Create()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded tray icon not found: {ResourceName}");
        using Icon source = new(stream);
        return (Icon)source.Clone();
    }
}
