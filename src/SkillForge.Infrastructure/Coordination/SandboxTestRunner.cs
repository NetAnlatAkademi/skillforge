using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class SandboxTestRunner : ISandboxRunner
{
    private const int MaxOutputBytes = 256 * 1024;

    private readonly IBoundedProcessRunner _runner;
    private readonly IUserEnvironment _environment;

    public SandboxTestRunner(IBoundedProcessRunner runner, IUserEnvironment environment)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public async Task<TestRunResult> RunTestsAsync(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyList<string> testCommand,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(testCommand);

        if (testCommand.Count == 0)
        {
            return new TestRunResult(false, false, -1, string.Empty, "tests.not-configured");
        }

        var executable = ExecutableLocator.Find(testCommand[0], _environment.GetEnvironmentVariable("PATH"));
        if (executable is null)
        {
            return new TestRunResult(false, false, -1, string.Empty, "tests.command-missing");
        }

        using var sandbox = AgentSandbox.Create();
        foreach (var (path, content) in files)
        {
            var target = Path.GetFullPath(Path.Combine(sandbox.Work, path));
            if (!target.StartsWith(sandbox.Work + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return new TestRunResult(false, false, -1, string.Empty, "tests.path-outside-sandbox");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, content, cancellationToken).ConfigureAwait(false);
        }

        var result = await _runner.RunAsync(
            new BoundedProcessRequest(
                executable,
                testCommand.Skip(1).ToList(),
                sandbox.Work,
                sandbox.Environment(Path.GetDirectoryName(executable)),
                null,
                timeout,
                MaxOutputBytes),
            cancellationToken).ConfigureAwait(false);

        var output = (result.StandardOutput + "\n" + result.StandardError).Trim();
        var tail = output.Length > 2000 ? output[^2000..] : output;

        return result.Status switch
        {
            BoundedProcessStatus.Exited => new TestRunResult(true, result.ExitCode == 0, result.ExitCode, tail, null),
            BoundedProcessStatus.TimedOut => new TestRunResult(true, false, -1, tail, "tests.timeout"),
            BoundedProcessStatus.Cancelled => new TestRunResult(true, false, -1, tail, "tests.cancelled"),
            BoundedProcessStatus.OutputTooLarge => new TestRunResult(true, false, -1, string.Empty, "tests.output-too-large"),
            _ => new TestRunResult(false, false, -1, string.Empty, "tests.not-started"),
        };
    }
}
