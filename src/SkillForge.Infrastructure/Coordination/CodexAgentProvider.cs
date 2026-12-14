using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class CodexAgentProvider(IBoundedProcessRunner runner, IUserEnvironment environment)
    : CliAgentProvider(runner, environment)
{
    public override ProviderKind Kind => ProviderKind.Codex;

    protected override string ExecutableName => "codex";

    protected override string? ConfigDirectoryVariable => "CODEX_HOME";

    protected override IReadOnlyList<string> HelpArguments { get; } = ["exec", "--help"];

    protected override IReadOnlyList<string> RequiredHelpTokens { get; } =
        ["--sandbox", "--skip-git-repo-check", "--ephemeral", "--ignore-user-config"];

    protected override IReadOnlyList<string>? AccountStatusArguments { get; } = ["login", "status"];

    protected override IReadOnlyList<string> RunArguments { get; } =
        ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "--ignore-user-config", "-"];
}
