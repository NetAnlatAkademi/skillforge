using SkillForge.Domain.Coordination;

namespace SkillForge.Application.Coordination;

public sealed record AgentParticipant(string Name, ProviderKind Kind, AgentRole Role);

public enum ProviderReadiness
{
    Ready,
    NotInstalled,
    Blocked,
}

public sealed record ProviderStatus(ProviderReadiness Readiness, string? Version, string? Reason)
{
    public bool IsReady => Readiness == ProviderReadiness.Ready;

    public static ProviderStatus Ready(string? version) => new(ProviderReadiness.Ready, version, null);

    public static ProviderStatus NotInstalled(string reason) => new(ProviderReadiness.NotInstalled, null, reason);

    public static ProviderStatus Blocked(string reason) => new(ProviderReadiness.Blocked, null, reason);
}

public sealed record AgentInvocation(
    AgentParticipant Participant,
    ProviderBinding Binding,
    string Prompt,
    TimeSpan Timeout,
    int MaxOutputBytes);

public sealed record AgentRunResult(AgentRunStatus Status, string Output, string? ErrorCode)
{
    public static AgentRunResult Completed(string output) => new(AgentRunStatus.Completed, output, null);

    public static AgentRunResult Failure(AgentRunStatus status, string errorCode) => new(status, string.Empty, errorCode);
}

public interface IAgentProvider
{
    ProviderKind Kind { get; }

    Task<ProviderStatus> DiscoverAsync(AgentParticipant participant, ProviderBinding binding, CancellationToken cancellationToken);

    Task<AgentRunResult> RunAsync(AgentInvocation invocation, CancellationToken cancellationToken);
}

public interface IShareApprover
{
    Task<bool> ApproveAsync(SharePayload payload, CancellationToken cancellationToken);
}

public interface ICoordinationObserver
{
    void Stage(string stage, string detail);
}

public enum BoundedProcessStatus
{
    Exited,
    NotStarted,
    TimedOut,
    Cancelled,
    OutputTooLarge,
}

public sealed record BoundedProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    string? StandardInput,
    TimeSpan Timeout,
    int MaxOutputBytes);

public sealed record BoundedProcessResult(
    BoundedProcessStatus Status,
    int ExitCode,
    string StandardOutput,
    string StandardError);

public interface IBoundedProcessRunner
{
    Task<BoundedProcessResult> RunAsync(BoundedProcessRequest request, CancellationToken cancellationToken);
}

public sealed record TestRunResult(bool Ran, bool Passed, int ExitCode, string OutputTail, string? ErrorCode);

public interface ISandboxRunner
{
    Task<TestRunResult> RunTestsAsync(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyList<string> testCommand,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

public sealed record RunLogEntry(
    string RunId,
    DateTimeOffset StartedAt,
    string Status,
    long DurationMilliseconds,
    string? ErrorCode);

public interface ICoordinationStore
{
    string Location { get; }

    Task<CoordinationSettings> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(CoordinationSettings settings, CancellationToken cancellationToken);

    Task AppendRunAsync(string profile, string projectRoot, RunLogEntry entry, CancellationToken cancellationToken);

    Task<IReadOnlyList<RunLogEntry>> ReadRunsAsync(string profile, string projectRoot, CancellationToken cancellationToken);

    Task SaveSummaryAsync(string profile, string projectRoot, string runId, string summaryJson, CancellationToken cancellationToken);

    Task<int> PurgeAsync(string profile, string projectRoot, int retentionDays, DateTimeOffset now, CancellationToken cancellationToken);

    Task<int> DeleteAsync(string? profile, string? projectRoot, CancellationToken cancellationToken);

    Task<bool> IsAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken);

    Task MarkAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken);
}
