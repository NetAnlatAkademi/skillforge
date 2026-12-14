namespace SkillForge.Domain.Coordination;

public sealed record ProviderBinding(
    ProviderKind Kind,
    string? AccountId,
    string? ConfigDirectory,
    bool Enabled);

public sealed record CoordinationProfile(
    string Name,
    ProfileKind Kind,
    IReadOnlyList<ProviderBinding> Providers)
{
    public const string OfflineDemoName = "offline-demo";

    public static CoordinationProfile OfflineDemo { get; } = new(
        OfflineDemoName,
        ProfileKind.OfflineDemo,
        [new ProviderBinding(ProviderKind.Fake, "offline", null, true)]);

    public ProviderBinding? Find(ProviderKind kind) =>
        Providers.FirstOrDefault(provider => provider.Kind == kind && provider.Enabled);
}

public sealed record ProjectBinding(
    string ProjectRoot,
    string ProfileName,
    IReadOnlyList<string> AllowedFiles,
    IReadOnlyList<string> TestCommand,
    int RetentionDays,
    bool KeepSummary);

public sealed record CoordinationSettings(
    bool Enabled,
    IReadOnlyList<CoordinationProfile> Profiles,
    IReadOnlyList<ProjectBinding> Projects)
{
    public static CoordinationSettings Default { get; } = new(false, [CoordinationProfile.OfflineDemo], []);

    public CoordinationProfile? FindProfile(string name) =>
        Profiles.FirstOrDefault(profile => string.Equals(profile.Name, name, StringComparison.Ordinal));
}
