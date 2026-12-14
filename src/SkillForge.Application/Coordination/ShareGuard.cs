using SkillForge.Application.Abstractions;
using SkillForge.Application.Skills;

namespace SkillForge.Application.Coordination;

public sealed record ShareRejection(string Path, string Code);

public sealed record ShareCheck(IReadOnlyList<string> Accepted, IReadOnlyList<ShareRejection> Rejected)
{
    public bool IsClean => Rejected.Count == 0;
}

public sealed class ShareGuard
{
    private static readonly string[] ForbiddenExtensions =
    [
        ".pem", ".key", ".p12", ".pfx", ".crt", ".cer", ".der", ".jks", ".keystore", ".kdbx", ".log", ".env",
        ".asc", ".gpg", ".ovpn", ".ppk",
    ];

    private static readonly string[] ForbiddenNameParts =
    [
        "credential", "secret", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "token", "password", "cookie",
    ];

    private static readonly string[] ForbiddenDirectories = ["logs", "log", "node_modules"];

    private readonly IFileSystem _fileSystem;
    private readonly SkillPathGuard _pathGuard;

    public ShareGuard(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
        _pathGuard = new SkillPathGuard(fileSystem);
    }

    public ShareCheck Check(string projectRoot, IEnumerable<string> requested, IReadOnlyCollection<string> allowList)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(allowList);

        var allowed = new HashSet<string>(allowList.Select(Normalise).OfType<string>(), StringComparer.Ordinal);
        var accepted = new List<string>();
        var rejected = new List<ShareRejection>();

        foreach (var raw in requested.Distinct(StringComparer.Ordinal))
        {
            var code = Classify(projectRoot, raw, allowed, out var normalised);
            if (code is null)
            {
                accepted.Add(normalised!);
            }
            else
            {
                rejected.Add(new ShareRejection(raw, code));
            }
        }

        return new ShareCheck(accepted, rejected);
    }

    public static string? Normalise(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var unified = path.Replace('\\', '/');
        if (unified.StartsWith("./", StringComparison.Ordinal))
        {
            unified = unified[2..];
        }

        return unified;
    }

    private string? Classify(string projectRoot, string raw, HashSet<string> allowed, out string? normalised)
    {
        normalised = Normalise(raw);
        if (normalised is null)
        {
            return "path.invalid";
        }

        if (Path.IsPathRooted(normalised) || normalised.StartsWith('/') || normalised.Contains(':', StringComparison.Ordinal))
        {
            return "path.absolute";
        }

        var segments = normalised.Split('/');
        if (segments.Any(segment => segment is ".." or "." or ""))
        {
            return "path.traversal";
        }

        if (segments.Any(segment => segment.StartsWith('.')))
        {
            return segments.Any(segment => segment.Equals(".git", StringComparison.OrdinalIgnoreCase))
                ? "path.git"
                : "path.hidden";
        }

        if (segments[..^1].Any(segment => ForbiddenDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase)))
        {
            return "path.forbidden-directory";
        }

        var name = segments[^1];
        if (ForbiddenExtensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            || ForbiddenNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase)))
        {
            return "path.sensitive";
        }

        if (!allowed.Contains(normalised))
        {
            return "path.not-allowed";
        }

        var root = _fileSystem.GetFullPath(projectRoot);
        var current = root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (_fileSystem.ResolveLinkTarget(current) is not null)
            {
                return "path.symlink";
            }
        }

        if (!_pathGuard.IsInsideSkillDirectory(root, normalised))
        {
            return "path.outside-root";
        }

        return _fileSystem.FileExists(current) ? null : "path.missing";
    }
}
