using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class GeminiCliAgentProvider(IBoundedProcessRunner runner, IUserEnvironment environment)
    : CliAgentProvider(runner, environment)
{
    public override ProviderKind Kind => ProviderKind.GeminiCli;

    protected override string ExecutableName => "gemini";

    protected override string? ConfigDirectoryVariable => null;

    protected override IReadOnlyList<string> HelpArguments { get; } = ["--help"];

    protected override IReadOnlyList<string> RequiredHelpTokens { get; } =
        ["--output-format", "--approval-mode", "--sandbox", "--extensions", "--allowed-mcp-server-names"];

    protected override IReadOnlyList<string>? AccountStatusArguments => null;

    protected override IReadOnlyList<string> RunArguments { get; } =
        ["--output-format", "json", "--approval-mode", "default", "--sandbox", "--extensions", "none", "--allowed-mcp-server-names", "none"];
}
