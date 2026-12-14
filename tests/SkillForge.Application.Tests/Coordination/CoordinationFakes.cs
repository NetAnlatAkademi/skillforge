using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Application.Tests.Coordination;

internal sealed class ScriptedProvider(ProviderKind kind) : IAgentProvider
{
    public ConcurrentQueue<AgentInvocation> Invocations { get; } = new();

    public Dictionary<string, ProviderStatus> Statuses { get; } = new(StringComparer.Ordinal);

    public Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> Respond { get; set; } =
        (invocation, _) => Task.FromResult(AgentRunResult.Completed(Scripts.Normal(invocation)));

    public ProviderKind Kind { get; } = kind;

    public Task<ProviderStatus> DiscoverAsync(AgentParticipant participant, ProviderBinding binding, CancellationToken cancellationToken) =>
        Task.FromResult(Statuses.TryGetValue(participant.Name, out var status) ? status : ProviderStatus.Ready("1.0"));

    public Task<AgentRunResult> RunAsync(AgentInvocation invocation, CancellationToken cancellationToken)
    {
        Invocations.Enqueue(invocation);
        return Respond(invocation, cancellationToken);
    }
}

internal static class Scripts
{
    internal const string Range = "check() {\n  if [ \"$1\" -lt 10 ]; then\n    return 0\n  fi\n  return 1\n}\n";
    internal const string Diff = "--- a/range.sh\n+++ b/range.sh\n@@ -2,1 +2,1 @@\n-  if [ \"$1\" -lt 10 ]; then\n+  if [ \"$1\" -le 10 ]; then\n";

    internal static JsonNode Request(AgentInvocation invocation) => JsonNode.Parse(invocation.Prompt)!;

    internal static string Phase(AgentInvocation invocation) => Request(invocation)["phase"]!.GetValue<string>();

    internal static string Normal(AgentInvocation invocation) => Phase(invocation) switch
    {
        "analysis" => Answer(findings: [Finding("range.sh", 2, $"rec from {invocation.Participant.Name}")]),
        "propose" or "revise" => Answer(diff: Diff),
        "review" => Answer(verdict: "approve"),
        _ => Answer(),
    };

    internal static JsonObject Finding(string file, int line, string recommendation, string rationale = "upper bound exclusive") => new()
    {
        ["file"] = file,
        ["line"] = line,
        ["rationale"] = rationale,
        ["recommendation"] = recommendation,
        ["verification"] = "run tests",
    };

    internal static string Answer(JsonObject[]? findings = null, string? diff = null, string verdict = "none", string? objection = null, string? extra = null)
    {
        var node = new JsonObject
        {
            ["findings"] = new JsonArray((findings ?? []).Select(finding => (JsonNode?)finding).ToArray()),
            ["diff"] = diff,
            ["verdict"] = verdict,
            ["objections"] = objection is null ? new JsonArray() : new JsonArray(objection),
        };
        if (extra is not null)
        {
            node["notes"] = extra;
        }

        return node.ToJsonString();
    }
}

internal sealed class MemoryStore : ICoordinationStore
{
    public CoordinationSettings Settings { get; set; } = CoordinationSettings.Default;

    public List<RunLogEntry> Runs { get; } = [];

    public HashSet<string> Applied { get; } = new(StringComparer.Ordinal);

    public string Location => "/state";

    public Task<CoordinationSettings> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Settings);

    public Task SaveAsync(CoordinationSettings settings, CancellationToken cancellationToken)
    {
        Settings = settings;
        return Task.CompletedTask;
    }

    public Task AppendRunAsync(string profile, string projectRoot, RunLogEntry entry, CancellationToken cancellationToken)
    {
        Runs.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RunLogEntry>> ReadRunsAsync(string profile, string projectRoot, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RunLogEntry>>(Runs);

    public Task SaveSummaryAsync(string profile, string projectRoot, string runId, string summaryJson, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<int> PurgeAsync(string profile, string projectRoot, int retentionDays, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(0);

    public Task<int> DeleteAsync(string? profile, string? projectRoot, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<bool> IsAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken) =>
        Task.FromResult(Applied.Contains(runId));

    public Task MarkAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken)
    {
        Applied.Add(runId);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingSandbox : ISandboxRunner
{
    public IReadOnlyDictionary<string, string>? Files { get; private set; }

    public bool Pass { get; set; } = true;

    public Task<TestRunResult> RunTestsAsync(IReadOnlyDictionary<string, string> files, IReadOnlyList<string> testCommand, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Files = files;
        return Task.FromResult(new TestRunResult(true, Pass, Pass ? 0 : 1, Pass ? "ok" : "fail", null));
    }
}

internal sealed class GitStub(string status = "") : IProcessRunner
{
    public ValueTask<ProcessResult?> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<ProcessResult?>(arguments[0] == "rev-parse"
            ? new ProcessResult(0, "abc123", string.Empty)
            : new ProcessResult(0, status, string.Empty));
}

internal sealed class Approver(Func<SharePayload, bool>? decide = null) : IShareApprover
{
    public List<SharePayload> Seen { get; } = [];

    public Task<bool> ApproveAsync(SharePayload payload, CancellationToken cancellationToken)
    {
        lock (Seen)
        {
            Seen.Add(payload);
        }

        return Task.FromResult(decide?.Invoke(payload) ?? true);
    }
}

internal sealed class NullObserver : ICoordinationObserver
{
    public List<string> Stages { get; } = [];

    public void Stage(string stage, string detail)
    {
        lock (Stages)
        {
            Stages.Add($"{stage}: {detail}");
        }
    }
}
