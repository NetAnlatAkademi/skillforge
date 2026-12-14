using Microsoft.Extensions.DependencyInjection;
using SkillForge.Application.Abstractions;
using SkillForge.Application.Coordination;
using SkillForge.Application.Discovery;
using SkillForge.Application.Graph;
using SkillForge.Application.Identity;
using SkillForge.Application.Inspection;
using SkillForge.Application.Mcp;
using SkillForge.Application.Migration;
using SkillForge.Application.Migration.Adapters;
using SkillForge.Application.Modeling;
using SkillForge.Application.Packaging;
using SkillForge.Application.Policy;
using SkillForge.Application.Provenance;
using SkillForge.Application.Providers;
using SkillForge.Application.Skills;
using SkillForge.Application.Updates;
using SkillForge.Application.Validation;
using SkillForge.Cli.Commands;
using SkillForge.Cli.Commands.Agents;
using SkillForge.Domain.Discovery;
using SkillForge.Infrastructure;
using SkillForge.Infrastructure.Coordination;
using SkillForge.Infrastructure.Discovery;
using SkillForge.Infrastructure.Mcp;
using SkillForge.Infrastructure.Migration;
using SkillForge.Infrastructure.Modeling;
using SkillForge.Infrastructure.Provenance;
using SkillForge.Infrastructure.Yaml;
using SkillForge.Reporting;

namespace SkillForge.Cli;

/// <summary>
/// The one place where interfaces are bound to implementations.
/// </summary>
/// <remarks>
/// Every dependency is registered here so no other class has to know what implements what. The rule set comes
/// from <see cref="SkillValidationRules.CreateDefault"/> — an explicit list, not assembly scanning, so a rule
/// cannot go missing without somebody removing a line.
/// </remarks>
internal static class CompositionRoot
{
    /// <summary>
    /// A client for reading registries, with the one bound that has to live on the handler.
    /// </summary>
    /// <remarks>
    /// Redirect following happens below the adapter, so the redirect limit is set here; every other bound travels
    /// with each request. The client timeout is well past the per-request one the adapter applies, so the caller's
    /// limit is the one that fires and the message says which bound was hit.
    /// </remarks>
    private static HttpClient DiscoveryHttpClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = RemoteDiscoveryLimits.Default.MaxRedirects,
        })
        {
            Timeout = TimeSpan.FromMinutes(2),
        };

    /// <summary>Builds the service provider the CLI runs on.</summary>
    /// <returns>A configured provider. The caller owns its lifetime.</returns>
    internal static ServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<IFileSystem, FileSystem>();
        services.AddSingleton<IFrontmatterParser, YamlFrontmatterParser>();
        services.AddSingleton<ISkillConfigurationReader, YamlSkillConfigurationReader>();
        services.AddSingleton<IEvalCaseReader, Infrastructure.Yaml.YamlEvalCaseReader>();
        services.AddSingleton<IArchiveWriter, DeterministicZipArchiveWriter>();
        services.AddSingleton<IHashCalculator, Sha256HashCalculator>();

        services.AddSingleton<IAgentProviderRegistry, AgentProviderRegistry>();
        services.AddSingleton<IProviderCompatibilityChecker, ProviderCompatibilityChecker>();

        services.AddSingleton<IUserEnvironment, UserEnvironment>();

        // Provenance shells out to git for four read-only questions. The tool version is passed in here so one
        // place in the process decides what version SkillForge claims to be.
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<GitProvenanceReader>(provider => new GitProvenanceReader(
            provider.GetRequiredService<IProcessRunner>(),
            provider.GetRequiredService<TimeProvider>(),
            SkillForgeTool.Version));
        services.AddSingleton<IProvenanceReader>(provider => provider.GetRequiredService<GitProvenanceReader>());
        services.AddSingleton<IRepositoryFactsReader>(provider =>
            provider.GetRequiredService<GitProvenanceReader>());

        // Where an asset came from, for a whole tree rather than one packaged skill.
        services.AddSingleton<IDistributionManifestReader, JsonDistributionManifestReader>();
        services.AddSingleton<AssetFingerprinter>();
        services.AddSingleton<ProvenanceInspector>();

        // What a tree can reach, read through the parts that already answer that: discovery, the skill inspector
        // and the MCP readers. A second scanner would let 'update analyze' contradict 'inspect'.
        services.AddSingleton<CapabilitySurfaceScanner>();

        // One reader per format, one adapter per provider — the seam the roadmap asks for, so a provider that moves
        // a file or a protocol that changes touches one class rather than the inspector.
        services.AddSingleton<IMcpConfigurationReader, JsonMcpConfigurationReader>();
        services.AddSingleton<IMcpConfigurationReader, TomlMcpConfigurationReader>();

        services.AddSingleton<SkillInventoryScanner>();
        services.AddSingleton<McpConfigurationScanner>();
        services.AddSingleton<InstructionFileScanner>();
        services.AddSingleton<AgentToolScanner>();

        services.AddSingleton<IAgentToolAdapter, ClaudeCodeToolAdapter>();
        services.AddSingleton<IAgentToolAdapter, CodexToolAdapter>();
        services.AddSingleton<IAgentToolAdapter, CursorToolAdapter>();
        services.AddSingleton<IAgentToolAdapter, GitHubCopilotToolAdapter>();

        // MCP: the declaration checks are free and always run; the protocol adapters only speak when --probe-mcp asks.
        // One adapter per revision, newest first, so the core stays unbound to a protocol version (roadmap §30.6).
        services.AddSingleton<McpDeclarationInspector>();
        services.AddSingleton<IMcpProtocolAdapter>(_ => new Mcp20260728ProtocolAdapter(
            new HttpClient { Timeout = TimeSpan.FromSeconds(20) }));
        services.AddSingleton<IMcpProtocolAdapter>(_ => new Mcp20251125ProtocolAdapter(
            new HttpClient { Timeout = TimeSpan.FromSeconds(20) }));
        services.AddSingleton<McpProber>();

        // Declared-versus-runtime verification runs on that same prober. There is deliberately no second probing
        // stack: two of them would eventually disagree about a server, and the disagreement would be the output.
        services.AddSingleton<DiscoveryVerifier>();
        services.AddSingleton<McpFileInspector>();

        // Skills served over MCP: the same file inspection and the same prober decide which servers declare the
        // extension; the client below only speaks the extension's methods, on the shared JSON-RPC channel. Thirty
        // seconds rather than twenty because one resources/read may carry a skill file at the 16 MiB limit.
        services.AddSingleton<IMcpSkillsClient>(_ => new Mcp20260728SkillsClient(
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
        services.AddSingleton<McpSkillVerifier>();
        services.AddSingleton<McpSkillsInspector>();

        // Identity is read on top of the same file inspection: one parse, and a stdio server still never launched.
        services.AddSingleton<McpIdentityInspector>();

        // What is wired to what, over the readers that already answer each half of the question. The graph talks to
        // nothing: no protocol adapter is injected here, so no diagram can imply a probe that never happened.
        services.AddSingleton<GraphBuilder>();

        services.AddSingleton<IMigrationInspector, MigrationInspector>();

        // Remote discovery. Registered always and silent until a command hands it a registry: nothing here opens a
        // connection on its own, and there is deliberately no default registry to open one to.
        //
        // The redirect bound lives on the handler because redirect following happens below the adapter. The other
        // bounds — timeout, response size, result count, JSON depth — travel with each request, so a caller can
        // tighten them without a different client.
        // One adapter per registry dialect, both feeding the same verification layer. ARD and the MCP Registry are
        // separate discovery sources, not competing ones.
        services.AddSingleton<IRemoteResourceDiscoveryAdapter>(_ =>
            new ArdDiscoveryAdapter(DiscoveryHttpClient()));
        services.AddSingleton<IRemoteResourceDiscoveryAdapter>(_ =>
            new McpRegistryDiscoveryAdapter(DiscoveryHttpClient()));

        // Registered always, used only when a command is given a model. It opens no connection until
        // it is asked a question, so a run that never mentions a model stays entirely offline.
        services.AddSingleton<IModelRunnerFactory, HttpModelRunnerFactory>();
        services.AddSingleton<SkillCatalogue>();

        services.AddSingleton<ISkillLoader, SkillLoader>();
        services.AddSingleton<ISkillDiscovery, SkillDiscovery>();
        services.AddSingleton<ISkillInitializer, SkillInitializer>();
        services.AddSingleton<ISkillInspector, SkillInspector>();
        services.AddSingleton<ISkillPackager, SkillPackager>();

        services.AddSingleton<IPolicyReader, YamlPolicyReader>();

        services.AddSingleton<IValidationReportRenderer, ConsoleReportRenderer>();
        services.AddSingleton<IValidationReportSerializer, JsonReportSerializer>();
        services.AddSingleton<IValidationReportSerializer, SarifReportSerializer>();

        var fileSystem = new FileSystem();
        foreach (var rule in SkillValidationRules.CreateDefault(fileSystem))
        {
            services.AddSingleton(rule);
        }

        services.AddSingleton<ISkillValidator>(provider =>
            new SkillValidator(provider.GetServices<ISkillValidationRule>()));

        services.AddSingleton<ReportOutput>();
        services.AddSingleton<ValidateCommandRunner>();
        services.AddSingleton<InitCommandRunner>();
        services.AddSingleton<InspectCommandRunner>();
        services.AddSingleton<EvalCommandRunner>();
        services.AddSingleton<DiffCommandRunner>();
        services.AddSingleton<PackCommandRunner>();
        services.AddSingleton<MigrateInspectCommandRunner>();
        services.AddSingleton<PolicyCheckCommandRunner>();
        services.AddSingleton<PolicyDiffCommandRunner>();
        services.AddSingleton<McpCommandRunner>();
        services.AddSingleton<McpSkillsCommandRunner>();
        services.AddSingleton<ProvenanceCommandRunner>();
        services.AddSingleton<UpdateAnalyzeCommandRunner>();
        services.AddSingleton<IdentityCommandRunner>();
        services.AddSingleton<GraphCommandRunner>();
        services.AddSingleton<DiscoverCommandRunner>();
        services.AddSingleton<DiscoveryVerifyCommandRunner>();

        services.AddSingleton<IBoundedProcessRunner, BoundedProcessRunner>();
        services.AddSingleton<ICoordinationStore>(_ => new FileCoordinationStore(FileCoordinationStore.DefaultLocation()));
        services.AddSingleton<ISandboxRunner, SandboxTestRunner>();
        services.AddSingleton(_ => FakeAgentOptions.ForCurrentProcess());
        services.AddSingleton<IAgentProvider, FakeAgentProvider>();
        services.AddSingleton<IAgentProvider, ClaudeCodeAgentProvider>();
        services.AddSingleton<IAgentProvider, CodexAgentProvider>();
        services.AddSingleton<IAgentProvider, GeminiCliAgentProvider>();
        services.AddSingleton(_ => AgentsConsole.System());
        services.AddSingleton<AgentsCommandRunner>();
        services.AddSingleton<AgentsDemoRunner>();

        // ValidateOnBuild turns a missing or unresolvable registration into a failure here rather than when
        // the user runs a command. It is what makes the composition smoke test meaningful.
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }
}
