using System.Globalization;
using System.Text;

namespace SkillForge.Application.Coordination;

public sealed record DiffHunk(int OldStart, IReadOnlyList<string> Lines);

public sealed record FilePatch(string Path, IReadOnlyList<DiffHunk> Hunks);

public sealed record DiffParseResult(IReadOnlyList<FilePatch> Files, string? ErrorCode)
{
    public bool IsValid => ErrorCode is null;
}

public sealed record PatchApplication(string? Content, int RemovedLines, int AddedLines, string? ErrorCode);

public static class UnifiedDiff
{
    private static readonly string[] ForbiddenHeaders =
    [
        "rename from", "rename to", "copy from", "copy to", "new file mode", "deleted file mode", "old mode",
        "new mode", "similarity index", "dissimilarity index", "Binary files", "GIT binary patch",
    ];

    public static DiffParseResult Parse(string diff)
    {
        if (string.IsNullOrWhiteSpace(diff))
        {
            return Error("diff.empty");
        }

        var lines = diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var files = new List<FilePatch>();
        string? currentPath = null;
        List<DiffHunk>? hunks = null;
        List<string>? hunkLines = null;
        var hunkStart = 0;
        int oldRemaining = 0, newRemaining = 0;

        void CloseHunk()
        {
            if (hunkLines is not null)
            {
                hunks!.Add(new DiffHunk(hunkStart, hunkLines));
                hunkLines = null;
            }
        }

        void CloseFile()
        {
            CloseHunk();
            if (currentPath is not null)
            {
                files.Add(new FilePatch(currentPath, hunks!));
                currentPath = null;
            }
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];

            if (hunkLines is not null && (oldRemaining > 0 || newRemaining > 0))
            {
                if (line.StartsWith('\\'))
                {
                    continue;
                }

                var marker = line.Length == 0 ? ' ' : line[0];
                var body = line.Length == 0 ? string.Empty : line[1..];
                switch (marker)
                {
                    case ' ':
                        oldRemaining--;
                        newRemaining--;
                        break;
                    case '-':
                        oldRemaining--;
                        break;
                    case '+':
                        newRemaining--;
                        break;
                    default:
                        return Error("diff.malformed-hunk");
                }

                if (oldRemaining < 0 || newRemaining < 0)
                {
                    return Error("diff.hunk-count");
                }

                hunkLines.Add(marker + body);
                continue;
            }

            if (line.StartsWith('\\'))
            {
                continue;
            }

            if (ForbiddenHeaders.Any(header => line.StartsWith(header, StringComparison.Ordinal)))
            {
                return Error("diff.forbidden-header");
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                CloseFile();
                if (index + 1 >= lines.Length || !lines[index + 1].StartsWith("+++ ", StringComparison.Ordinal))
                {
                    return Error("diff.malformed-header");
                }

                var oldPath = HeaderPath(line[4..]);
                var newPath = HeaderPath(lines[index + 1][4..]);
                if (oldPath is null || newPath is null)
                {
                    return Error("diff.create-or-delete");
                }

                if (!string.Equals(oldPath, newPath, StringComparison.Ordinal))
                {
                    return Error("diff.path-mismatch");
                }

                currentPath = oldPath;
                hunks = [];
                index++;
                continue;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                if (currentPath is null)
                {
                    return Error("diff.hunk-without-file");
                }

                CloseHunk();
                if (!TryHunkHeader(line, out hunkStart, out oldRemaining, out newRemaining))
                {
                    return Error("diff.malformed-hunk-header");
                }

                hunkLines = [];
                continue;
            }

            if (line.StartsWith("diff ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Length > 0 && currentPath is not null)
            {
                return Error("diff.unexpected-line");
            }
        }

        if (oldRemaining > 0 || newRemaining > 0)
        {
            return Error("diff.truncated-hunk");
        }

        CloseFile();

        if (files.Count == 0 || files.Any(file => file.Hunks.Count == 0))
        {
            return Error("diff.no-hunks");
        }

        if (files.Select(file => file.Path).Distinct(StringComparer.Ordinal).Count() != files.Count)
        {
            return Error("diff.duplicate-file");
        }

        return new DiffParseResult(files, null);
    }

    public static PatchApplication Apply(string original, FilePatch patch)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(patch);

        var endsWithNewline = original.EndsWith('\n');
        var normalised = original.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = new List<string>(normalised.Split('\n'));
        if (endsWithNewline)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var offset = 0;
        int removed = 0, added = 0;

        foreach (var hunk in patch.Hunks)
        {
            var before = hunk.Lines.Where(line => line[0] is ' ' or '-').Select(line => line[1..]).ToList();
            var after = hunk.Lines.Where(line => line[0] is ' ' or '+').Select(line => line[1..]).ToList();

            var expected = Math.Max(0, hunk.OldStart - 1 + offset);
            var position = Matches(lines, before, expected) ? expected : FindUnique(lines, before);
            if (position < 0)
            {
                return new PatchApplication(null, 0, 0, "patch.context-mismatch");
            }

            lines.RemoveRange(position, before.Count);
            lines.InsertRange(position, after);
            offset += after.Count - before.Count;
            removed += hunk.Lines.Count(line => line[0] == '-');
            added += hunk.Lines.Count(line => line[0] == '+');
        }

        var builder = new StringBuilder(string.Join('\n', lines));
        if (endsWithNewline)
        {
            builder.Append('\n');
        }

        return new PatchApplication(builder.ToString(), removed, added, null);
    }

    private static bool Matches(List<string> lines, List<string> expected, int position)
    {
        if (position + expected.Count > lines.Count)
        {
            return false;
        }

        for (var index = 0; index < expected.Count; index++)
        {
            if (!string.Equals(lines[position + index], expected[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static int FindUnique(List<string> lines, List<string> expected)
    {
        if (expected.Count == 0)
        {
            return -1;
        }

        var found = -1;
        for (var position = 0; position + expected.Count <= lines.Count; position++)
        {
            if (Matches(lines, expected, position))
            {
                if (found >= 0)
                {
                    return -1;
                }

                found = position;
            }
        }

        return found;
    }

    private static string? HeaderPath(string header)
    {
        var path = header.Split('\t')[0].Trim();
        if (path == "/dev/null")
        {
            return null;
        }

        if (path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path;
    }

    private static bool TryHunkHeader(string line, out int oldStart, out int oldCount, out int newCount)
    {
        oldStart = oldCount = newCount = 0;
        var end = line.IndexOf(" @@", 3, StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        var parts = line[3..end].Split(' ');
        return parts.Length == 2
            && parts[0].StartsWith('-')
            && parts[1].StartsWith('+')
            && TryRange(parts[0][1..], out oldStart, out oldCount)
            && TryRange(parts[1][1..], out _, out newCount);
    }

    private static bool TryRange(string range, out int start, out int count)
    {
        count = 1;
        var comma = range.IndexOf(',', StringComparison.Ordinal);
        var startText = comma < 0 ? range : range[..comma];
        if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out start))
        {
            return false;
        }

        return comma < 0 || int.TryParse(range[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }

    private static DiffParseResult Error(string code) => new([], code);
}
