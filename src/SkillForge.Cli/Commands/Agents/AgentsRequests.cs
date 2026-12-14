using SkillForge.Domain.Coordination;

namespace SkillForge.Cli.Commands.Agents;

internal sealed record AgentsRunRequest(
    string ProjectRoot,
    string? Profile,
    string Task,
    string AcceptanceCriteria,
    IReadOnlyList<string> Files,
    CoordinationMode Mode,
    IReadOnlyList<string> Roles,
    int TimeoutSeconds,
    int CorrectionRounds,
    bool AllowPartial,
    bool IncludeUncommitted,
    string? ReviewDiffPath,
    IReadOnlyList<string> Approvals,
    bool NonInteractive,
    string? PatchOutput);

internal sealed record AgentsBindRequest(
    string ProjectRoot,
    string Profile,
    IReadOnlyList<string> AllowedFiles,
    IReadOnlyList<string> TestCommand,
    int RetentionDays,
    bool KeepSummary);

internal sealed record AgentsProviderRequest(
    string Profile,
    ProviderKind Provider,
    string? Account,
    string? ConfigDirectory,
    bool Disable);
