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
        var duplicateA = Thread("duplicate-a", "本地会话连接测试") with { HostId = "local" };
        var duplicateB = Thread("duplicate-b", "本地会话连接测试") with { HostId = "local" };
        var duplicateRows = new[] { duplicateA, duplicateB };
        var duplicateIndex = AutoWindowSessionResolver.BuildTitleIndex(duplicateRows);
        var groupedRows = duplicateRows.GroupBy(candidate => candidate.DisplayName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<StateThreadRecord>)group.ToArray(), StringComparer.Ordinal);
        var followedA = new HashSet<FollowedThreadIdentity> { new("local", duplicateA.Id) };
        Check(checks, "followed thread resolves duplicate display title",
            AutoWindowSessionResolver.TryResolveTitle(duplicateA.DisplayName, duplicateIndex, groupedRows, followedA, out var followedMatch)
            && followedMatch.Id == duplicateA.Id);
        var bothFollowed = new HashSet<FollowedThreadIdentity>
        {
            new("local", duplicateA.Id), new("local", duplicateB.Id)
        };
        Check(checks, "two followed threads with duplicate title remain ambiguous",
            !AutoWindowSessionResolver.TryResolveTitle(duplicateA.DisplayName, duplicateIndex, groupedRows, bothFollowed, out _));
        Check(checks, "unrelated title is not resolved by followed identity",
            !AutoWindowSessionResolver.TryResolveTitle("unrelated title", duplicateIndex, groupedRows, followedA, out _));
        var wrongHost = new HashSet<FollowedThreadIdentity> { new("cloud", duplicateA.Id) };
        Check(checks, "host mismatch does not resolve duplicate title",
            !AutoWindowSessionResolver.TryResolveTitle(duplicateA.DisplayName, duplicateIndex, groupedRows, wrongHost, out _));
        Check(checks, "disconnected empty followed snapshot clears duplicate fallback",
            !AutoWindowSessionResolver.TryResolveTitle(duplicateA.DisplayName, duplicateIndex, groupedRows,
                new HashSet<FollowedThreadIdentity>(), out _));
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
