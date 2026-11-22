using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexStatusbar;

internal static class MetricDetailTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 4, 0, 0, TimeSpan.Zero);

    private static TokenSnapshot Sample() => new("preview", "", 2_450_500, 2_438_272, 2_211_805, 12_228,
        2_890, 146_700, 200_000, Now.UtcDateTime, Tps: 128, Model: "gpt-6.1-sol",
        FiveHourRateLimit: new(78.2, 300, Now.AddHours(2).AddMinutes(34).ToUnixTimeSeconds()),
        WeeklyRateLimit: new(34, 10080, Now.AddDays(3).AddHours(5).ToUnixTimeSeconds()));

    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks = new List<(string, bool)>();
        void Check(string title, bool pass) => checks.Add((title, pass));
        var snapshot = Sample();
        var usage = MetricDetailContent.Create(MetricDetailKind.Usage, snapshot, Now);
        var context = MetricDetailContent.Create(MetricDetailKind.ContextQuota, snapshot, Now);
        var unknown = snapshot with { TotalTokens = 0, InputTokens = 0, OutputTokens = 0, CachedInputTokens = 0,
            ContextWindowTokens = 0, WeeklyRateLimit = null, FiveHourRateLimit = null };
        var unknownUsage = MetricDetailContent.Create(MetricDetailKind.Usage, unknown, Now);
        var unknownContext = MetricDetailContent.Create(MetricDetailKind.ContextQuota, unknown, Now);
        Check("usage card preserves exact shared accounting", usage.Total == "2,450,500" && usage.Input == "2,438,272"
            && usage.Output == "12,228" && usage.Uncached == "226,467" && usage.CachePercent == snapshot.CacheHitPercent);
        Check("empty conversation detail does not report zero usage or hit rate", unknownUsage.Total == "—" && unknownUsage.CachePercent is null);
        Check("unknown context and quota remain unavailable", unknownContext.ContextPercent is null
            && unknownContext.Quotas is [{ RemainingPercent: null }]);
        Check("context displays exact capacity and account quotas with countdowns", context.ContextTokens == "146,700 / 200,000"
            && context.Quotas[0].ResetText == "2 小时 34 分钟后重置" && context.Quotas[1].ResetText == "3 天 5 小时后重置");
        var invalid = MetricDetailContent.Create(MetricDetailKind.ContextQuota, snapshot with
        {
            FiveHourRateLimit = new(8, 600, Now.AddHours(10).ToUnixTimeSeconds()),
            WeeklyRateLimit = new(72, 10080, Now.ToUnixTimeSeconds())
        }, Now);
        Check("quota card omits other windows and never assumes replenishment after reset", invalid.Quotas is
            [{ RemainingPercent: 28, ResetText: "重置时间已过 · 等待更新" }]);

        foreach (var dpi in new uint[] { 96, 120, 144, 192 })
        foreach (var scale in new[] { 75, 100, 125 })
        {
            var factor = dpi / 96f * scale / 100;
            var area = new Rectangle(-2300, -40, 1300, 870);
            var anchor = new Rectangle(area.Right - 115, area.Bottom - 75, 100, 24);
            var card = MetricDetailPopup.CalculateBounds(anchor, area, context, factor);
            Check($"metric card flips above a bottom anchor and fits work area {dpi}/{scale}", !card.IsEmpty
                && area.Contains(card) && card.Bottom <= anchor.Top);
            var icons = LayoutStrip(snapshot, area, dpi, scale, 92);
            using var strip = icons.Form;
            var cache = strip.DetailScreenBounds(StripIcon.Cache);
            var ctx = strip.DetailScreenBounds(StripIcon.Context);
            Check($"narrow strip retains three independent hover icons {dpi}/{scale}", icons.Fits && strip.CurrentTpsText is null
                && strip.Bounds.Contains(cache) && strip.Bounds.Contains(ctx)
                && !strip.TpsScreenBounds().IsEmpty && !cache.IntersectsWith(ctx)
                && strip.DetailAt(Center(cache))?.Kind == MetricDetailKind.Usage
                && strip.DetailAt(Center(ctx))?.Kind == MetricDetailKind.ContextQuota);
        }

        var offscreen = new Rectangle(-29000, -29000, 1320, 850);
        var fitted = LayoutStrip(snapshot, offscreen, 96, 100, 1050);
        using var native = fitted.Form;
        using var hover = new AgentHoverController(native);
        var palette = OverlayThemePalette.For(OverlayThemeKind.Dark);
        var foreground = GetForegroundWindow();
        var tokenPoint = Center(native.DetailScreenBounds(StripIcon.Tokens));
        var ctxPoint = Center(native.DetailScreenBounds(StripIcon.Context));
        MetricDetailPopup? OpenDetail() => Application.OpenForms.OfType<MetricDetailPopup>().FirstOrDefault(form => form.Visible);
        void SampleAt(Point point, long tick, TokenSnapshot? data = null, bool dismiss = false) =>
            hover.SamplePointer(data ?? snapshot, palette, offscreen, 96, 100, point, tick, dismiss);

        SampleAt(tokenPoint, 0);
        SampleAt(ctxPoint, 200);
        SampleAt(ctxPoint, 449);
        Check("switching a pending metric starts a fresh dwell", OpenDetail() is null);
        SampleAt(ctxPoint, 450);
        var popup = OpenDetail();
        Check("context hover opens a non-activating layered popup", popup?.AccessibleName == "上下文与账号额度"
            && (GetWindowLong(popup.Handle, -20) & 0x08080000) == 0x08080000 && GetForegroundWindow() == foreground);
        SampleAt(tokenPoint, 460);
        Check("warm switching reuses the open popup without a new dwell", popup is not null && ReferenceEquals(popup, OpenDetail())
            && popup.AccessibleName == "会话 Token 用量");
        if (popup is not null) SampleAt(Center(popup.Bounds), 800);
        Check("moving into the card keeps it open", OpenDetail()?.AccessibleName == "会话 Token 用量");
        SampleAt(tokenPoint, 810, dismiss: true);
        SampleAt(tokenPoint, 1200);
        Check("Escape closes the card until the pointer leaves", OpenDetail() is null);
        SampleAt(offscreen.Location, 1210);
        SampleAt(tokenPoint, 1220);
        SampleAt(tokenPoint, 1470);
        Check("hover reopens after an intentional return", OpenDetail() is not null);
        SampleAt(tokenPoint, 1480, snapshot with { ThreadId = "new" });
        Check("switching conversations closes the prior card and discards the warm window", OpenDetail() is null);
        return checks;
    }

    private static Point Center(Rectangle bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    private static (TokenStripForm Form, bool Fits) LayoutStrip(TokenSnapshot snapshot, Rectangle area,
        uint dpi, int scale, int laneWidthDip)
    {
        var strip = new TokenStripForm();
        strip.SetPresentation(OverlayPresentationBuilder.Create(snapshot, DisplayField.Tps, DisplayField.Total, DisplayFieldRules.PrimaryStripMask));
        var desktop = new IntRect(area.X, area.Y, area.Width, area.Height);
        var host = new CodexWindowInfo(new IntPtr(1), desktop, desktop, null, desktop, dpi, default);
        var factor = dpi / 96f * scale / 100;
        var laneWidth = (int)Math.Ceiling(laneWidthDip * factor);
        var laneHeight = (int)Math.Ceiling(24 * factor);
        var layout = TopBarDockTracker.CalculateLayout(host, new(area.X + 30, area.Y + 30, laneWidth, laneHeight),
            strip.MeasureCapsuleWidthsDip(dpi), scale, out var variant);
        if (layout is null) return (strip, false);
        strip.ApplyLayout(layout);
        strip.SetCapsuleVariant(variant);
        return (strip, true);
    }

    internal static void Render(string outputDirectory)
    {
        var area = new Rectangle(0, 0, 2200, 1300);
        var snapshot = Sample();
        foreach (var dpi in new uint[] { 96, 120, 144, 192 })
        foreach (var theme in new[] { OverlayThemeKind.Light, OverlayThemeKind.Dark })
        {
            var palette = OverlayThemePalette.For(theme);
            var factor = dpi / 96f;
            foreach (var kind in Enum.GetValues<MetricDetailKind>())
            foreach (var scenario in new[] { "full", "empty", "weekly" })
            {
                if (scenario == "weekly" && kind == MetricDetailKind.Usage) continue;
                var data = scenario switch
                {
                    "weekly" => snapshot with { FiveHourRateLimit = null, ContextUsedTokens = 184_000 },
                    "empty" => snapshot with { TotalTokens = 0, InputTokens = 0, OutputTokens = 0, CachedInputTokens = 0,
                        ContextWindowTokens = 0, FiveHourRateLimit = null, WeeklyRateLimit = null },
                    _ => snapshot
                };
                var content = MetricDetailContent.Create(kind, data, Now);
                using var popup = new MetricDetailPopup();
                popup.Bounds = MetricDetailPopup.CalculateBounds(new(20, 20, 24, 24), area, content, factor);
                popup.UpdateContent(content, palette, factor);
                using var bitmap = popup.RenderPreview();
                bitmap.Save(Path.Combine(outputDirectory, $"detail-{kind}-{scenario}-{theme}-{dpi}dpi.png"), ImageFormat.Png);
            }

            var fitted = LayoutStrip(snapshot, area, dpi, 100, 92);
            using var icons = fitted.Form;
            if (!fitted.Fits) continue;
            icons.ApplyTheme(palette);
            icons.SetHoveredMetric(icons.DetailScreenBounds(StripIcon.Cache));
            using var strip = icons.RenderSurfaceBitmap(icons.Size, dpi);
            using var background = new Bitmap(strip.Width, strip.Height);
            using var graphics = Graphics.FromImage(background);
            graphics.Clear(palette.Background);
            graphics.DrawImage(strip, new Rectangle(Point.Empty, background.Size));
            background.Save(Path.Combine(outputDirectory, $"strip-icons-{theme}-{dpi}dpi.png"), ImageFormat.Png);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr handle, int index);
}
