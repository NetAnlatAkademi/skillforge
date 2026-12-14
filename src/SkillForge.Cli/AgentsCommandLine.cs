using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using SkillForge.Cli.Commands.Agents;
using SkillForge.Domain.Coordination;

namespace SkillForge.Cli;

internal static partial class SkillForgeCommandLine
{
    private static Command BuildAgentsCommand(IServiceProvider services)
    {
        var command = new Command(
            "agents",
            "Optional, off by default: Codex, Claude Code and Gemini CLI analyse one task independently and propose one verified change. Real providers send approved content to their remote services.");

        command.Subcommands.Add(BuildAgentsToggle(services, "enable", true));
        command.Subcommands.Add(BuildAgentsToggle(services, "disable", false));
        command.Subcommands.Add(BuildAgentsStatus(services));
        command.Subcommands.Add(BuildAgentsProfile(services));
        command.Subcommands.Add(BuildAgentsProject(services));
        command.Subcommands.Add(BuildAgentsRun(services));
        command.Subcommands.Add(BuildAgentsDemo(services));
        command.Subcommands.Add(BuildAgentsLogs(services));
        command.Subcommands.Add(BuildAgentsFake());
        return command;
    }

    private static Command BuildAgentsToggle(IServiceProvider services, string name, bool enabled)
    {
        var command = new Command(name, enabled ? "Turn the multi-agent module on." : "Turn the multi-agent module off.");
        command.SetAction((_, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().SetEnabledAsync(enabled, cancellationToken));
        return command;
    }

    private static Command BuildAgentsStatus(IServiceProvider services)
    {
        var command = new Command("status", "Show whether the module is on, its profiles and project bindings.");
        command.SetAction((_, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().StatusAsync(cancellationToken));
        return command;
    }

    private static Command BuildAgentsProfile(IServiceProvider services)
    {
        var name = new Argument<string>("name") { Description = "Profile name." };
        var kind = new Option<string>("--kind")
        {
            Description = "personal or corporate.",
            Required = true,
        };
        kind.AcceptOnlyFromAmong("personal", "corporate");

        var add = new Command("add", "Add a personal or corporate profile.") { name, kind };
        add.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().AddProfileAsync(
                parseResult.GetValue(name)!,
                parseResult.GetValue(kind) == "corporate" ? ProfileKind.Corporate : ProfileKind.Personal,
                cancellationToken));

        var profile = new Argument<string>("profile") { Description = "Profile to change." };
        var provider = new Option<string>("--provider") { Description = "codex, claude-code or gemini.", Required = true };
        provider.AcceptOnlyFromAmong("codex", "claude-code", "gemini");
        var account = new Option<string?>("--account") { Description = "The account or workspace signed in to in --config-dir; it must appear in the provider's own status output." };
        var configDirectory = new Option<string?>("--config-dir") { Description = "The provider's own config directory for this profile (CODEX_HOME / CLAUDE_CONFIG_DIR). Sign in there with the provider's login command." };
        var disable = new Option<bool>("--disable") { Description = "Disable the provider in this profile." };

        var providerCommand = new Command("provider", "Bind a provider in a profile to one explicit account.")
        {
            profile, provider, account, configDirectory, disable,
        };
        providerCommand.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().SetProviderAsync(
                new AgentsProviderRequest(
                    parseResult.GetValue(profile)!,
                    parseResult.GetValue(provider) switch
                    {
                        "codex" => ProviderKind.Codex,
                        "claude-code" => ProviderKind.ClaudeCode,
                        _ => ProviderKind.GeminiCli,
                    },
                    parseResult.GetValue(account),
                    parseResult.GetValue(configDirectory),
                    parseResult.GetValue(disable)),
                cancellationToken));

        return new Command("profile", "Manage personal and corporate profiles.") { add, providerCommand };
    }

    private static Command BuildAgentsProject(IServiceProvider services)
    {
        var path = new Argument<string>("path") { Description = "Project root.", DefaultValueFactory = _ => DefaultPath };
        var profile = new Option<string>("--profile") { Description = "The one profile this project uses.", Required = true };
        var allow = new Option<string[]>("--allow") { Description = "A project-relative file agents may see and change. Repeat for more.", Required = true };
        var testArgument = new Option<string[]>("--test-arg") { Description = "One argument of the local test command run in an isolated copy, in order. Repeat for each." };
        var retention = new Option<int>("--retention-days") { Description = "Days to keep run records. 0 keeps them until deleted.", DefaultValueFactory = _ => 30 };
        var keepSummary = new Option<bool>("--keep-summary") { Description = "Keep a content-free summary of each run." };

        var bind = new Command("bind", "Bind a project to exactly one profile and an explicit file allow list.")
        {
            path, profile, allow, testArgument, retention, keepSummary,
        };
        bind.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().BindProjectAsync(
                new AgentsBindRequest(
                    parseResult.GetValue(path) ?? DefaultPath,
                    parseResult.GetValue(profile)!,
                    parseResult.GetValue(allow) ?? [],
                    parseResult.GetValue(testArgument) ?? [],
                    parseResult.GetValue(retention),
                    parseResult.GetValue(keepSummary)),
                cancellationToken));

        return new Command("project", "Bind projects to profiles.") { bind };
    }

    private static Command BuildAgentsRun(IServiceProvider services)
    {
        var path = new Argument<string>("path") { Description = "Project root.", DefaultValueFactory = _ => DefaultPath };
        var task = new Option<string>("--task") { Description = "What the agents should do.", Required = true };
        var criteria = new Option<string>("--criteria") { Description = "Acceptance criteria.", DefaultValueFactory = _ => string.Empty };
        var files = new Option<string[]>("--file") { Description = "An allowed file to share. Repeat for more.", Required = true };
        var mode = new Option<string>("--mode") { Description = "discuss, review, develop, challenge or consensus.", DefaultValueFactory = _ => "discuss" };
        mode.AcceptOnlyFromAmong("discuss", "review", "develop", "challenge", "consensus");
        var profile = new Option<string?>("--profile") { Description = "Must match the project's bound profile." };
        var roles = new Option<string[]>("--role") { Description = "participant=planner|developer|critic, e.g. codex=critic." };
        var timeout = new Option<int>("--timeout") { Description = "Seconds per agent call and for the test run.", DefaultValueFactory = _ => 300 };
        var rounds = new Option<int>("--rounds") { Description = "Correction rounds, 0 or 1.", DefaultValueFactory = _ => 1 };
        var allowPartial = new Option<bool>("--allow-partial") { Description = "Continue when an agent is missing or fails." };
        var includeUncommitted = new Option<bool>("--include-uncommitted") { Description = "Share selected files even when they have uncommitted changes." };
        var reviewDiff = new Option<string?>("--diff") { Description = "Unified diff to review (review mode)." };
        var approve = new Option<string[]>("--approve") { Description = "Pre-approve a share preview by its fingerprint. Repeat for more." };
        var nonInteractive = new Option<bool>("--non-interactive") { Description = "Never prompt; unapproved shares and the final apply are declined." };
        var patchOutput = new Option<string?>("--patch-out") { Description = "Write the verified patch here." };

        var command = new Command("run", "Run one coordinated task. Shows what each provider will receive and asks before sending.")
        {
            path, task, criteria, files, mode, profile, roles, timeout, rounds, allowPartial, includeUncommitted,
            reviewDiff, approve, nonInteractive, patchOutput,
        };
        command.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().RunAsync(
                new AgentsRunRequest(
                    parseResult.GetValue(path) ?? DefaultPath,
                    parseResult.GetValue(profile),
                    parseResult.GetValue(task)!,
                    parseResult.GetValue(criteria) ?? string.Empty,
                    parseResult.GetValue(files) ?? [],
                    Enum.Parse<CoordinationMode>(parseResult.GetValue(mode) ?? "discuss", ignoreCase: true),
                    parseResult.GetValue(roles) ?? [],
                    parseResult.GetValue(timeout),
                    parseResult.GetValue(rounds),
                    parseResult.GetValue(allowPartial),
                    parseResult.GetValue(includeUncommitted),
                    parseResult.GetValue(reviewDiff),
                    parseResult.GetValue(approve) ?? [],
                    parseResult.GetValue(nonInteractive),
                    parseResult.GetValue(patchOutput)),
                cancellationToken));
        return command;
    }

    private static Command BuildAgentsDemo(IServiceProvider services)
    {
        var yes = new Option<bool>("--yes") { Description = "Approve every demo prompt." };
        var keep = new Option<bool>("--keep") { Description = "Keep the temporary demo workspace." };
        var command = new Command("demo", "Offline demo with three fake agents fixing a boundary bug in a temporary repository.") { yes, keep };
        command.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsDemoRunner>().RunAsync(parseResult.GetValue(yes), parseResult.GetValue(keep), cancellationToken));
        return command;
    }

    private static Command BuildAgentsLogs(IServiceProvider services)
    {
        var path = new Argument<string>("path") { Description = "Project root.", DefaultValueFactory = _ => DefaultPath };
        var profile = new Option<string?>("--profile") { Description = "Profile whose records to use." };
        var list = new Command("list", "List status-only run records of a project.") { path, profile };
        list.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().ListRunsAsync(parseResult.GetValue(path) ?? DefaultPath, parseResult.GetValue(profile), cancellationToken));

        var deletePath = new Argument<string?>("path") { Description = "Project root.", Arity = ArgumentArity.ZeroOrOne };
        var deleteProfile = new Option<string?>("--profile") { Description = "Profile whose records to delete." };
        var all = new Option<bool>("--all") { Description = "Delete every run record." };
        var delete = new Command("delete", "Delete local run records.") { deletePath, deleteProfile, all };
        delete.SetAction((parseResult, cancellationToken) =>
            services.GetRequiredService<AgentsCommandRunner>().DeleteRunsAsync(parseResult.GetValue(deletePath), parseResult.GetValue(deleteProfile), parseResult.GetValue(all), cancellationToken));

        return new Command("logs", "Status-only run records, kept outside the repository.") { list, delete };
    }

    private static Command BuildAgentsFake()
    {
        var persona = new Option<string>("--persona") { Required = true };
        var role = new Option<string>("--role") { Required = true };
        var behavior = new Option<string>("--behavior") { DefaultValueFactory = _ => "normal" };
        var record = new Option<string?>("--record-dir");
        var command = new Command("fake-agent", "Deterministic local test agent.") { persona, role, behavior, record };
        command.Hidden = true;
        command.SetAction((parseResult, cancellationToken) =>
            FakeAgentProcess.RunAsync(
                parseResult.GetValue(persona)!,
                parseResult.GetValue(role)!,
                parseResult.GetValue(behavior) ?? "normal",
                parseResult.GetValue(record),
                Console.In,
                Console.Out,
                Console.Error,
                cancellationToken));
        return command;
    }
}
