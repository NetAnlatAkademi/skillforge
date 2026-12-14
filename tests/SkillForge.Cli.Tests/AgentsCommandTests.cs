using System.Text.Json.Nodes;
using SkillForge.Application.Coordination;
using SkillForge.Cli.Commands.Agents;
using SkillForge.Domain.Coordination;
using SkillForge.Infrastructure;
using SkillForge.Infrastructure.Coordination;

namespace SkillForge.Cli.Tests;

public sealed class AgentsCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("skillforge-agents-cli-").FullName;
    private readonly string _project;
    private readonly string _records;
    private readonly FileCoordinationStore _store;
    private readonly StringWriter _output = new();

    private static readonly HashSet<string> AllowedVariables = ["PATH", "HOME", "TMPDIR", "LANG", "NO_COLOR", MacOsInjectedVariable];

    private const string MacOsInjectedVariable = "__CF_USER_TEXT_ENCODING";

    public AgentsCommandTests()
    {
        _project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        _records = Path.Combine(_root, "records");
        _store = new FileCoordinationStore(Path.Combine(_root, "state"));
        File.WriteAllText(Path.Combine(_project, "range.sh"), AgentsDemoRunner.RangeScript);
        File.WriteAllText(Path.Combine(_project, "test.sh"), AgentsDemoRunner.TestScript);
        File.WriteAllText(Path.Combine(_project, ".env"), AgentsDemoRunner.DemoSecret);
    }

    [Fact]
    public async Task TheOfflineDemoRunsTheWholeFlowWithThreeFakeProcesses()
    {
        var runner = new AgentsDemoRunner(
            new BoundedProcessRunner(), new UserEnvironment(), new FileSystem(), new Sha256HashCalculator(),
            new ProcessRunner(), TimeProvider.System, new AgentsConsole(_output, TextReader.Null, false));

        var exitCode = await runner.RunAsync(yes: true, keep: false, default);

        var text = _output.ToString();
        exitCode.Should().Be(0, text);
        text.Should().Contain("✔ range.sh is unchanged before approval")
            .And.Contain("✔ the critic's objection was answered in one correction round")
            .And.Contain("✔ tests passed on the isolated copy")
            .And.Contain("✔ exactly one line changed")
            .And.Contain("✔ fake agents received only range.sh")
            .And.Contain("Agreement of 3 agents at range.sh:7")
            .And.Contain("Open objections (conflicts): none")
            .And.NotContain("Conflict at")
            .And.NotContain("✘");
    }

    [Fact]
    public async Task TheModuleRefusesToRunUntilEnabled()
    {
        var exitCode = await Runner().RunAsync(Request(), default);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain("feature.disabled");
    }

    [Fact]
    public async Task NothingIsSentWithoutApprovalInNonInteractiveMode()
    {
        await Bind();

        var exitCode = await Runner(answerYes: false).RunAsync(Request() with { NonInteractive = true }, default);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain("Not approved (non-interactive)").And.Contain("share.declined");
        Directory.Exists(_records).Should().BeFalse();
    }

    [Fact]
    public async Task FakeProcessesReceiveOnlyApprovedContentInAnEmptySandbox()
    {
        await Bind();

        var exitCode = await Runner().RunAsync(Request() with { Mode = CoordinationMode.Develop }, default);

        exitCode.Should().Be(0, _output.ToString());
        _output.ToString().Should().Contain("Apply: Applied");
        File.ReadAllText(Path.Combine(_project, "range.sh")).Should().Be(AgentsDemoRunner.RangeScript.Replace("-lt \"$max\"", "-le \"$max\"", StringComparison.Ordinal));

        var records = Directory.EnumerateFiles(_records).Select(file => JsonNode.Parse(File.ReadAllText(file))!).ToList();
        records.Should().HaveCount(9);
        foreach (var record in records)
        {
            var stdin = record["stdin"]!.GetValue<string>();
            stdin.Should().Contain("range.sh").And.NotContain("sk-demo").And.NotContain("FAIL: 0 must be in range").And.NotContain(_project);
            record["cwdEntries"]!.AsArray().Should().BeEmpty();
            record["cwd"]!.GetValue<string>().Should().Contain("skillforge-agents");
            record["environment"]!.AsArray().Select(name => name!.GetValue<string>())
                .Where(name => !AllowedVariables.Contains(name) && !name.StartsWith("DOTNET_", StringComparison.Ordinal))
                .Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AHangingAgentTimesOutAndIsNamed()
    {
        await Bind();

        var exitCode = await Runner(new Dictionary<string, string> { ["fake-gemini"] = "hang" })
            .RunAsync(Request() with { TimeoutSeconds = 3 }, default);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain("fake-gemini (critic): agent.timedout").And.Contain("NeedsPartialConsent");
    }

    [Fact]
    public async Task UserCancellationStopsTheRunAndLeavesTheProjectAlone()
    {
        await Bind();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(4));

        var exitCode = await Runner(new Dictionary<string, string> { ["fake-codex"] = "hang", ["fake-claude"] = "hang", ["fake-gemini"] = "hang" })
            .RunAsync(Request() with { Mode = CoordinationMode.Develop, TimeoutSeconds = 120 }, cancellation.Token);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain("Cancelled");
        File.ReadAllText(Path.Combine(_project, "range.sh")).Should().Be(AgentsDemoRunner.RangeScript);
        (await _store.ReadRunsAsync(CoordinationProfile.OfflineDemoName, _project, default)).Should().ContainSingle().Which.Status.Should().Be("Cancelled");
    }

    [Theory]
    [InlineData("invalid-json", "agent.invalid-output")]
    [InlineData("huge", "agent.outputtoolarge")]
    [InlineData("quota", "agent.quotaexceeded")]
    [InlineData("missing", "provider.not-installed")]
    public async Task ABrokenAgentIsReportedNotHidden(string behavior, string status)
    {
        await Bind();

        var exitCode = await Runner(new Dictionary<string, string> { ["fake-gemini"] = behavior }).RunAsync(Request(), default);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain($"fake-gemini (critic): {status}");
    }

    [Fact]
    public async Task AMaliciousDeveloperIsStoppedAtValidation()
    {
        await Bind();

        var exitCode = await Runner(new Dictionary<string, string> { ["fake-claude"] = "malicious" })
            .RunAsync(Request() with { Mode = CoordinationMode.Develop }, default);

        exitCode.Should().Be(1);
        _output.ToString().Should().Contain("patch.rejected");
        File.Exists(Path.Combine(_root, "outside.txt")).Should().BeFalse();
        File.ReadAllText(Path.Combine(_project, "range.sh")).Should().Be(AgentsDemoRunner.RangeScript);
    }

    [Fact]
    public async Task BindingRefusesForbiddenFilesAndRealProvidersNeedAnExplicitAccount()
    {
        var runner = Runner();
        (await runner.BindProjectAsync(new AgentsBindRequest(_project, "offline-demo", [".env"], [], 30, false), default)).Should().Be(1);
        _output.ToString().Should().Contain("path.hidden");

        (await runner.AddProfileAsync("work", ProfileKind.Corporate, default)).Should().Be(0);
        (await runner.SetProviderAsync(new AgentsProviderRequest("work", ProviderKind.ClaudeCode, null, null, false), default)).Should().Be(1);
        (await runner.SetProviderAsync(new AgentsProviderRequest("offline-demo", ProviderKind.Codex, "a", "/tmp", false), default)).Should().Be(1);
    }

    [Fact]
    public void TheAgentsCommandTreeParses()
    {
        using var services = CompositionRoot.Build();
        var root = SkillForgeCommandLine.Build(services);

        root.Parse(["agents", "run", ".", "--task", "t", "--file", "a.sh", "--mode", "develop", "--role", "codex=critic"]).Errors.Should().BeEmpty();
        root.Parse(["agents", "project", "bind", ".", "--profile", "p", "--allow", "a.sh", "--test-arg", "/bin/sh", "--test-arg", "t.sh"]).Errors.Should().BeEmpty();
        root.Parse(["agents", "run", ".", "--task", "t", "--file", "a.sh", "--mode", "yolo"]).Errors.Should().NotBeEmpty();
    }

    public void Dispose()
    {
        _output.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private async Task Bind()
    {
        await _store.SaveAsync(
            CoordinationSettings.Default with
            {
                Enabled = true,
                Projects = [new ProjectBinding(_project, CoordinationProfile.OfflineDemoName, ["range.sh", "test.sh"], ["/bin/sh", "test.sh"], 30, false)],
            },
            default);
    }

    private AgentsCommandRunner Runner(Dictionary<string, string>? behaviors = null, bool answerYes = true)
    {
        var processes = new BoundedProcessRunner();
        var provider = new FakeAgentProvider(processes, FakeAgentOptions.ForCurrentProcess(_records, behaviors));
        return new AgentsCommandRunner(
            _store,
            [provider],
            new SandboxTestRunner(processes, new UserEnvironment()),
            new FileSystem(),
            new Sha256HashCalculator(),
            new ProcessRunner(),
            TimeProvider.System,
            new AgentsConsole(_output, answerYes ? new AlwaysYes() : TextReader.Null, answerYes));
    }

    private sealed class AlwaysYes : TextReader
    {
        public override string ReadLine() => "y";
    }

    private AgentsRunRequest Request() =>
        new(
            _project,
            null,
            "in_range must accept 0..max inclusive",
            "in_range 10 10 succeeds",
            ["range.sh"],
            CoordinationMode.Discuss,
            [],
            60,
            1,
            false,
            true,
            null,
            [],
            false,
            null);
}
