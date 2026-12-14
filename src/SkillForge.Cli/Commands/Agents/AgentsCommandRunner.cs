using System.Text;
using System.Text.RegularExpressions;
using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Cli.Commands.Agents;

internal sealed record AgentsConsole(TextWriter Out, TextReader In, bool Interactive)
{
    internal static AgentsConsole System() => new(Console.Out, Console.In, !Console.IsInputRedirected);
}

internal sealed partial class AgentsCommandRunner
{
    private readonly ICoordinationStore _store;
    private readonly IEnumerable<IAgentProvider> _providers;
    private readonly ISandboxRunner _sandbox;
    private readonly IFileSystem _fileSystem;
    private readonly IHashCalculator _hash;
    private readonly IProcessRunner _processes;
    private readonly TimeProvider _time;
    private readonly AgentsConsole _console;

    public AgentsCommandRunner(
        ICoordinationStore store,
        IEnumerable<IAgentProvider> providers,
        ISandboxRunner sandbox,
        IFileSystem fileSystem,
        IHashCalculator hash,
        IProcessRunner processes,
        TimeProvider time,
        AgentsConsole console)
    {
        _store = store;
        _providers = providers;
        _sandbox = sandbox;
        _fileSystem = fileSystem;
        _hash = hash;
        _processes = processes;
        _time = time;
        _console = console;
    }

    private TextWriter Out => _console.Out;

    internal async Task<int> SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        await _store.SaveAsync(settings with { Enabled = enabled }, cancellationToken);
        await Out.WriteLineAsync(enabled
            ? $"Multi-agent coordination enabled. Settings and run records: {_store.Location}\n{ConsoleCoordinationUi.RemoteWarning}"
            : "Multi-agent coordination disabled.");
        return ExitCodes.Success;
    }

    internal async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        await Out.WriteLineAsync($"Enabled: {(settings.Enabled ? "yes" : "no (run 'skillforge agents enable')")}");
        await Out.WriteLineAsync($"Local state: {_store.Location}");
        await Out.WriteLineAsync(ConsoleCoordinationUi.RemoteWarning);
        await Out.WriteLineAsync("Profiles:");
        foreach (var profile in settings.Profiles)
        {
            await Out.WriteLineAsync($"  {profile.Name} ({profile.Kind})");
            foreach (var provider in profile.Providers)
            {
                await Out.WriteLineAsync($"    {ProviderName(provider.Kind)}: account={provider.AccountId ?? "-"} config-dir={provider.ConfigDirectory ?? "-"} {(provider.Enabled ? "enabled" : "disabled")}");
            }
        }

        await Out.WriteLineAsync("Projects:");
        foreach (var project in settings.Projects)
        {
            await Out.WriteLineAsync($"  {project.ProjectRoot} → profile {project.ProfileName}; files: {string.Join(", ", project.AllowedFiles)}; tests: {(project.TestCommand.Count == 0 ? "-" : string.Join(' ', project.TestCommand))}; retention: {project.RetentionDays}d; summaries: {(project.KeepSummary ? "kept" : "off")}");
        }

        return ExitCodes.Success;
    }

    internal async Task<int> AddProfileAsync(string name, ProfileKind kind, CancellationToken cancellationToken)
    {
        if (!ProfileName().IsMatch(name) || name == CoordinationProfile.OfflineDemoName)
        {
            return await FailAsync("Profile names are lower-case letters, digits, '-' and '_', and 'offline-demo' is reserved.");
        }

        if (kind == ProfileKind.OfflineDemo)
        {
            return await FailAsync("Only the built-in 'offline-demo' profile is an offline demo profile.");
        }

        var settings = await _store.LoadAsync(cancellationToken);
        if (settings.FindProfile(name) is not null)
        {
            return await FailAsync($"Profile '{name}' already exists.");
        }

        await _store.SaveAsync(settings with { Profiles = [.. settings.Profiles, new CoordinationProfile(name, kind, [])] }, cancellationToken);
        await Out.WriteLineAsync($"Profile '{name}' ({kind}) added. Add providers with 'skillforge agents profile provider'.");
        return ExitCodes.Success;
    }

    internal async Task<int> SetProviderAsync(AgentsProviderRequest request, CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        var profile = settings.FindProfile(request.Profile);
        if (profile is null)
        {
            return await FailAsync($"Profile '{request.Profile}' does not exist.");
        }

        if (profile.Kind == ProfileKind.OfflineDemo || request.Provider == ProviderKind.Fake)
        {
            return await FailAsync("The offline demo profile has only the fake provider, and the fake provider belongs only to it.");
        }

        if (!request.Disable && (string.IsNullOrWhiteSpace(request.Account) || string.IsNullOrWhiteSpace(request.ConfigDirectory)))
        {
            return await FailAsync("A real provider needs --account (the account or workspace you signed in with) and --config-dir (the provider's own config directory for this profile).");
        }

        var configDirectory = request.ConfigDirectory is null ? null : _fileSystem.GetFullPath(request.ConfigDirectory);
        var providers = profile.Providers.Where(provider => provider.Kind != request.Provider).ToList();
        var existing = profile.Providers.FirstOrDefault(provider => provider.Kind == request.Provider);
        providers.Add(request.Disable
            ? (existing ?? new ProviderBinding(request.Provider, null, null, false)) with { Enabled = false }
            : new ProviderBinding(request.Provider, request.Account, configDirectory, true));

        var updated = profile with { Providers = providers };
        await _store.SaveAsync(settings with { Profiles = settings.Profiles.Select(item => item.Name == profile.Name ? updated : item).ToList() }, cancellationToken);
        await Out.WriteLineAsync(request.Disable
            ? $"{ProviderName(request.Provider)} disabled in profile '{profile.Name}'."
            : $"{ProviderName(request.Provider)} bound to account '{request.Account}' with config directory {configDirectory} in profile '{profile.Name}'. Sign in there with the provider's own login command; SkillForge never reads tokens.");
        return ExitCodes.Success;
    }

    internal async Task<int> BindProjectAsync(AgentsBindRequest request, CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        if (settings.FindProfile(request.Profile) is null)
        {
            return await FailAsync($"Profile '{request.Profile}' does not exist.");
        }

        var root = _fileSystem.GetFullPath(request.ProjectRoot);
        if (!_fileSystem.DirectoryExists(root))
        {
            return await FailAsync($"{root} is not a directory.");
        }

        if (IsUnder(_store.Location, root) || IsUnder(root, _store.Location))
        {
            return await FailAsync("The project and SkillForge's local agent state must not contain each other.");
        }

        var allowed = request.AllowedFiles.Select(ShareGuard.Normalise).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var check = new ShareGuard(_fileSystem).Check(root, allowed, allowed);
        if (!check.IsClean)
        {
            return await FailAsync("These files cannot be allowed: " + string.Join(", ", check.Rejected.Select(item => $"{item.Path} ({item.Code})")));
        }

        var previous = settings.Projects.FirstOrDefault(project => _fileSystem.GetFullPath(project.ProjectRoot) == root);
        var binding = new ProjectBinding(root, request.Profile, allowed, request.TestCommand, Math.Max(0, request.RetentionDays), request.KeepSummary);
        await _store.SaveAsync(settings with { Projects = [.. settings.Projects.Where(project => project != previous), binding] }, cancellationToken);

        if (previous is not null && previous.ProfileName != request.Profile)
        {
            await Out.WriteLineAsync($"Note: this project was bound to '{previous.ProfileName}'. Nothing carries over; every share is approved again.");
        }

        await Out.WriteLineAsync($"{root} is bound to profile '{request.Profile}' with {allowed.Count} allowed file(s).");
        return ExitCodes.Success;
    }

    internal async Task<int> RunAsync(AgentsRunRequest request, CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        var root = _fileSystem.GetFullPath(request.ProjectRoot);
        var binding = settings.Projects.FirstOrDefault(project => _fileSystem.GetFullPath(project.ProjectRoot) == root);
        var profile = settings.FindProfile(request.Profile ?? binding?.ProfileName ?? string.Empty);

        IReadOnlyList<AgentParticipant>? participants = null;
        if (profile is not null)
        {
            participants = Coordinator.DefaultParticipants(profile);
            foreach (var assignment in request.Roles)
            {
                var parts = assignment.Split('=', 2);
                if (parts.Length != 2 || !Enum.TryParse<AgentRole>(parts[1], ignoreCase: true, out var role)
                    || participants.All(participant => participant.Name != parts[0]))
                {
                    return await FailAsync($"--role '{assignment}' must be <participant>=planner|developer|critic, with one of: {string.Join(", ", participants.Select(participant => participant.Name))}.");
                }

                participants = participants.Select(participant => participant.Name == parts[0] ? participant with { Role = role } : participant).ToList();
            }

            await Out.WriteLineAsync($"Active profile: {profile.Name} ({profile.Kind})");
            await Out.WriteLineAsync("Participants: " + string.Join(", ", participants.Select(participant => $"{participant.Name}={participant.Role.ToString().ToLowerInvariant()}")));
        }

        await Out.WriteLineAsync(ConsoleCoordinationUi.RemoteWarning);
        await Out.WriteLineAsync("Press Ctrl+C to cancel; only this run's temporary files are removed.");

        string? reviewDiff = null;
        if (request.ReviewDiffPath is not null)
        {
            if (!_fileSystem.FileExists(request.ReviewDiffPath))
            {
                return await FailAsync($"{request.ReviewDiffPath} does not exist.");
            }

            reviewDiff = await _fileSystem.ReadAllTextAsync(request.ReviewDiffPath, cancellationToken);
        }

        var ui = new ConsoleCoordinationUi(Out, _console.In, _console.Interactive && !request.NonInteractive, request.Approvals);
        var coordinator = new Coordinator(_providers, ui, _store, _sandbox, _fileSystem, _hash, _processes, _time);
        var report = await coordinator.RunAsync(
            new CoordinationRequest(
                root,
                request.Profile,
                request.Task,
                request.AcceptanceCriteria,
                request.Files,
                participants,
                request.Mode,
                TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds)),
                request.CorrectionRounds,
                request.AllowPartial,
                request.IncludeUncommitted,
                reviewDiff,
                TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds))),
            ui,
            cancellationToken);

        await RenderAsync(Out, report);

        if (request.PatchOutput is not null && report.ProposedDiff is not null && report.CanApply)
        {
            await _fileSystem.WriteAllTextAsync(request.PatchOutput, report.ProposedDiff, cancellationToken);
            await Out.WriteLineAsync($"Verified patch written to {request.PatchOutput}.");
        }

        if (report.CanApply)
        {
            if (!ui.Confirm("Apply this patch to the working tree? [y/N] "))
            {
                await Out.WriteLineAsync("Not applied. The working tree is unchanged.");
                return ExitCodes.Success;
            }

            var applied = await new CoordinationApplier(_store, _fileSystem, _hash).ApplyAsync(root, report, CancellationToken.None);
            await Out.WriteLineAsync($"Apply: {applied.Outcome} {applied.Detail}".TrimEnd());
            return applied.Outcome is ApplyOutcome.Applied or ApplyOutcome.AlreadyApplied ? ExitCodes.Success : ExitCodes.ValidationFailed;
        }

        return report.Outcome == RunOutcome.Completed ? ExitCodes.Success : ExitCodes.ValidationFailed;
    }

    internal async Task<int> ListRunsAsync(string projectRoot, string? profile, CancellationToken cancellationToken)
    {
        var settings = await _store.LoadAsync(cancellationToken);
        var root = _fileSystem.GetFullPath(projectRoot);
        var name = profile ?? settings.Projects.FirstOrDefault(project => project.ProjectRoot == root)?.ProfileName;
        if (name is null)
        {
            return await FailAsync("The project is not bound; pass --profile.");
        }

        foreach (var entry in await _store.ReadRunsAsync(name, root, cancellationToken))
        {
            await Out.WriteLineAsync($"{entry.StartedAt:O}  {entry.RunId}  {entry.Status}  {entry.DurationMilliseconds} ms  {entry.ErrorCode ?? "-"}");
        }

        return ExitCodes.Success;
    }

    internal async Task<int> DeleteRunsAsync(string? projectRoot, string? profile, bool all, CancellationToken cancellationToken)
    {
        if (!all && profile is null)
        {
            return await FailAsync("Pass --profile (optionally with a project path) or --all.");
        }

        var removed = await _store.DeleteAsync(
            all ? null : profile,
            all || projectRoot is null ? null : _fileSystem.GetFullPath(projectRoot),
            cancellationToken);
        await Out.WriteLineAsync($"Deleted {removed} local run record file(s).");
        return ExitCodes.Success;
    }

    internal static async Task RenderAsync(TextWriter output, CoordinationReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine();
        builder.AppendLine($"══ Run {report.RunId} · {report.Mode} · {report.Outcome}{(report.ErrorCode is null ? string.Empty : $" · {report.ErrorCode}")} ══");
        if (report.Detail is not null)
        {
            builder.AppendLine(report.Detail);
        }

        builder.AppendLine($"Profile: {report.ProfileName ?? "-"} · baseline: {report.BaselineVersion ?? "(not a git repository)"}");
        foreach (var (path, hash) in report.BaselineHashes)
        {
            builder.AppendLine($"  {path} sha256:{hash[..12]}");
        }

        builder.AppendLine("Participants:");
        foreach (var participant in report.Participants)
        {
            builder.AppendLine($"  {participant.Participant.Name} ({participant.Participant.Role.ToString().ToLowerInvariant()}): {participant.Status}{(participant.Detail is null ? string.Empty : $" — {participant.Detail}")}");
        }

        if (report.MissingAgents.Count > 0)
        {
            builder.AppendLine("Missing agents: " + string.Join(", ", report.MissingAgents));
        }

        if (report.Findings.Count > 0)
        {
            builder.AppendLine("Findings (agent output is untrusted data, shown as text only):");
            foreach (var finding in report.Findings)
            {
                builder.AppendLine($"  {finding.File}:{finding.Line} [{finding.Agent}] {finding.Recommendation}");
                builder.AppendLine($"      why: {finding.Rationale}");
                builder.AppendLine($"      verify: {finding.Verification}");
            }
        }

        foreach (var agreement in report.Agreements)
        {
            builder.AppendLine($"Agreement of {agreement.Findings.Select(finding => finding.Agent).Distinct(StringComparer.Ordinal).Count()} agents at {agreement.File}:{agreement.Line} (a majority opinion, not test evidence)");
        }

        if (report.CorrectionRounds > 0)
        {
            builder.AppendLine($"Correction rounds used: {report.CorrectionRounds}");
        }

        builder.AppendLine(report.OpenObjections.Count == 0 ? "Open objections (conflicts): none" : "Open objections (conflicts):");
        foreach (var objection in report.OpenObjections)
        {
            builder.AppendLine($"  {objection}");
        }

        if (report.ProposedDiff is not null)
        {
            builder.AppendLine("Proposed diff:");
            builder.AppendLine(report.ProposedDiff.TrimEnd());
        }

        if (report.Tests is { } tests)
        {
            builder.AppendLine(tests.Ran
                ? $"Tests (isolated copy): {(tests.Passed ? "PASSED" : "FAILED")} exit={tests.ExitCode}{(tests.ErrorCode is null ? string.Empty : $" {tests.ErrorCode}")}"
                : $"Tests: not run ({tests.ErrorCode})");
            if (tests.OutputTail.Length > 0)
            {
                builder.AppendLine("  " + tests.OutputTail.Replace("\n", "\n  ", StringComparison.Ordinal));
            }
        }

        await output.WriteAsync(builder.ToString());
    }

    internal static string ProviderName(ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => "codex",
        ProviderKind.ClaudeCode => "claude-code",
        ProviderKind.GeminiCli => "gemini",
        _ => "fake",
    };

    private static bool IsUnder(string parent, string child)
    {
        var normalisedParent = Path.GetFullPath(parent).TrimEnd('/') + "/";
        return (Path.GetFullPath(child).TrimEnd('/') + "/").StartsWith(normalisedParent, StringComparison.Ordinal);
    }

    private async Task<int> FailAsync(string message)
    {
        await Out.WriteLineAsync(message);
        return ExitCodes.ValidationFailed;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfileName();
}
