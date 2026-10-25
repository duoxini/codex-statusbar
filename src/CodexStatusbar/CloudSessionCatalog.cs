using System.Text.Json;

namespace CodexStatusbar;

/// <summary>Read-only import of durable cloud conversation identities and display names.</summary>
internal static class CloudSessionCatalog
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodexStatusbar",
        "cloud-sessions.json");

    public static IReadOnlyList<StateThreadRecord> Load(string? path = null)
    {
        try
        {
            using var stream = File.OpenRead(path ?? DefaultPath);
            using var document = JsonDocument.Parse(stream, JsonOptions);
            return Parse(document.RootElement);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or ArgumentException
            or NotSupportedException)
        {
            return Array.Empty<StateThreadRecord>();
        }
    }

    /// <summary>Pure parser for the catalog's <c>[{"id":"…","name":"…"}]</c> format.</summary>
    public static IReadOnlyList<StateThreadRecord> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<StateThreadRecord>();
        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return Array.Empty<StateThreadRecord>();
        }
    }

    private static IReadOnlyList<StateThreadRecord> Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
            return Array.Empty<StateThreadRecord>();

        var records = new List<StateThreadRecord>();
        var seen = new HashSet<Guid>();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryGetString(item, "id", out var id)
                || !Guid.TryParseExact(id, "D", out var guid)
                || guid == Guid.Empty
                || !TryGetString(item, "name", out var name)
                || string.IsNullOrWhiteSpace(name)
                || !seen.Add(guid))
            {
                continue;
            }

            records.Add(new StateThreadRecord(
                Id: id,
                Title: name,
                RolloutPath: null,
                TokensUsed: 0,
                RecencyAtMs: 0,
                Name: name,
                HostId: "durable"));
        }
        return records;
    }

    private static bool TryGetString(JsonElement item, string name, out string value)
    {
        value = string.Empty;
        if (!item.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? string.Empty;
        return true;
    }
}
