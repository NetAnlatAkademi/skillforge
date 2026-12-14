using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;
using SkillForge.Infrastructure.Coordination;

namespace SkillForge.Infrastructure.Tests.Coordination;

public sealed class CoordinationStorageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("skillforge-store-").FullName;

    [Fact]
    public async Task SettingsRoundTripAndTheOfflineDemoProfileAlwaysExists()
    {
        var store = new FileCoordinationStore(Path.Combine(_root, "state"));
        (await store.LoadAsync(default)).Enabled.Should().BeFalse();

        await store.SaveAsync(CoordinationSettings.Default with { Enabled = true, Profiles = [] }, default);
        var loaded = await store.LoadAsync(default);

        loaded.Enabled.Should().BeTrue();
        loaded.FindProfile(CoordinationProfile.OfflineDemoName).Should().NotBeNull();
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(Path.Combine(_root, "state", "settings.json")).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(Path.Combine(_root, "state")).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task RunsAreSeparatedByProfileAndProjectAndExpire()
    {
        var store = new FileCoordinationStore(Path.Combine(_root, "state"));
        var now = DateTimeOffset.UtcNow;
        await store.AppendRunAsync("work", "/p1", new RunLogEntry("old", now.AddDays(-40), "Completed", 10, null), default);
        await store.AppendRunAsync("work", "/p1", new RunLogEntry("new", now, "Failed", 10, "patch.rejected"), default);
        await store.AppendRunAsync("personal", "/p1", new RunLogEntry("other", now, "Completed", 10, null), default);

        (await store.PurgeAsync("work", "/p1", 30, now, default)).Should().Be(1);
        (await store.ReadRunsAsync("work", "/p1", default)).Select(entry => entry.RunId).Should().Equal("new");
        (await store.ReadRunsAsync("work", "/p2", default)).Should().BeEmpty();
        (await store.ReadRunsAsync("personal", "/p1", default)).Should().ContainSingle();

        (await store.DeleteAsync("work", null, default)).Should().BeGreaterThan(0);
        (await store.ReadRunsAsync("work", "/p1", default)).Should().BeEmpty();
        (await store.ReadRunsAsync("personal", "/p1", default)).Should().ContainSingle();
    }

    [Fact]
    public async Task AppliedRunsAreRemembered()
    {
        var store = new FileCoordinationStore(Path.Combine(_root, "state"));
        await store.MarkAppliedAsync("work", "/p1", "run1", default);

        (await store.IsAppliedAsync("work", "/p1", "run1", default)).Should().BeTrue();
        (await store.IsAppliedAsync("work", "/p2", "run1", default)).Should().BeFalse();
    }

    [Fact]
    public void SymlinksAreRefusedEvenInsideTheProject()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "outside");
        File.WriteAllText(Path.Combine(project, "real.sh"), "real");
        File.CreateSymbolicLink(Path.Combine(project, "inner.sh"), Path.Combine(project, "real.sh"));
        File.CreateSymbolicLink(Path.Combine(project, "escape.sh"), Path.Combine(_root, "outside.txt"));
        Directory.CreateSymbolicLink(Path.Combine(project, "dir"), _root);

        var allow = new[] { "real.sh", "inner.sh", "escape.sh", "dir/outside.txt" };
        var check = new ShareGuard(new FileSystem()).Check(project, allow, allow);

        check.Accepted.Should().Equal("real.sh");
        check.Rejected.Should().OnlyContain(rejection => rejection.Code == "path.symlink");
    }

    [Fact]
    public async Task TheSandboxRunsTestsOnACopyAndCleansUp()
    {
        var runner = new SandboxTestRunner(new BoundedProcessRunner(), new PathEnvironment());

        var passed = await runner.RunTestsAsync(
            new Dictionary<string, string> { ["t.sh"] = "pwd\nexit 0\n" },
            ["/bin/sh", "t.sh"],
            TimeSpan.FromSeconds(20),
            default);

        passed.Passed.Should().BeTrue();
        var workDirectory = passed.OutputTail.Trim();
        workDirectory.Should().Contain("skillforge-agents");
        Directory.Exists(workDirectory).Should().BeFalse();

        var failed = await runner.RunTestsAsync(new Dictionary<string, string> { ["t.sh"] = "exit 3\n" }, ["/bin/sh", "t.sh"], TimeSpan.FromSeconds(20), default);
        failed.Passed.Should().BeFalse();
        failed.ExitCode.Should().Be(3);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class PathEnvironment : Application.Abstractions.IUserEnvironment
    {
        public string HomeDirectory => "/home/nobody";

        public string? GetEnvironmentVariable(string name) => name == "PATH" ? "/usr/bin:/bin" : null;
    }
}
