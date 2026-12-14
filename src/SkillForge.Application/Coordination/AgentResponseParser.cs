using System.Text.Json;
using SkillForge.Domain.Coordination;

namespace SkillForge.Application.Coordination;

public sealed record ParsedResponse(AgentResponse? Response, string? ErrorCode)
{
    public bool IsValid => Response is not null;
}

public static class AgentResponseParser
{
    public const int MaxFindings = 50;
    public const int MaxTextLength = 4000;
    public const int MaxDiffLength = 256 * 1024;
    public const int MaxObjections = 20;

    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 16 };

    public static ParsedResponse Parse(string agent, string raw, IReadOnlyCollection<string> sharedFiles)
    {
        ArgumentNullException.ThrowIfNull(sharedFiles);

        if (string.IsNullOrWhiteSpace(raw))
        {
            return Invalid("output.empty");
        }

        var json = ExtractObject(raw);
        if (json is null)
        {
            return Invalid("output.not-json");
        }

        try
        {
            using var document = JsonDocument.Parse(json, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Invalid("output.not-object");
            }

            foreach (var envelope in (string[])["result", "response"])
            {
                if (!root.TryGetProperty("findings", out _)
                    && root.TryGetProperty(envelope, out var inner)
                    && inner.ValueKind == JsonValueKind.String)
                {
                    return Parse(agent, inner.GetString()!, sharedFiles);
                }
            }

            return Read(agent, root, sharedFiles);
        }
        catch (JsonException)
        {
            return Invalid("output.not-json");
        }
    }

    private static ParsedResponse Read(string agent, JsonElement root, IReadOnlyCollection<string> sharedFiles)
    {
        if (!root.TryGetProperty("findings", out var findingsElement) || findingsElement.ValueKind != JsonValueKind.Array)
        {
            return Invalid("schema.findings");
        }

        if (findingsElement.GetArrayLength() > MaxFindings)
        {
            return Invalid("schema.too-many-findings");
        }

        var findings = new List<AgentFinding>();
        foreach (var item in findingsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryText(item, "file", out var file)
                || !TryText(item, "rationale", out var rationale)
                || !TryText(item, "recommendation", out var recommendation)
                || !TryText(item, "verification", out var verification)
                || !item.TryGetProperty("line", out var lineElement)
                || !lineElement.TryGetInt32(out var line)
                || line < 0)
            {
                return Invalid("schema.finding");
            }

            var normalised = ShareGuard.Normalise(file);
            if (normalised is null || !sharedFiles.Contains(normalised))
            {
                return Invalid("schema.finding-unshared-file");
            }

            findings.Add(new AgentFinding(agent, normalised, line, rationale, recommendation, verification));
        }

        string? diff = null;
        if (root.TryGetProperty("diff", out var diffElement) && diffElement.ValueKind != JsonValueKind.Null)
        {
            if (diffElement.ValueKind != JsonValueKind.String)
            {
                return Invalid("schema.diff");
            }

            diff = diffElement.GetString();
            if (diff is { Length: > MaxDiffLength })
            {
                return Invalid("schema.diff-too-large");
            }

            if (string.IsNullOrWhiteSpace(diff))
            {
                diff = null;
            }
        }

        var verdict = AgentVerdict.None;
        if (root.TryGetProperty("verdict", out var verdictElement) && verdictElement.ValueKind != JsonValueKind.Null)
        {
            verdict = verdictElement.ValueKind == JsonValueKind.String ? verdictElement.GetString() switch
            {
                "approve" => AgentVerdict.Approve,
                "object" => AgentVerdict.Objection,
                "none" => AgentVerdict.None,
                _ => (AgentVerdict)(-1),
            } : (AgentVerdict)(-1);

            if (!Enum.IsDefined(verdict))
            {
                return Invalid("schema.verdict");
            }
        }

        var objections = new List<string>();
        if (root.TryGetProperty("objections", out var objectionsElement) && objectionsElement.ValueKind != JsonValueKind.Null)
        {
            if (objectionsElement.ValueKind != JsonValueKind.Array || objectionsElement.GetArrayLength() > MaxObjections)
            {
                return Invalid("schema.objections");
            }

            foreach (var objection in objectionsElement.EnumerateArray())
            {
                if (objection.ValueKind != JsonValueKind.String || objection.GetString() is not { Length: > 0 and <= MaxTextLength } text)
                {
                    return Invalid("schema.objections");
                }

                objections.Add(text);
            }
        }

        if (verdict == AgentVerdict.Objection && objections.Count == 0)
        {
            return Invalid("schema.objection-without-reason");
        }

        return new ParsedResponse(new AgentResponse(findings, diff, verdict, objections), null);
    }

    private static bool TryText(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString() ?? string.Empty;
        return value.Length is > 0 and <= MaxTextLength;
    }

    private static string? ExtractObject(string raw)
    {
        var start = raw.IndexOf('{', StringComparison.Ordinal);
        var end = raw.LastIndexOf('}');
        return start >= 0 && end > start ? raw[start..(end + 1)] : null;
    }

    private static ParsedResponse Invalid(string code) => new(null, code);
}
