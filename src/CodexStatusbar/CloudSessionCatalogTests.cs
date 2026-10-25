namespace CodexStatusbar;

internal sealed record CloudSessionCatalogCheck(string Name, bool Passed, string Detail);

internal static class CloudSessionCatalogTests
{
    public static IReadOnlyList<CloudSessionCatalogCheck> Evaluate()
    {
        var checks = new List<CloudSessionCatalogCheck>();
        try
        {
            var valid = CloudSessionCatalog.Parse("""
                [
                  {"id":"11111111-1111-4111-8111-111111111111","name":"Cloud conversation"},
                  {"id":"not-a-uuid","name":"Invalid id"},
                  {"id":"22222222-2222-4222-8222-222222222222","name":"   "},
                  {"id":"11111111-1111-4111-8111-111111111111","name":"Duplicate"},
                  {"id":"33333333-3333-4333-8333-333333333333","name":"Other"}
                ]
                """);
            Check(checks, "only valid UUIDs and non-empty names are imported", valid.Count == 2);
            Check(checks, "duplicate IDs are emitted once", valid.Count(row => row.Id == "11111111-1111-4111-8111-111111111111") == 1);
            Check(checks, "catalog rows carry names but no rollout or token metrics", valid.All(row =>
                row.HostId == "durable"
                && row.RolloutPath is null
                && row.TokensUsed == 0
                && row.RecencyAtMs == 0
                && row.Title == row.Name));
            Check(checks, "name is preserved as title and display name", valid[0].Title == "Cloud conversation"
                && valid[0].Name == "Cloud conversation"
                && valid[0].DisplayName == "Cloud conversation");

            Check(checks, "empty and malformed JSON return an empty catalog",
                CloudSessionCatalog.Parse(string.Empty).Count == 0
                    && CloudSessionCatalog.Parse("{").Count == 0
                    && CloudSessionCatalog.Parse("null").Count == 0);

            Check(checks, "non-array and wrongly typed entries are ignored",
                CloudSessionCatalog.Parse("""
                    {"id":"11111111-1111-4111-8111-111111111111","name":"not an array"}
                    """).Count == 0
                    && CloudSessionCatalog.Parse("""
                    [{"id":42,"name":"wrong type"}]
                    """).Count == 0);
        }
        catch (Exception exception)
        {
            checks.Add(new CloudSessionCatalogCheck(
                "cloud session catalog checks complete", false,
                exception.GetType().Name + ": " + exception.Message));
        }
        return checks;
    }

    private static void Check(ICollection<CloudSessionCatalogCheck> checks, string name, bool passed) =>
        checks.Add(new CloudSessionCatalogCheck(name, passed,
            passed ? string.Empty : "Parsed catalog did not match the expected metadata-only result."));
}
