using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public abstract class CliAgentProvider : IAgentProvider
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
    private static readonly string[] QuotaMarkers = ["quota", "rate limit", "rate_limit", "usage limit", "429"];

    private readonly IBoundedProcessRunner _runner;
    private readonly IUserEnvironment _environment;

    protected CliAgentProvider(IBoundedProcessRunner runner, IUserEnvironment environment)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public abstract ProviderKind Kind { get; }

    protected abstract string ExecutableName { get; }

    protected abstract string? ConfigDirectoryVariable { get; }

    protected abstract IReadOnlyList<string> HelpArguments { get; }

    protected abstract IReadOnlyList<string> RequiredHelpTokens { get; }

    protected abstract IReadOnlyList<string>? AccountStatusArguments { get; }

    protected abstract IReadOnlyList<string> RunArguments { get; }

    public async Task<ProviderStatus> DiscoverAsync(AgentParticipant participant, ProviderBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);

        if (string.IsNullOrWhiteSpace(binding.AccountId))
        {
            return ProviderStatus.Blocked("account.unspecified: the profile must name the account or workspace to use");
        }

        if (ConfigDirectoryVariable is null)
        {
            return ProviderStatus.Blocked("account.isolation-unsupported: no supported way to pin this CLI to one account was verified");
        }

        if (string.IsNullOrWhiteSpace(binding.ConfigDirectory) || !Directory.Exists(binding.ConfigDirectory))
        {
            return ProviderStatus.Blocked("account.config-dir-missing: the profile must name the provider's own config directory");
        }

        var executable = Locate();
        if (executable is null)
        {
            return ProviderStatus.NotInstalled($"{ExecutableName} was not found on PATH");
        }

        using var sandbox = AgentSandbox.Create();
        var environment = Environment(sandbox, executable, binding);

        var version = await ProbeAsync(executable, ["--version"], sandbox, environment, cancellationToken).ConfigureAwait(false);
        if (version.Status == BoundedProcessStatus.NotStarted)
        {
            return ProviderStatus.NotInstalled($"{ExecutableName} could not be started");
        }

        if (version.Status != BoundedProcessStatus.Exited || version.ExitCode != 0)
        {
            return ProviderStatus.Blocked("version.unreadable");
        }

        var help = await ProbeAsync(executable, HelpArguments, sandbox, environment, cancellationToken).ConfigureAwait(false);
        var helpText = help.StandardOutput + "\n" + help.StandardError;
        var missing = RequiredHelpTokens.Where(token => !helpText.Contains(token, StringComparison.Ordinal)).ToList();
        if (help.Status != BoundedProcessStatus.Exited || missing.Count > 0)
        {
            return ProviderStatus.Blocked($"capability.missing: {string.Join(' ', missing)}");
        }

        if (AccountStatusArguments is null)
        {
            return ProviderStatus.Blocked("account.unverifiable: no supported account status command");
        }

        var account = await ProbeAsync(executable, AccountStatusArguments, sandbox, environment, cancellationToken).ConfigureAwait(false);
        if (account.Status != BoundedProcessStatus.Exited || account.ExitCode != 0)
        {
            return ProviderStatus.Blocked("account.not-signed-in");
        }

        if (!(account.StandardOutput + "\n" + account.StandardError).Contains(binding.AccountId, StringComparison.Ordinal))
        {
            return ProviderStatus.Blocked("account.ambiguous: the signed-in account does not match the profile");
        }

        return ProviderStatus.Ready(version.StandardOutput.Trim());
    }

    public async Task<AgentRunResult> RunAsync(AgentInvocation invocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        var executable = Locate();
        if (executable is null)
        {
            return AgentRunResult.Failure(AgentRunStatus.NotInstalled, "cli.missing");
        }

        using var sandbox = AgentSandbox.Create();
        var result = await _runner.RunAsync(
            new BoundedProcessRequest(
                executable,
                ArgumentsFor(invocation),
                sandbox.Work,
                Environment(sandbox, executable, invocation.Binding),
                invocation.Prompt,
                invocation.Timeout,
                invocation.MaxOutputBytes),
            cancellationToken).ConfigureAwait(false);

        return Map(result);
    }

    protected virtual IReadOnlyList<string> ArgumentsFor(AgentInvocation invocation) => RunArguments;

    protected virtual IReadOnlyDictionary<string, string> ExtraEnvironment(string executable) =>
        new Dictionary<string, string>(StringComparer.Ordinal);

    protected virtual string? Locate() =>
        ExecutableLocator.Find(ExecutableName, _environment.GetEnvironmentVariable("PATH"));

    private static AgentRunResult Map(BoundedProcessResult result) => result.Status switch
    {
        BoundedProcessStatus.NotStarted => AgentRunResult.Failure(AgentRunStatus.NotInstalled, "cli.not-started"),
        BoundedProcessStatus.TimedOut => AgentRunResult.Failure(AgentRunStatus.TimedOut, "agent.timeout"),
        BoundedProcessStatus.Cancelled => AgentRunResult.Failure(AgentRunStatus.Cancelled, "agent.cancelled"),
        BoundedProcessStatus.OutputTooLarge => AgentRunResult.Failure(AgentRunStatus.OutputTooLarge, "agent.output-too-large"),
        _ when result.ExitCode != 0 && QuotaMarkers.Any(marker =>
            (result.StandardError + result.StandardOutput).Contains(marker, StringComparison.OrdinalIgnoreCase)) =>
            AgentRunResult.Failure(AgentRunStatus.QuotaExceeded, "agent.quota"),
        _ when result.ExitCode != 0 => AgentRunResult.Failure(AgentRunStatus.Failed, $"agent.exit-{result.ExitCode}"),
        _ => AgentRunResult.Completed(result.StandardOutput),
    };

    private Dictionary<string, string> Environment(AgentSandbox sandbox, string executable, ProviderBinding binding)
    {
        var extra = new Dictionary<string, string>(ExtraEnvironment(executable), StringComparer.Ordinal);
        if (ConfigDirectoryVariable is not null && binding.ConfigDirectory is not null)
        {
            extra[ConfigDirectoryVariable] = binding.ConfigDirectory;
        }

        if (OperatingSystem.IsMacOS())
        {
            extra["HOME"] = _environment.HomeDirectory;
            extra["USER"] = System.Environment.UserName;
            extra["LOGNAME"] = System.Environment.UserName;
        }

        return sandbox.Environment(Path.GetDirectoryName(executable), extra);
    }

    private Task<BoundedProcessResult> ProbeAsync(
        string executable,
        IReadOnlyList<string> arguments,
        AgentSandbox sandbox,
        Dictionary<string, string> environment,
        CancellationToken cancellationToken) =>
        _runner.RunAsync(
            new BoundedProcessRequest(executable, arguments, sandbox.Work, environment, null, ProbeTimeout, 512 * 1024),
            cancellationToken);
}
