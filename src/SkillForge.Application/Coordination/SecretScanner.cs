using System.Text.RegularExpressions;

namespace SkillForge.Application.Coordination;

public static class SecretScanner
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex[] Patterns =
    [
        Create(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----"),
        Create(@"\bAKIA[0-9A-Z]{16}\b"),
        Create(@"\bgh[pousr]_[A-Za-z0-9]{30,}\b"),
        Create(@"\bgithub_pat_[A-Za-z0-9_]{30,}\b"),
        Create(@"\bsk-(?:ant-|proj-)?[A-Za-z0-9_\-]{20,}\b"),
        Create(@"\bxox[abprs]-[A-Za-z0-9\-]{10,}\b"),
        Create(@"\bAIza[0-9A-Za-z_\-]{35}\b"),
        Create(@"\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b"),
        Create(@"(?i)\b(?:password|passwd|pwd|secret|api[_\-]?key|access[_\-]?token|auth[_\-]?token|client[_\-]?secret)\b\s*[:=]\s*['""]?[^\s'""]{8,}"),
        Create(@"(?i)\b(?:Authorization|Cookie)\s*:\s*(?:Bearer\s+|Basic\s+)?\S{8,}"),
    ];

    public static bool ContainsSecret(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var pattern in Patterns)
        {
            try
            {
                if (pattern.IsMatch(text))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    private static Regex Create(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, MatchTimeout);
}
