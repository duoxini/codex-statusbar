namespace CodexStatusbar;

internal static class HeaderRecoveryTests
{
    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var results = new List<(string Name, bool Passed)>();
        void Check(string name, bool passed) => results.Add((name, passed));

        // Successful narrow cache reads happen every 100 ms. They must not postpone discovery
        // of a changed full tree, however often their short presentation lease is renewed.
        long lastDiscovery=0;var discoveries=new List<long>();
        for(long now=100;now<=3500;now+=100)
            if(HeaderRefreshPolicy.StructureAuditDue(now-lastDiscovery))
            {lastDiscovery=now;discoveries.Add(now);}
        Check("continuously readable narrow cache still receives bounded full discoveries",
            discoveries.SequenceEqual(new long[]{1000,2000,3000}));
        Check("failed discovery does not defer a due structural retry",HeaderRefreshPolicy.StructureAuditDue(1100)
            &&HeaderRefreshPolicy.StructureAuditDue(1200));

        foreach (var dpi in new uint[] { 96, 120, 144, 192 })
        {
            const int scale = 100;
            var reserve = ManualAttachmentRules.DipToPixels(16, dpi);
            var widths = new[] { 400d, 398d, 394d, 370d, 200d, 100d };
            var widest = OverlayLayoutCalculator.GetCapsuleSizeForText(widths[0], dpi, scale).Width;
            var laneWidth = widest + reserve / 2;
            var candidateMargins = Enumerable.Range(0, 4)
                .Select(index => laneWidth - OverlayLayoutCalculator.GetCapsuleSizeForText(widths[index], dpi, scale).Width)
                .ToArray();

            Check($"multi-tier setup reaches tier 3 after tiers 0-2 miss the reserve at {dpi} DPI",
                candidateMargins.Take(3).All(margin => margin < reserve)
                && candidateMargins[3] >= reserve);
            Check($"multi-tier recovery leaves speed-only tier 5 for tier 3 at {dpi} DPI",
                HeaderRefreshPolicy.StableVariant(0, 5, widths, laneWidth, dpi, scale) == 3);

            var closeWidths = new[] { 400d, 400d, 400d, 400d, 400d, 100d };
            var closeWidest = OverlayLayoutCalculator.GetCapsuleSizeForText(closeWidths[0], dpi, scale).Width;
            var closeLane = closeWidest + reserve / 2;
            var allUpgradeMargins = Enumerable.Range(0, 5)
                .Select(index => closeLane - OverlayLayoutCalculator.GetCapsuleSizeForText(closeWidths[index], dpi, scale).Width);
            Check($"all upgrade tiers below the reserve keep the current tier at {dpi} DPI",
                allUpgradeMargins.All(margin => margin < reserve)
                && HeaderRefreshPolicy.StableVariant(0, 5, closeWidths, closeLane, dpi, scale) == 5);

            var narrowFit = OverlayLayoutCalculator.GetCapsuleSizeForText(widths[2], dpi, scale).Width;
            Check($"narrowing immediately selects the fitted tier at {dpi} DPI",
                HeaderRefreshPolicy.StableVariant(2, 0, widths, narrowFit, dpi, scale) == 2);
            var nonMonotone=new[]{100d,300d,250d};
            var changedLane=OverlayLayoutCalculator.GetCapsuleSizeForText(110,dpi,scale).Width;
            Check($"an old tier that no longer fits cannot be retained at {dpi} DPI",
                HeaderRefreshPolicy.StableVariant(0,2,nonMonotone,changedLane,dpi,scale)==0);
        }

        return results;
    }
}
