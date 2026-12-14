using SkillForge.Domain.Coordination;

namespace SkillForge.Application.Coordination;

public sealed record CoordinationRequest(
    string ProjectRoot,
    string? ProfileName,
    string Task,
    string AcceptanceCriteria,
    IReadOnlyList<string> Files,
    IReadOnlyList<AgentParticipant>? Participants,
    CoordinationMode Mode,
    TimeSpan AgentTimeout,
    int MaxCorrectionRounds,
    bool AllowPartial,
    bool IncludeUncommitted,
    string? ReviewDiff,
    TimeSpan TestTimeout);

public sealed record ParticipantReport(AgentParticipant Participant, string Status, string? Detail);

public sealed record FindingGroup(string File, int Line, IReadOnlyList<AgentFinding> Findings);

public sealed record CoordinationReport(
    string RunId,
    RunOutcome Outcome,
    string? ErrorCode,
    string? Detail,
    string? ProfileName,
    CoordinationMode Mode,
    string? BaselineVersion,
    IReadOnlyDictionary<string, string> BaselineHashes,
    IReadOnlyList<ParticipantReport> Participants,
    IReadOnlyList<AgentFinding> Findings,
    IReadOnlyList<FindingGroup> Agreements,
    IReadOnlyList<string> OpenObjections,
    IReadOnlyList<string> MissingAgents,
    string? ProposedDiff,
    IReadOnlyList<PatchedFile> PatchedFiles,
    TestRunResult? Tests,
    int CorrectionRounds)
{
    public bool CanApply =>
        Outcome == RunOutcome.Completed
        && Mode == CoordinationMode.Develop
        && PatchedFiles.Count > 0
        && Tests is not { Ran: true, Passed: false };
}
