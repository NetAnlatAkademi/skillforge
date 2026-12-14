using System.Diagnostics;
using SkillForge.Application.Coordination;
using SkillForge.Infrastructure.Coordination;

namespace SkillForge.Infrastructure.Tests.Coordination;

public sealed class BoundedProcessRunnerTests
{
    private readonly BoundedProcessRunner _runner = new();

    [Fact]
    public async Task TheChildSeesOnlyTheGivenEnvironmentAndReadsStdin()
    {
        Environment.SetEnvironmentVariable("SKILLFORGE_PARENT_SECRET", "must-not-leak");
        try
        {
            var result = await Run("/usr/bin/env", [], stdin: null, environment: new() { ["ONLY"] = "this" });
            result.StandardOutput.Trim().Should().Be("ONLY=this");

            var echoed = await Run("/bin/cat", [], stdin: "prompt via stdin");
            echoed.StandardOutput.Should().Be("prompt via stdin");
        }
        finally
        {
            Environment.SetEnvironmentVariable("SKILLFORGE_PARENT_SECRET", null);
        }
    }

    [Fact]
    public async Task ATimeoutKillsTheProcess()
    {
        var watch = Stopwatch.StartNew();
        var result = await Run("/bin/sleep", ["30"], timeout: TimeSpan.FromMilliseconds(300));

        result.Status.Should().Be(BoundedProcessStatus.TimedOut);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task OutputBeyondTheLimitStopsTheProcess()
    {
        var result = await Run("/usr/bin/yes", [], maxBytes: 64 * 1024);

        result.Status.Should().Be(BoundedProcessStatus.OutputTooLarge);
        result.StandardOutput.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationKillsTheProcess()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var result = await _runner.RunAsync(Request("/bin/sleep", ["30"]), cancellation.Token);

        result.Status.Should().Be(BoundedProcessStatus.Cancelled);
    }

    [Fact]
    public async Task AMissingProgramIsNotStarted() =>
        (await Run("/nonexistent/agent", [])).Status.Should().Be(BoundedProcessStatus.NotStarted);

    private Task<BoundedProcessResult> Run(
        string file,
        string[] arguments,
        string? stdin = null,
        Dictionary<string, string>? environment = null,
        TimeSpan? timeout = null,
        int maxBytes = 1024 * 1024) =>
        _runner.RunAsync(Request(file, arguments, stdin, environment, timeout, maxBytes), CancellationToken.None);

    private static BoundedProcessRequest Request(
        string file,
        string[] arguments,
        string? stdin = null,
        Dictionary<string, string>? environment = null,
        TimeSpan? timeout = null,
        int maxBytes = 1024 * 1024) =>
        new(file, arguments, Path.GetTempPath(), environment ?? new Dictionary<string, string> { ["PATH"] = "/usr/bin:/bin" }, stdin, timeout ?? TimeSpan.FromSeconds(20), maxBytes);
}
