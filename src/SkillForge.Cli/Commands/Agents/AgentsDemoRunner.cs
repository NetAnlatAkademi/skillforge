using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;
using SkillForge.Infrastructure.Coordination;

namespace SkillForge.Cli.Commands.Agents;

internal sealed class AgentsDemoRunner
{
    internal const string RangeScript =
        "in_range() {\n" +
        "  value=$1\n" +
        "  max=$2\n" +
        "  if [ \"$value\" -lt 0 ]; then\n" +
        "    return 1\n" +
        "  fi\n" +
        "  if [ \"$value\" -lt \"$max\" ]; then\n" +
        "    return 0\n" +
        "  fi\n" +
        "  return 1\n" +
        "}\n";

    internal const string TestScript =
        ". ./range.sh\n" +
        "in_range 0 10 || { echo \"FAIL: 0 must be in range\"; exit 1; }\n" +
        "in_range 5 10 || { echo \"FAIL: 5 must be in range\"; exit 1; }\n" +
        "in_range 10 10 || { echo \"FAIL: 10 must be in range (inclusive upper bound)\"; exit 1; }\n" +
        "in_range 11 10 && { echo \"FAIL: 11 must be out of range\"; exit 1; }\n" +
        "in_range -1 10 && { echo \"FAIL: -1 must be out of range\"; exit 1; }\n" +
        "echo \"PASS: all range tests\"\n";

    internal const string DemoSecret = "DEMO_API_KEY=sk-demo-0123456789abcdefghij";
    internal const string DemoLog = "2026-12-14 login ok session=demo-session-cookie-value";

    private readonly IBoundedProcessRunner _runner;
    private readonly IUserEnvironment _environment;
    private readonly IFileSystem _fileSystem;
    private readonly IHashCalculator _hash;
    private readonly IProcessRunner _processes;
    private readonly TimeProvider _time;
    private readonly AgentsConsole _console;

    public AgentsDemoRunner(
        IBoundedProcessRunner runner,
        IUserEnvironment environment,
        IFileSystem fileSystem,
        IHashCalculator hash,
        IProcessRunner processes,
        TimeProvider time,
        AgentsConsole console)
    {
        _runner = runner;
        _environment = environment;
        _fileSystem = fileSystem;
        _hash = hash;
        _processes = processes;
        _time = time;
        _console = console;
    }

    internal async Task<int> RunAsync(bool yes, bool keep, CancellationToken cancellationToken)
    {
        var output = _console.Out;
        var workspace = Directory.CreateTempSubdirectory("skillforge-agents-demo-").FullName;
        var project = Path.Combine(workspace, "project");
        var state = Path.Combine(workspace, "state");
        var records = Path.Combine(workspace, "fake-agent-inputs");
        Directory.CreateDirectory(project);

        try
        {
            await output.WriteLineAsync($"Demo workspace: {workspace}");
            await output.WriteLineAsync("Offline: three fake agents run as local processes. No network, subscription or API key is used.");

            await File.WriteAllTextAsync(Path.Combine(project, "range.sh"), RangeScript, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(project, "test.sh"), TestScript, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(project, ".env"), DemoSecret + "\n", cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(project, "app.log"), DemoLog + "\n", cancellationToken);

            var git = await _processes.RunAsync("git", ["init", "-q"], project, cancellationToken);
            if (git is { Succeeded: true })
            {
                await _processes.RunAsync("git", ["add", "range.sh", "test.sh"], project, cancellationToken);
                await _processes.RunAsync(
                    "git",
                    ["-c", "user.name=SkillForge Demo", "-c", "user.email=demo@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "boundary bug"],
                    project,
                    cancellationToken);
            }

            var store = new FileCoordinationStore(state);
            await store.SaveAsync(
                CoordinationSettings.Default with
                {
                    Enabled = true,
                    Projects = [new ProjectBinding(project, CoordinationProfile.OfflineDemoName, ["range.sh", "test.sh"], ["/bin/sh", "test.sh"], 30, false)],
                },
                cancellationToken);

            var ui = new ConsoleCoordinationUi(output, _console.In, _console.Interactive, [], approveAll: yes);
            var provider = new FakeAgentProvider(_runner, FakeAgentOptions.ForCurrentProcess(records));
            var coordinator = new Coordinator([provider], ui, store, new SandboxTestRunner(_runner, _environment), _fileSystem, _hash, _processes, _time);

            var target = Path.Combine(project, "range.sh");
            var before = await File.ReadAllTextAsync(target, cancellationToken);

            var report = await coordinator.RunAsync(
                new CoordinationRequest(
                    project,
                    null,
                    "in_range(value, max) must accept every value from 0 to max inclusive. Find and fix the boundary bug.",
                    "in_range 0 10 and in_range 10 10 succeed; in_range -1 10 and in_range 11 10 fail; test.sh passes.",
                    ["range.sh"],
                    null,
                    CoordinationMode.Develop,
                    TimeSpan.FromSeconds(60),
                    1,
                    false,
                    false,
                    null,
                    TimeSpan.FromSeconds(30)),
                ui,
                cancellationToken);

            await AgentsCommandRunner.RenderAsync(output, report);

            var checks = new List<(bool Passed, string Text)>();
            var unchanged = string.Equals(await File.ReadAllTextAsync(target, cancellationToken), before, StringComparison.Ordinal);
            checks.Add((unchanged, "range.sh is unchanged before approval"));
            checks.Add((report.CorrectionRounds == 1 && report.OpenObjections.Count == 0, "the critic's objection was answered in one correction round"));
            checks.Add((report.Tests is { Passed: true }, "tests passed on the isolated copy"));

            if (report.CanApply && ui.Confirm("Apply the verified patch to the demo project? [y/N] "))
            {
                var applied = await new CoordinationApplier(store, _fileSystem, _hash).ApplyAsync(project, report, CancellationToken.None);
                await output.WriteLineAsync($"Apply: {applied.Outcome}");
                var after = await File.ReadAllTextAsync(target, cancellationToken);
                var changed = Changed(before, after);
                checks.Add((changed.Count == 1 && changed[0].After == "  if [ \"$value\" -le \"$max\" ]; then", $"exactly one line changed: {string.Join("; ", changed.Select(line => $"{line.Number}: '{line.Before}' → '{line.After}'"))}"));

                var again = await new CoordinationApplier(store, _fileSystem, _hash).ApplyAsync(project, report, CancellationToken.None);
                checks.Add((again.Outcome == ApplyOutcome.AlreadyApplied && await File.ReadAllTextAsync(target, cancellationToken) == after, "applying the same run again changes nothing"));
            }
            else
            {
                checks.Add((false, "patch was not applied (approval declined)"));
            }

            var received = Directory.Exists(records)
                ? string.Concat(Directory.EnumerateFiles(records).Select(File.ReadAllText))
                : string.Empty;
            checks.Add((received.Length > 0
                && !received.Contains("sk-demo-0123456789", StringComparison.Ordinal)
                && !received.Contains("demo-session-cookie", StringComparison.Ordinal)
                && !received.Contains("FAIL: 0 must be in range", StringComparison.Ordinal),
                $"fake agents received only range.sh, never .env, app.log or test.sh ({(Directory.Exists(records) ? Directory.EnumerateFiles(records).Count() : 0)} recorded inputs)"));

            await output.WriteLineAsync();
            foreach (var (passed, text) in checks)
            {
                await output.WriteLineAsync($"{(passed ? "✔" : "✘")} {text}");
            }

            return checks.All(check => check.Passed) ? ExitCodes.Success : ExitCodes.ValidationFailed;
        }
        finally
        {
            if (keep)
            {
                await output.WriteLineAsync($"Kept {workspace}");
            }
            else
            {
                Directory.Delete(workspace, recursive: true);
            }
        }
    }

    private static List<(int Number, string Before, string After)> Changed(string before, string after)
    {
        var oldLines = before.Split('\n');
        var newLines = after.Split('\n');
        var changed = new List<(int, string, string)>();
        for (var index = 0; index < Math.Max(oldLines.Length, newLines.Length); index++)
        {
            var oldLine = index < oldLines.Length ? oldLines[index] : string.Empty;
            var newLine = index < newLines.Length ? newLines[index] : string.Empty;
            if (!string.Equals(oldLine, newLine, StringComparison.Ordinal))
            {
                changed.Add((index + 1, oldLine, newLine));
            }
        }

        return changed;
    }
}
