using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed record FakeAgentOptions(
    string? Executable,
    IReadOnlyList<string> PrefixArguments,
    string? RecordDirectory,
    IReadOnlyDictionary<string, string> Behaviors)
{
    public static FakeAgentOptions ForCurrentProcess(string? recordDirectory = null, IReadOnlyDictionary<string, string>? behaviors = null)
    {
        var host = System.Environment.ProcessPath;
        var assembly = typeof(FakeAgentOptions).Assembly.Location;
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        var cli = entry is not null && Path.GetFileName(entry) == "skillforge.dll"
            ? entry
            : Path.Combine(Path.GetDirectoryName(assembly) ?? string.Empty, "skillforge.dll");

        if (host is not null && Path.GetFileNameWithoutExtension(host) == "skillforge")
        {
            return new FakeAgentOptions(host, [], recordDirectory, behaviors ?? new Dictionary<string, string>());
        }

        var dotnet = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(dotnet) && host is not null && Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            dotnet = host;
        }

        dotnet ??= ExecutableLocator.Find("dotnet", System.Environment.GetEnvironmentVariable("PATH"));
        return new FakeAgentOptions(dotnet, [cli], recordDirectory, behaviors ?? new Dictionary<string, string>());
    }
}

public sealed class FakeAgentProvider : IAgentProvider
{
    private readonly IBoundedProcessRunner _runner;
    private readonly FakeAgentOptions _options;

    public FakeAgentProvider(IBoundedProcessRunner runner, FakeAgentOptions options)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public ProviderKind Kind => ProviderKind.Fake;

    public Task<ProviderStatus> DiscoverAsync(AgentParticipant participant, ProviderBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(participant);

        if (_options.Executable is null || !File.Exists(_options.Executable)
            || _options.PrefixArguments.Any(argument => argument.EndsWith(".dll", StringComparison.Ordinal) && !File.Exists(argument)))
        {
            return Task.FromResult(ProviderStatus.NotInstalled("the fake agent executable was not found"));
        }

        return Task.FromResult(Behavior(participant) == "missing"
            ? ProviderStatus.NotInstalled($"{participant.Name} is configured as missing")
            : ProviderStatus.Ready("fake-1"));
    }

    public async Task<AgentRunResult> RunAsync(AgentInvocation invocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        if (_options.Executable is null)
        {
            return AgentRunResult.Failure(AgentRunStatus.NotInstalled, "cli.missing");
        }

        var arguments = new List<string>(_options.PrefixArguments)
        {
            "agents", "fake-agent",
            "--persona", invocation.Participant.Name,
            "--role", invocation.Participant.Role.ToString().ToLowerInvariant(),
            "--behavior", Behavior(invocation.Participant),
        };

        if (_options.RecordDirectory is not null)
        {
            arguments.Add("--record-dir");
            arguments.Add(_options.RecordDirectory);
        }

        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        };
        if (DotnetRoot() is { } dotnetRoot)
        {
            extra["DOTNET_ROOT"] = dotnetRoot;
        }

        using var sandbox = AgentSandbox.Create();
        var result = await _runner.RunAsync(
            new BoundedProcessRequest(
                _options.Executable,
                arguments,
                sandbox.Work,
                sandbox.Environment(Path.GetDirectoryName(_options.Executable), extra),
                invocation.Prompt,
                invocation.Timeout,
                invocation.MaxOutputBytes),
            cancellationToken).ConfigureAwait(false);

        return result.Status switch
        {
            BoundedProcessStatus.NotStarted => AgentRunResult.Failure(AgentRunStatus.NotInstalled, "cli.not-started"),
            BoundedProcessStatus.TimedOut => AgentRunResult.Failure(AgentRunStatus.TimedOut, "agent.timeout"),
            BoundedProcessStatus.Cancelled => AgentRunResult.Failure(AgentRunStatus.Cancelled, "agent.cancelled"),
            BoundedProcessStatus.OutputTooLarge => AgentRunResult.Failure(AgentRunStatus.OutputTooLarge, "agent.output-too-large"),
            _ when result.ExitCode == 75 => AgentRunResult.Failure(AgentRunStatus.QuotaExceeded, "agent.quota"),
            _ when result.ExitCode != 0 => AgentRunResult.Failure(AgentRunStatus.Failed, $"agent.exit-{result.ExitCode}"),
            _ => AgentRunResult.Completed(result.StandardOutput),
        };
    }

    private string? DotnetRoot()
    {
        if (Path.GetFileNameWithoutExtension(_options.Executable) == "dotnet")
        {
            return Path.GetDirectoryName(_options.Executable);
        }

        var configured = System.Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }

        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var root = runtime is null ? null : Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
        return root is not null && Directory.Exists(Path.Combine(root, "shared")) ? root : null;
    }

    private string Behavior(AgentParticipant participant) =>
        _options.Behaviors.TryGetValue(participant.Name, out var behavior) ? behavior : "normal";
}
