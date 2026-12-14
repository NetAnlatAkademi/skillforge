using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;
using SkillForge.Infrastructure.Coordination;

namespace SkillForge.Infrastructure.Tests.Coordination;

public sealed class CliAgentProviderTests : IDisposable
{
    private const string ClaudeHelp = "--print --output-format --input-format --tools --strict-mcp-config --mcp-config --no-session-persistence --disable-slash-commands --setting-sources";

    private readonly string _bin = Directory.CreateTempSubdirectory("skillforge-cli-").FullName;
    private readonly string _config = Directory.CreateTempSubdirectory("skillforge-cfg-").FullName;
    private readonly StubRunner _runner = new();
    private readonly AgentParticipant _participant = new("claude-code", ProviderKind.ClaudeCode, AgentRole.Developer);

    public CliAgentProviderTests()
    {
        File.WriteAllText(Path.Combine(_bin, "claude"), string.Empty);
        File.WriteAllText(Path.Combine(_bin, "gemini"), string.Empty);
        _runner.Answers["--version"] = Exited("2.1.339 (Claude Code)");
        _runner.Answers["--help"] = Exited(ClaudeHelp);
        _runner.Answers["auth"] = Exited("{\"loggedIn\":true,\"email\":\"dev@corp.example\"}");
    }

    [Fact]
    public async Task AVerifiedAccountWithEveryIsolationFlagIsReady()
    {
        var status = await Discover(Binding());

        status.IsReady.Should().BeTrue();
        _runner.Requests.Should().OnlyContain(request =>
            request.Environment["CLAUDE_CONFIG_DIR"] == _config
            && !request.Environment.ContainsKey("ANTHROPIC_API_KEY")
            && request.Environment["HOME"] == (OperatingSystem.IsMacOS() ? "/home/nobody" : request.Environment["HOME"])
            && request.Environment["TMPDIR"].Contains("skillforge-agents", StringComparison.Ordinal)
            && (!OperatingSystem.IsMacOS() || request.Environment["USER"] == Environment.UserName));
    }

    [Fact]
    public async Task ADifferentSignedInAccountIsAnAmbiguousSession()
    {
        _runner.Answers["auth"] = Exited("{\"loggedIn\":true,\"email\":\"someone@else.example\"}");

        (await Discover(Binding())).Reason.Should().StartWith("account.ambiguous");
    }

    [Fact]
    public async Task NoNamedAccountMeansNoGlobalSessionFallback()
    {
        (await Discover(Binding() with { AccountId = null })).Reason.Should().StartWith("account.unspecified");
        (await Discover(Binding() with { ConfigDirectory = null })).Reason.Should().StartWith("account.config-dir-missing");
        _runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AMissingIsolationFlagBlocksTheAdapter()
    {
        _runner.Answers["--help"] = Exited("--print --output-format");

        (await Discover(Binding())).Reason.Should().Contain("capability.missing").And.Contain("--strict-mcp-config");
    }

    [Fact]
    public async Task AMissingCliIsReportedAsNotInstalled()
    {
        File.Delete(Path.Combine(_bin, "claude"));

        (await Discover(Binding())).Readiness.Should().Be(ProviderReadiness.NotInstalled);
    }

    [Fact]
    public async Task GeminiStaysBlockedWithoutASupportedAccountIsolation()
    {
        var gemini = new GeminiCliAgentProvider(_runner, new Env(_bin));

        var status = await gemini.DiscoverAsync(_participant with { Kind = ProviderKind.GeminiCli }, Binding() with { Kind = ProviderKind.GeminiCli }, default);

        status.Reason.Should().StartWith("account.isolation-unsupported");
    }

    [Fact]
    public async Task TheRunUsesStdinNoShellAndNoPermissionBypass()
    {
        _runner.Answers["--print"] = Exited("{\"result\":\"{}\"}");
        var provider = new ClaudeCodeAgentProvider(_runner, new Env(_bin));

        await provider.RunAsync(new AgentInvocation(_participant, Binding(), "PROMPT", TimeSpan.FromSeconds(5), 1024), default);

        var request = _runner.Requests.Single();
        request.FileName.Should().Be(Path.Combine(_bin, "claude"));
        request.StandardInput.Should().Be("PROMPT");
        request.Arguments.Should().NotContain(argument => argument.Contains("PROMPT", StringComparison.Ordinal));
        request.Arguments.Should().Contain(["--strict-mcp-config", "--no-session-persistence", "--disable-slash-commands"]);
        request.Arguments.Should().NotContain(argument => argument.Contains("skip-permissions", StringComparison.Ordinal) || argument.Contains("bypass", StringComparison.Ordinal));
        Directory.Exists(request.WorkingDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task QuotaErrorsAreReportedAsQuota()
    {
        _runner.Answers["--print"] = new BoundedProcessResult(BoundedProcessStatus.Exited, 1, string.Empty, "Error: usage limit reached");
        var provider = new ClaudeCodeAgentProvider(_runner, new Env(_bin));

        var result = await provider.RunAsync(new AgentInvocation(_participant, Binding(), "x", TimeSpan.FromSeconds(5), 1024), default);

        result.Status.Should().Be(AgentRunStatus.QuotaExceeded);
    }

    public void Dispose()
    {
        Directory.Delete(_bin, recursive: true);
        Directory.Delete(_config, recursive: true);
    }

    private Task<ProviderStatus> Discover(ProviderBinding binding) =>
        new ClaudeCodeAgentProvider(_runner, new Env(_bin)).DiscoverAsync(_participant, binding, default);

    private ProviderBinding Binding() => new(ProviderKind.ClaudeCode, "dev@corp.example", _config, true);

    private static BoundedProcessResult Exited(string output) => new(BoundedProcessStatus.Exited, 0, output, string.Empty);

    private sealed class StubRunner : IBoundedProcessRunner
    {
        public Dictionary<string, BoundedProcessResult> Answers { get; } = new(StringComparer.Ordinal);

        public List<BoundedProcessRequest> Requests { get; } = [];

        public Task<BoundedProcessResult> RunAsync(BoundedProcessRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Answers.TryGetValue(request.Arguments[0], out var answer)
                ? answer
                : new BoundedProcessResult(BoundedProcessStatus.Exited, 1, string.Empty, "unknown"));
        }
    }

    private sealed class Env(string path) : IUserEnvironment
    {
        public string HomeDirectory => "/home/nobody";

        public string? GetEnvironmentVariable(string name) => name == "PATH" ? path : null;
    }
}
