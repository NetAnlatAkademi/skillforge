using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using SkillForge.Application.Abstractions;
using SkillForge.Domain.Coordination;

namespace SkillForge.Application.Coordination;

public sealed class Coordinator
{
    public const int MaxOutputBytes = 1024 * 1024;
    public const int MaxFileBytes = 256 * 1024;

    private readonly Dictionary<ProviderKind, IAgentProvider> _providers;
    private readonly IShareApprover _approver;
    private readonly ICoordinationStore _store;
    private readonly ISandboxRunner _sandbox;
    private readonly IFileSystem _fileSystem;
    private readonly IHashCalculator _hash;
    private readonly IProcessRunner _processes;
    private readonly TimeProvider _time;
    private readonly ShareGuard _guard;

    public Coordinator(
        IEnumerable<IAgentProvider> providers,
        IShareApprover approver,
        ICoordinationStore store,
        ISandboxRunner sandbox,
        IFileSystem fileSystem,
        IHashCalculator hash,
        IProcessRunner processes,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToDictionary(provider => provider.Kind);
        _approver = approver ?? throw new ArgumentNullException(nameof(approver));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _hash = hash ?? throw new ArgumentNullException(nameof(hash));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _guard = new ShareGuard(fileSystem);
    }

    public static IReadOnlyList<AgentParticipant> DefaultParticipants(CoordinationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Kind == ProfileKind.OfflineDemo
            ?
            [
                new AgentParticipant("fake-codex", ProviderKind.Fake, AgentRole.Planner),
                new AgentParticipant("fake-claude", ProviderKind.Fake, AgentRole.Developer),
                new AgentParticipant("fake-gemini", ProviderKind.Fake, AgentRole.Critic),
            ]
            :
            [
                new AgentParticipant("codex", ProviderKind.Codex, AgentRole.Planner),
                new AgentParticipant("claude-code", ProviderKind.ClaudeCode, AgentRole.Developer),
                new AgentParticipant("gemini", ProviderKind.GeminiCli, AgentRole.Critic),
            ];
    }

    public async Task<CoordinationReport> RunAsync(
        CoordinationRequest request,
        ICoordinationObserver observer,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(observer);

        var state = new RunState(Guid.NewGuid().ToString("n")[..12], request.Mode, observer);
        var started = _time.GetUtcNow();

        try
        {
            await ExecuteAsync(request, state, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            state.Stop(RunOutcome.Cancelled, "run.cancelled", null);
        }

        var report = state.ToReport();

        if (state.Binding is not null && state.ProfileName is not null)
        {
            var duration = (long)(_time.GetUtcNow() - started).TotalMilliseconds;
            await _store.AppendRunAsync(
                state.ProfileName,
                state.Binding.ProjectRoot,
                new RunLogEntry(report.RunId, started, report.Outcome.ToString(), duration, report.ErrorCode),
                CancellationToken.None).ConfigureAwait(false);

            await _store.PurgeAsync(
                state.ProfileName,
                state.Binding.ProjectRoot,
                state.Binding.RetentionDays,
                _time.GetUtcNow(),
                CancellationToken.None).ConfigureAwait(false);

            if (state.Binding.KeepSummary)
            {
                await _store.SaveSummaryAsync(
                    state.ProfileName,
                    state.Binding.ProjectRoot,
                    report.RunId,
                    Summarise(report),
                    CancellationToken.None).ConfigureAwait(false);
            }
        }

        return report;
    }

    private async Task ExecuteAsync(CoordinationRequest request, RunState state, CancellationToken cancellationToken)
    {
        state.Observer.Stage("setup", "loading local settings");
        var settings = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.Enabled)
        {
            state.Stop(RunOutcome.Blocked, "feature.disabled", "Run 'skillforge agents enable' first.");
            return;
        }

        var root = _fileSystem.GetFullPath(request.ProjectRoot);
        var binding = settings.Projects.FirstOrDefault(project =>
            string.Equals(_fileSystem.GetFullPath(project.ProjectRoot), root, StringComparison.Ordinal));
        if (binding is null)
        {
            state.Stop(RunOutcome.Blocked, "project.unbound", root);
            return;
        }

        if (request.ProfileName is not null && !string.Equals(request.ProfileName, binding.ProfileName, StringComparison.Ordinal))
        {
            state.Stop(RunOutcome.Blocked, "profile.mismatch", $"project is bound to '{binding.ProfileName}'");
            return;
        }

        var profile = settings.FindProfile(binding.ProfileName);
        if (profile is null)
        {
            state.Stop(RunOutcome.Blocked, "profile.unknown", binding.ProfileName);
            return;
        }

        state.Binding = binding with { ProjectRoot = root };
        state.ProfileName = profile.Name;

        if (request.MaxCorrectionRounds is < 0 or > 1)
        {
            state.Stop(RunOutcome.Blocked, "request.rounds", "at most one correction round is allowed");
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Task))
        {
            state.Stop(RunOutcome.Blocked, "request.task-missing", null);
            return;
        }

        var participants = request.Participants ?? DefaultParticipants(profile);
        if (participants.Select(participant => participant.Name).Distinct(StringComparer.Ordinal).Count() != participants.Count)
        {
            state.Stop(RunOutcome.Blocked, "request.duplicate-participant", null);
            return;
        }

        state.Observer.Stage("snapshot", "checking files and recording the baseline");
        var check = _guard.Check(root, request.Files, binding.AllowedFiles);
        if (!check.IsClean)
        {
            state.Stop(RunOutcome.Blocked, "share.rejected", string.Join(", ", check.Rejected.Select(item => $"{item.Path}: {item.Code}")));
            return;
        }

        if (check.Accepted.Count == 0)
        {
            state.Stop(RunOutcome.Blocked, "share.no-files", null);
            return;
        }

        state.BaselineVersion = await ReadVersionAsync(root, cancellationToken).ConfigureAwait(false);

        if (!request.IncludeUncommitted
            && await HasUncommittedChangesAsync(root, check.Accepted, cancellationToken).ConfigureAwait(false))
        {
            state.Stop(RunOutcome.Blocked, "worktree.uncommitted", "selected files have uncommitted changes; pass --include-uncommitted to share them");
            return;
        }

        var baseline = new Dictionary<string, SharedFile>(StringComparer.Ordinal);
        foreach (var path in check.Accepted)
        {
            var file = await ReadSharedFileAsync(root, path, cancellationToken).ConfigureAwait(false);
            if (file is null)
            {
                state.Stop(RunOutcome.Blocked, "file.unreadable", path);
                return;
            }

            baseline[path] = file;
        }

        state.Baseline = baseline;

        if (SecretScanner.ContainsSecret(request.Task)
            || SecretScanner.ContainsSecret(request.AcceptanceCriteria)
            || baseline.Values.Any(file => SecretScanner.ContainsSecret(file.Content)))
        {
            state.Stop(RunOutcome.Blocked, "share.secret-suspected", "the task or a selected file looks like it contains a secret");
            return;
        }

        state.Observer.Stage("discovery", "checking providers");
        foreach (var participant in participants)
        {
            var providerBinding = profile.Find(participant.Kind);
            if (providerBinding is null)
            {
                state.Missing(participant, "provider.not-in-profile", $"not enabled in profile '{profile.Name}'; no other profile's account is used");
                continue;
            }

            if (!_providers.TryGetValue(participant.Kind, out var provider))
            {
                state.Missing(participant, "provider.unsupported", null);
                continue;
            }

            var status = await provider.DiscoverAsync(participant, providerBinding, cancellationToken).ConfigureAwait(false);
            if (status.IsReady)
            {
                state.Active.Add(new ActiveAgent(participant, providerBinding, provider));
                state.Report(participant, "ready", status.Version);
            }
            else
            {
                state.Missing(participant, status.Readiness == ProviderReadiness.NotInstalled ? "provider.not-installed" : "provider.blocked", status.Reason);
            }
        }

        if (!EnsureQuorum(request, state))
        {
            return;
        }

        var shared = new HashSet<string>(baseline.Keys, StringComparer.Ordinal);

        if (request.Mode == CoordinationMode.Review)
        {
            await ReviewAsync(request, state, shared, cancellationToken).ConfigureAwait(false);
            return;
        }

        state.Observer.Stage("analysis", $"{state.Active.Count} independent analyses in parallel");
        var analyses = await RunPhaseAsync(
            request,
            state,
            state.Active.ToList(),
            agent => Payload(request, state, agent, "analysis", [], null, []),
            shared,
            cancellationToken).ConfigureAwait(false);
        if (analyses is null)
        {
            return;
        }

        foreach (var (agent, response) in analyses)
        {
            state.Findings.AddRange(response.Findings);
            state.AddObjections(agent, response);
        }

        state.Agreements.AddRange(Group(state.Findings).Where(group =>
            group.Findings.Select(finding => finding.Agent).Distinct(StringComparer.Ordinal).Count() >= 2));

        switch (request.Mode)
        {
            case CoordinationMode.Discuss:
            case CoordinationMode.Consensus:
                state.Complete();
                return;
            case CoordinationMode.Challenge:
                await ChallengeAsync(request, state, analyses, shared, cancellationToken).ConfigureAwait(false);
                return;
            case CoordinationMode.Develop:
                await DevelopAsync(request, state, analyses, shared, cancellationToken).ConfigureAwait(false);
                return;
            default:
                state.Stop(RunOutcome.Blocked, "request.mode", null);
                return;
        }
    }

    private async Task ReviewAsync(CoordinationRequest request, RunState state, HashSet<string> shared, CancellationToken cancellationToken)
    {
        var validation = PatchValidator.Validate(request.ReviewDiff, state.Baseline);
        if (!validation.IsValid)
        {
            state.Stop(RunOutcome.Blocked, "review.diff-rejected", $"{validation.ErrorCode} {validation.Detail}".Trim());
            return;
        }

        state.ProposedDiff = request.ReviewDiff;
        state.Observer.Stage("review", $"{state.Active.Count} independent reviews of the selected diff");
        var reviews = await RunPhaseAsync(
            request,
            state,
            state.Active.ToList(),
            agent => Payload(request, state, agent, "review", [], request.ReviewDiff, []),
            shared,
            cancellationToken).ConfigureAwait(false);
        if (reviews is null)
        {
            return;
        }

        foreach (var (agent, response) in reviews)
        {
            state.Findings.AddRange(response.Findings);
            state.AddObjections(agent, response);
        }

        state.Complete();
    }

    private async Task ChallengeAsync(
        CoordinationRequest request,
        RunState state,
        Dictionary<string, AgentResponse> analyses,
        HashSet<string> shared,
        CancellationToken cancellationToken)
    {
        state.Observer.Stage("challenge", "each agent challenges the others' structured findings");
        var challengers = state.Active.Where(agent => analyses.ContainsKey(agent.Participant.Name)).ToList();
        var responses = await RunPhaseAsync(
            request,
            state,
            challengers,
            agent => Payload(
                request,
                state,
                agent,
                "challenge",
                state.Findings.Where(finding => finding.Agent != agent.Participant.Name).ToList(),
                null,
                []),
            shared,
            cancellationToken).ConfigureAwait(false);
        if (responses is null)
        {
            return;
        }

        foreach (var (agent, response) in responses)
        {
            state.AddObjections(agent, response);
        }

        state.Complete();
    }

    private async Task DevelopAsync(
        CoordinationRequest request,
        RunState state,
        Dictionary<string, AgentResponse> analyses,
        HashSet<string> shared,
        CancellationToken cancellationToken)
    {
        var developer = state.Active.FirstOrDefault(agent =>
            agent.Participant.Role == AgentRole.Developer && analyses.ContainsKey(agent.Participant.Name));
        if (developer is null)
        {
            state.Stop(RunOutcome.Failed, "develop.no-developer", "no available participant has the developer role");
            return;
        }

        var reviewers = state.Active.Where(agent => agent != developer && analyses.ContainsKey(agent.Participant.Name)).ToList();
        var findings = state.Findings.ToList();

        state.Observer.Stage("proposal", $"{developer.Participant.Name} proposes one unified diff");
        var proposal = await RunPhaseAsync(
            request,
            state,
            [developer],
            agent => Payload(request, state, agent, "propose", findings, null, []),
            shared,
            cancellationToken).ConfigureAwait(false);
        if (proposal is null)
        {
            return;
        }

        var diff = proposal[developer.Participant.Name].Diff;
        var validation = ValidateProposal(state, diff);
        if (validation is null)
        {
            return;
        }

        var objections = await ReviewProposalAsync(request, state, reviewers, findings, diff!, shared, cancellationToken).ConfigureAwait(false);
        if (objections is null)
        {
            return;
        }

        if (objections.Count > 0 && request.MaxCorrectionRounds > 0)
        {
            state.CorrectionRounds = 1;
            state.Observer.Stage("revision", $"{developer.Participant.Name} answers {objections.Count} objection(s) in one correction round: {string.Join(" | ", objections)}");
            var revision = await RunPhaseAsync(
                request,
                state,
                [developer],
                agent => Payload(request, state, agent, "revise", findings, diff, objections),
                shared,
                cancellationToken).ConfigureAwait(false);
            if (revision is null)
            {
                return;
            }

            diff = revision[developer.Participant.Name].Diff;
            validation = ValidateProposal(state, diff);
            if (validation is null)
            {
                return;
            }

            objections = await ReviewProposalAsync(request, state, reviewers, findings, diff!, shared, cancellationToken).ConfigureAwait(false);
            if (objections is null)
            {
                return;
            }
        }

        state.OpenObjections.AddRange(objections);
        state.ProposedDiff = diff;

        if (!await BaselineUnchangedAsync(state, cancellationToken).ConfigureAwait(false))
        {
            state.Stop(RunOutcome.Failed, "worktree.changed-during-run", "a selected file changed while the agents were working");
            return;
        }

        state.Observer.Stage("verification", "applying the patch to an isolated copy and running the allowed tests");
        var sandboxFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var sandboxCheck = _guard.Check(state.Binding!.ProjectRoot, state.Binding.AllowedFiles, state.Binding.AllowedFiles);
        foreach (var path in sandboxCheck.Accepted)
        {
            var file = await ReadSharedFileAsync(state.Binding.ProjectRoot, path, cancellationToken).ConfigureAwait(false);
            if (file is not null)
            {
                sandboxFiles[path] = file.Content;
            }
        }

        foreach (var patched in validation.Files)
        {
            sandboxFiles[patched.Path] = patched.NewContent;
        }

        state.Tests = state.Binding.TestCommand.Count == 0
            ? new TestRunResult(false, false, -1, string.Empty, "tests.not-configured")
            : await _sandbox.RunTestsAsync(sandboxFiles, state.Binding.TestCommand, request.TestTimeout, cancellationToken).ConfigureAwait(false);

        state.PatchedFiles.AddRange(validation.Files);
        state.Complete();
    }

    private static PatchValidation? ValidateProposal(RunState state, string? diff)
    {
        var validation = PatchValidator.Validate(diff, state.Baseline);
        if (!validation.IsValid)
        {
            state.ProposedDiff = diff;
            state.Stop(RunOutcome.Failed, "patch.rejected", $"{validation.ErrorCode} {validation.Detail}".Trim());
            return null;
        }

        return validation;
    }

    private async Task<List<string>?> ReviewProposalAsync(
        CoordinationRequest request,
        RunState state,
        List<ActiveAgent> reviewers,
        List<AgentFinding> findings,
        string diff,
        HashSet<string> shared,
        CancellationToken cancellationToken)
    {
        if (reviewers.Count == 0)
        {
            return [];
        }

        state.Observer.Stage("review", $"{reviewers.Count} reviewer(s) examine the proposed diff");
        var reviews = await RunPhaseAsync(
            request,
            state,
            reviewers,
            agent => Payload(request, state, agent, "review", findings, diff, []),
            shared,
            cancellationToken).ConfigureAwait(false);
        if (reviews is null)
        {
            return null;
        }

        var objections = new List<string>();
        foreach (var (agent, response) in reviews)
        {
            if (response.Verdict == AgentVerdict.Objection)
            {
                objections.AddRange(response.Objections.Select(objection => $"{agent}: {objection}"));
            }
        }

        return objections;
    }

    private async Task<Dictionary<string, AgentResponse>?> RunPhaseAsync(
        CoordinationRequest request,
        RunState state,
        List<ActiveAgent> agents,
        Func<ActiveAgent, SharePayload> buildPayload,
        HashSet<string> shared,
        CancellationToken cancellationToken)
    {
        var approved = new List<(ActiveAgent Agent, SharePayload Payload)>();
        foreach (var agent in agents)
        {
            var payload = buildPayload(agent);
            if (payload.ContainsSecret())
            {
                state.Stop(RunOutcome.Blocked, "share.secret-suspected", $"content for {agent.Participant.Name} looks like it contains a secret");
                return null;
            }

            var fingerprint = payload.Fingerprint();
            if (!state.Approved.Contains(fingerprint))
            {
                state.Observer.Stage("approval", $"{agent.Participant.Name} · {payload.Phase} · {fingerprint}");
                if (!await _approver.ApproveAsync(payload, cancellationToken).ConfigureAwait(false))
                {
                    state.Missing(agent.Participant, "share.declined", payload.Phase);
                    continue;
                }

                state.Approved.Add(fingerprint);
            }

            approved.Add((agent, payload));
        }

        var results = new ConcurrentDictionary<string, AgentResponse>(StringComparer.Ordinal);
        await Task.WhenAll(approved.Select(async item =>
        {
            var name = item.Agent.Participant.Name;
            state.Observer.Stage(item.Payload.Phase, $"{name} started");
            var run = await item.Agent.Provider.RunAsync(
                new AgentInvocation(item.Agent.Participant, item.Agent.Binding, item.Payload.ToPrompt(), request.AgentTimeout, MaxOutputBytes),
                cancellationToken).ConfigureAwait(false);

            if (run.Status != AgentRunStatus.Completed)
            {
                state.Missing(item.Agent.Participant, $"agent.{run.Status.ToString().ToLowerInvariant()}", run.ErrorCode);
                return;
            }

            var parsed = AgentResponseParser.Parse(name, run.Output, shared);
            if (!parsed.IsValid)
            {
                state.Missing(item.Agent.Participant, "agent.invalid-output", parsed.ErrorCode);
                return;
            }

            results[name] = parsed.Response!;
            state.Report(item.Agent.Participant, $"{item.Payload.Phase}: done", null);
        })).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (results.Count < agents.Count && !request.AllowPartial)
        {
            state.Stop(RunOutcome.NeedsPartialConsent, "participants.incomplete", "an agent is missing; rerun with --allow-partial to continue without it");
            return null;
        }

        if (results.IsEmpty)
        {
            state.Stop(RunOutcome.Failed, "participants.none", "no agent produced a valid answer");
            return null;
        }

        return new Dictionary<string, AgentResponse>(results, StringComparer.Ordinal);
    }

    private static bool EnsureQuorum(CoordinationRequest request, RunState state)
    {
        if (state.Active.Count == 0)
        {
            state.Stop(RunOutcome.Failed, "participants.none", "no provider is available");
            return false;
        }

        if (state.MissingAgents.Count > 0 && !request.AllowPartial)
        {
            state.Stop(RunOutcome.NeedsPartialConsent, "participants.incomplete", "an agent is missing; rerun with --allow-partial to continue without it");
            return false;
        }

        return true;
    }

    private static SharePayload Payload(
        CoordinationRequest request,
        RunState state,
        ActiveAgent agent,
        string phase,
        IReadOnlyList<AgentFinding> findings,
        string? diff,
        IReadOnlyList<string> objections) =>
        new(
            agent.Participant,
            agent.Binding.AccountId,
            phase,
            request.Task,
            request.AcceptanceCriteria,
            state.Baseline.Values.OrderBy(file => file.Path, StringComparer.Ordinal).ToList(),
            findings,
            diff,
            objections);

    private static IEnumerable<FindingGroup> Group(IEnumerable<AgentFinding> findings) =>
        findings
            .GroupBy(finding => (finding.File, finding.Line))
            .OrderBy(group => group.Key.File, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Line)
            .Select(group => new FindingGroup(group.Key.File, group.Key.Line, group.ToList()));

    private async Task<SharedFile?> ReadSharedFileAsync(string root, string path, CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(root, path);
        if (!_fileSystem.FileExists(fullPath) || _fileSystem.GetFileSizeInBytes(fullPath) > MaxFileBytes)
        {
            return null;
        }

        var bytes = await _fileSystem.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return null;
        }

        return new SharedFile(path, _hash.ComputeSha256(bytes), Encoding.UTF8.GetString(bytes));
    }

    private async Task<bool> BaselineUnchangedAsync(RunState state, CancellationToken cancellationToken)
    {
        foreach (var file in state.Baseline.Values)
        {
            var current = await ReadSharedFileAsync(state.Binding!.ProjectRoot, file.Path, cancellationToken).ConfigureAwait(false);
            if (current is null || !string.Equals(current.Sha256, file.Sha256, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<string?> ReadVersionAsync(string root, CancellationToken cancellationToken)
    {
        var result = await _processes.RunAsync("git", ["rev-parse", "HEAD"], root, cancellationToken).ConfigureAwait(false);
        return result is { Succeeded: true } ? result.StandardOutput.Trim() : null;
    }

    private async Task<bool> HasUncommittedChangesAsync(string root, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "status", "--porcelain", "--untracked-files=all", "--" };
        arguments.AddRange(files);
        var result = await _processes.RunAsync("git", arguments, root, cancellationToken).ConfigureAwait(false);
        return result is { Succeeded: true } && result.StandardOutput.Trim().Length > 0;
    }

    private static string Summarise(CoordinationReport report) =>
        JsonSerializer.Serialize(new
        {
            runId = report.RunId,
            mode = report.Mode.ToString(),
            outcome = report.Outcome.ToString(),
            errorCode = report.ErrorCode,
            participants = report.Participants.Select(participant => new { name = participant.Participant.Name, status = participant.Status }),
            findings = report.Findings.Count,
            agreements = report.Agreements.Count,
            openObjections = report.OpenObjections.Count,
            changedFiles = report.PatchedFiles.Count,
            testsPassed = report.Tests?.Passed,
        });

    private sealed record ActiveAgent(AgentParticipant Participant, ProviderBinding Binding, IAgentProvider Provider);

    private sealed class RunState(string runId, CoordinationMode mode, ICoordinationObserver observer)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, ParticipantReport> _participants = new(StringComparer.Ordinal);
        private RunOutcome? _outcome;
        private string? _errorCode;
        private string? _detail;

        public ICoordinationObserver Observer { get; } = observer;

        public ProjectBinding? Binding { get; set; }

        public string? ProfileName { get; set; }

        public string? BaselineVersion { get; set; }

        public IReadOnlyDictionary<string, SharedFile> Baseline { get; set; } = new Dictionary<string, SharedFile>();

        public List<ActiveAgent> Active { get; } = [];

        public HashSet<string> Approved { get; } = new(StringComparer.Ordinal);

        public List<AgentFinding> Findings { get; } = [];

        public List<FindingGroup> Agreements { get; } = [];

        public List<string> OpenObjections { get; } = [];

        public List<string> MissingAgents { get; } = [];

        public List<PatchedFile> PatchedFiles { get; } = [];

        public string? ProposedDiff { get; set; }

        public TestRunResult? Tests { get; set; }

        public int CorrectionRounds { get; set; }

        public void Report(AgentParticipant participant, string status, string? detail)
        {
            lock (_gate)
            {
                _participants[participant.Name] = new ParticipantReport(participant, status, detail);
            }
        }

        public void Missing(AgentParticipant participant, string status, string? detail)
        {
            lock (_gate)
            {
                _participants[participant.Name] = new ParticipantReport(participant, status, detail);
                if (!MissingAgents.Contains(participant.Name))
                {
                    MissingAgents.Add(participant.Name);
                }

                Active.RemoveAll(agent => agent.Participant.Name == participant.Name);
            }

            Observer.Stage("missing", $"{participant.Name}: {status} {detail}".Trim());
        }

        public void AddObjections(string agent, AgentResponse response)
        {
            if (response.Verdict == AgentVerdict.Objection)
            {
                OpenObjections.AddRange(response.Objections.Select(objection => $"{agent}: {objection}"));
            }
        }

        public void Stop(RunOutcome outcome, string code, string? detail)
        {
            _outcome ??= outcome;
            _errorCode ??= code;
            _detail ??= detail;
            Observer.Stage("stopped", $"{code} {detail}".Trim());
        }

        public void Complete()
        {
            _outcome ??= RunOutcome.Completed;
            Observer.Stage("done", _outcome.ToString()!);
        }

        public CoordinationReport ToReport() =>
            new(
                runId,
                _outcome ?? RunOutcome.Failed,
                _errorCode,
                _detail,
                ProfileName,
                mode,
                BaselineVersion,
                Baseline.ToDictionary(pair => pair.Key, pair => pair.Value.Sha256, StringComparer.Ordinal),
                _participants.Values.OrderBy(item => item.Participant.Name, StringComparer.Ordinal).ToList(),
                Findings.ToList(),
                Agreements.ToList(),
                OpenObjections.ToList(),
                MissingAgents.ToList(),
                ProposedDiff,
                PatchedFiles.ToList(),
                Tests,
                CorrectionRounds);
    }
}
