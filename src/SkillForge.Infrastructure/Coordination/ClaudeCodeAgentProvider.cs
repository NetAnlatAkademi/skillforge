using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class ClaudeCodeAgentProvider(IBoundedProcessRunner runner, IUserEnvironment environment)
    : CliAgentProvider(runner, environment)
{
    public override ProviderKind Kind => ProviderKind.ClaudeCode;

    protected override string ExecutableName => "claude";

    protected override string? ConfigDirectoryVariable => "CLAUDE_CONFIG_DIR";

    protected override IReadOnlyList<string> HelpArguments { get; } = ["--help"];

    protected override IReadOnlyList<string> RequiredHelpTokens { get; } =
    [
        "--print", "--output-format", "--input-format", "--tools", "--strict-mcp-config", "--mcp-config",
        "--no-session-persistence", "--disable-slash-commands", "--setting-sources",
    ];

    protected override IReadOnlyList<string>? AccountStatusArguments { get; } = ["auth", "status", "--json"];

    protected override IReadOnlyList<string> RunArguments { get; } =
    [
        "--print",
        "--output-format", "json",
        "--input-format", "text",
        "--tools", string.Empty,
        "--strict-mcp-config",
        "--mcp-config", "{\"mcpServers\":{}}",
        "--no-session-persistence",
        "--disable-slash-commands",
        "--setting-sources", "project",
    ];
}
