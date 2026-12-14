namespace SkillForge.Application.Coordination;

public sealed record PatchedFile(string Path, string BaselineSha256, string BaselineContent, string NewContent);

public sealed record PatchValidation(IReadOnlyList<PatchedFile> Files, string? ErrorCode, string? Detail)
{
    public bool IsValid => ErrorCode is null;
}

public static class PatchValidator
{
    public static PatchValidation Validate(string? diff, IReadOnlyDictionary<string, SharedFile> baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);

        if (diff is null)
        {
            return Reject("patch.missing", null);
        }

        if (SecretScanner.ContainsSecret(diff))
        {
            return Reject("patch.secret-suspected", null);
        }

        var parsed = UnifiedDiff.Parse(diff);
        if (!parsed.IsValid)
        {
            return Reject(parsed.ErrorCode!, null);
        }

        var patched = new List<PatchedFile>();
        foreach (var filePatch in parsed.Files)
        {
            var path = ShareGuard.Normalise(filePatch.Path);
            if (path is null || !baseline.TryGetValue(path, out var original))
            {
                return Reject("patch.path-not-allowed", filePatch.Path);
            }

            var application = UnifiedDiff.Apply(original.Content, filePatch);
            if (application.ErrorCode is not null)
            {
                return Reject(application.ErrorCode, path);
            }

            var originalLines = original.Content.Split('\n').Length;
            var netRemoved = application.RemovedLines - application.AddedLines;
            if (application.Content!.Length == 0 || (netRemoved >= 3 && netRemoved * 2 > originalLines))
            {
                return Reject("patch.unexpected-deletion", path);
            }

            if (!string.Equals(application.Content, original.Content, StringComparison.Ordinal))
            {
                patched.Add(new PatchedFile(path, original.Sha256, original.Content, application.Content));
            }
        }

        return patched.Count == 0 ? Reject("patch.no-change", null) : new PatchValidation(patched, null, null);
    }

    private static PatchValidation Reject(string code, string? detail) => new([], code, detail);
}
