namespace CodexStatusbar;

internal sealed record AutoWindowSessionResolverCheck(string Name, bool Passed, string Detail);

/// <summary>Pure title matching checks; these do not create windows or call UI Automation.</summary>
internal static class AutoWindowSessionResolverTests
{
    internal static IReadOnlyList<AutoWindowSessionResolverCheck> Evaluate()
    {
        var checks = new List<AutoWindowSessionResolverCheck>();
        var alpha = Thread("alpha", "确认运行程序并委派执行");
        var beta = Thread("beta", "另一个会话");
        Check(checks, "exact title resolves its unique thread",
            AutoWindowSessionResolver.TryResolveTitle(alpha.Title, [alpha, beta], out var exact)
            && exact.Id == alpha.Id);
        Check(checks, "case or whitespace differences do not match",
            !AutoWindowSessionResolver.TryResolveTitle("确认运行程序并委派执行 ", [alpha], out _));
        Check(checks, "duplicate titles across threads remain unresolved",
            !AutoWindowSessionResolver.TryResolveTitle(alpha.Title, [alpha, Thread("duplicate", alpha.Title!)], out _));
        var named = alpha with { Name = "已命名会话", Title = "最初的用户提示" };
        Check(checks, "display name takes precedence over original prompt title",
            AutoWindowSessionResolver.TryResolveTitle("已命名会话", [named], out var displayName)
            && displayName.Id == named.Id
            && !AutoWindowSessionResolver.TryResolveTitle("最初的用户提示", [named], out _));
        Check(checks, "duplicate metadata rows for one thread remain a unique match",
            AutoWindowSessionResolver.TryResolveTitle(alpha.Title, [alpha, alpha], out var duplicateRecord)
            && duplicateRecord.Id == alpha.Id);
        var sameIdRecords = AutoWindowSessionResolver.BuildTitleIndex([alpha, alpha with { RecencyAtMs = 1 }]);
        Check(checks, "title index keeps duplicate rows for one ID unique",
            AutoWindowSessionResolver.TryResolveTitle(alpha.Title, sameIdRecords, out var indexedDuplicate)
            && indexedDuplicate.Id == alpha.Id);
        var ambiguousIndex = AutoWindowSessionResolver.BuildTitleIndex(
            [alpha, Thread("alpha-copy", alpha.Title!)]);
        Check(checks, "title index marks different IDs with the same name ambiguous",
            !AutoWindowSessionResolver.TryResolveTitle(alpha.Title, ambiguousIndex, out _));
        var renamed = alpha with { Name = "改名后的会话" };
        var renamedIndex = AutoWindowSessionResolver.BuildTitleIndex([renamed, beta]);
        Check(checks, "a rebuilt catalog index invalidates the old name and resolves the new name",
            !AutoWindowSessionResolver.TryResolveTitle(alpha.Title, renamedIndex, out _)
            && AutoWindowSessionResolver.TryResolveTitle("改名后的会话", renamedIndex, out var renamedMatch)
            && renamedMatch.Id == alpha.Id);
        Check(checks, "empty title never selects a candidate",
            !AutoWindowSessionResolver.TryResolveTitle("", [alpha], out _));
        Check(checks, "unknown title never falls back to recency",
            !AutoWindowSessionResolver.TryResolveTitle("not a session", [alpha, beta], out _));
        return checks;
    }

    private static StateThreadRecord Thread(string id, string title) =>
        new(id, title, null, 0, 0);

    private static void Check(List<AutoWindowSessionResolverCheck> checks, string name, bool passed) =>
        checks.Add(new AutoWindowSessionResolverCheck(name, passed,
            passed ? "" : "title resolution did not match expectation"));
}
