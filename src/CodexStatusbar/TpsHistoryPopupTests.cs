using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexStatusbar;

internal static class TpsHistoryPopupTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);
    private static TpsHistoryPoint[] Samples() =>
        [(new(Now.AddMinutes(-9.5), 32)), (new(Now.AddMinutes(-8.7), 68)),
         (new(Now.AddMinutes(-6.2), 45)), (new(Now.AddMinutes(-5.8), 82)),
         (new(Now.AddMinutes(-2.1), 54)), (new(Now.AddMinutes(-.4), 73))];

    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks = new List<(string, bool)>();
        void Check(string name, bool passed) => checks.Add((name, passed));
        foreach (var dpi in new[] { 96, 144, 192 })
        foreach (var offset in new[] { 0, -2000 })
        {
            var f = dpi / 96f;
            var area = new Rectangle(offset, -100, 1200, 900);
            var anchor = new Rectangle(offset + 1050, 0, 100, 24);
            var rect = TpsHistoryPopup.CalculateBounds(anchor, area, f);
            Check($"history popup outer bounds fit area {dpi}/{offset}", !rect.IsEmpty && area.Contains(rect));
        }
        var above = TpsHistoryPopup.CalculateBounds(new(500, 730, 100, 20), new(0, 0, 1000, 760), 1);
        Check("history popup opens above a bottom anchor", !above.IsEmpty && above.Bottom < 730);
        Check("history popup rejects too-small area", TpsHistoryPopup.CalculateBounds(new(5, 5, 50, 20), new(0, 0, 200, 100), 1).IsEmpty);
        var list = new Rectangle(350, 100, 356, 240);
        var beside = TpsHistoryPopup.CalculateDetailsBounds(list, new(0, 0, 1200, 800), 1);
        Check("row history opens beside list without blocking later TPS rows", !beside.IsEmpty && beside.Left > list.Right);
        var rightList = new Rectangle(800, 100, 356, 240);
        var onLeft = TpsHistoryPopup.CalculateDetailsBounds(rightList, new(0, 0, 1200, 800), 1);
        Check("row history falls back to left when right side is full", !onLeft.IsEmpty && onLeft.Right < rightList.Left);
        var narrow = TpsHistoryPopup.CalculateDetailsBounds(list, new(300, 0, 420, 800), 1);
        Check("narrow host row history never covers the list", narrow.IsEmpty || !narrow.IntersectsWith(list));
        using var popup = new TpsHistoryPopup();
        popup.Bounds = new(0, 0, 380, 260);
        popup.UpdateContent("响应速度", Samples(), OverlayThemePalette.For(OverlayThemeKind.Light), 1, Now);
        Check("latest sampled value is available to accessibility", popup.AccessibleDescription!.Contains("73 tok/s"));
        var point = Samples()[2];
        Check("hover selects actual sample", popup.SampleAt(popup.SampleClientPosition(point)) == point);
        Check("hover away from samples does not invent a value", popup.SampleAt(new Point(20, 20)) is null);
        var segments = TpsHistoryPopup.ConnectedSegments([
            new(Now.AddSeconds(-181), 3), new(Now.AddSeconds(-91), 4),
            new(Now, 5)]);
        Check("samples at 90 seconds connect; gaps over 90 seconds break and preserve a single point",
            segments.Count == 2 && segments[0].Length == 2 && segments[1].Length == 1);
        var foreground = GetForegroundWindow();
        var handle = popup.Handle;
        var style = GetWindowLong(handle, -20);
        Check("history popup has no-activate and layered styles", (style & 0x08000000) != 0 && (style & 0x80000) != 0);
        Check("history popup has no native owner", GetWindow(handle, 4) == IntPtr.Zero);
        Check("history popup rejects mouse activation", SendMessage(handle, 0x21, IntPtr.Zero, IntPtr.Zero) == new IntPtr(3));
        Check("history popup handle preserves foreground", foreground == GetForegroundWindow());
        using var preview = popup.RenderPreview();
        Check("history preview includes transparent shadow margin", preview.GetPixel(0, 0).A == 0 && preview.GetPixel(preview.Width / 2, preview.Height / 2).A > 0);
        return checks;
    }
    internal static int Render(string output)
    {
        Directory.CreateDirectory(output);
        var checks = Evaluate();
        var files = new List<string>();
        foreach (var dpi in new[] { 96, 144, 192 })
        foreach (var theme in new[] { OverlayThemeKind.Light, OverlayThemeKind.Dark })
        foreach (var empty in new[] { false, true })
        {
            var f = dpi / 96f;
            using var popup = new TpsHistoryPopup();
            popup.Bounds = new(0, 0, (int)(380*f), (int)(260*f));
            popup.UpdateContent("响应速度", empty ? [] : Samples(), OverlayThemePalette.For(theme), f, Now);
            var path = Path.Combine(output, $"history-{(empty ? "empty" : "samples")}-{theme}-{dpi}.png");
            using var bitmap = popup.RenderPreview(); bitmap.Save(path, ImageFormat.Png); files.Add(path);
            if (!empty)
            {
                popup.SetPreviewPointer(popup.SampleClientPosition(Samples()[2]));
                var hoverPath = Path.Combine(output, $"history-hover-{theme}-{dpi}.png");
                using var hover = popup.RenderPreview(); hover.Save(hoverPath, ImageFormat.Png); files.Add(hoverPath);
            }
        }
        File.WriteAllText(Path.Combine(output, "tps-history-report.json"), JsonSerializer.Serialize(new {
            Passed = checks.All(c => c.Passed), Checks = checks.Select(c => new { c.Name, c.Passed }), Files = files,
            SyntheticData = true }, new JsonSerializerOptions { WriteIndented = true }));
        return checks.All(c => c.Passed) ? 0 : 1;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint message, IntPtr wParam, IntPtr lParam);
}
