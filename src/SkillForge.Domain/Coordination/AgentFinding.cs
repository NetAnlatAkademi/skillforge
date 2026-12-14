namespace SkillForge.Domain.Coordination;

public sealed record AgentFinding(
    string Agent,
    string File,
    int Line,
    string Rationale,
    string Recommendation,
    string Verification);

public enum AgentVerdict
{
    None,
    Approve,
    Objection,
}

public sealed record AgentResponse(
    IReadOnlyList<AgentFinding> Findings,
    string? Diff,
    AgentVerdict Verdict,
    IReadOnlyList<string> Objections);
