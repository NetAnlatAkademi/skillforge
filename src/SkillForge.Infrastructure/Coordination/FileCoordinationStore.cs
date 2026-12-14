using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class FileCoordinationStore : ICoordinationStore
{
    public const string HomeVariable = "SKILLFORGE_AGENTS_HOME";

    private const UnixFileMode OwnerDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private static readonly JsonSerializerOptions LineOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public FileCoordinationStore(string location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location);
        Location = Path.GetFullPath(location);
    }

    public string Location { get; }

    public static string DefaultLocation()
    {
        var overridden = Environment.GetEnvironmentVariable(HomeVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return overridden;
        }

        var baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (OperatingSystem.IsMacOS())
        {
            baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
        }

        return Path.Combine(baseDirectory, "SkillForge", "agents");
    }

    public async Task<CoordinationSettings> LoadAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(Location, "settings.json");
        if (!File.Exists(path))
        {
            return CoordinationSettings.Default;
        }

        await using var stream = File.OpenRead(path);
        var settings = await JsonSerializer.DeserializeAsync<CoordinationSettings>(stream, Options, cancellationToken).ConfigureAwait(false)
            ?? CoordinationSettings.Default;

        return settings.FindProfile(CoordinationProfile.OfflineDemoName) is null
            ? settings with { Profiles = [CoordinationProfile.OfflineDemo, .. settings.Profiles] }
            : settings;
    }

    public async Task SaveAsync(CoordinationSettings settings, CancellationToken cancellationToken)
    {
        EnsureDirectory(Location);
        await WriteAsync(Path.Combine(Location, "settings.json"), JsonSerializer.Serialize(settings, Options), cancellationToken).ConfigureAwait(false);
    }

    public async Task AppendRunAsync(string profile, string projectRoot, RunLogEntry entry, CancellationToken cancellationToken)
    {
        var directory = RunDirectory(profile, projectRoot);
        EnsureDirectory(directory);
        var path = Path.Combine(directory, "runs.jsonl");
        var isNew = !File.Exists(path);
        await File.AppendAllTextAsync(path, JsonSerializer.Serialize(entry, LineOptions) + "\n", cancellationToken).ConfigureAwait(false);
        if (isNew && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerFile);
        }
    }

    public async Task<IReadOnlyList<RunLogEntry>> ReadRunsAsync(string profile, string projectRoot, CancellationToken cancellationToken)
    {
        var path = Path.Combine(RunDirectory(profile, projectRoot), "runs.jsonl");
        if (!File.Exists(path))
        {
            return [];
        }

        var entries = new List<RunLogEntry>();
        foreach (var line in await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false))
        {
            if (line.Length > 0 && JsonSerializer.Deserialize<RunLogEntry>(line, LineOptions) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    public async Task SaveSummaryAsync(string profile, string projectRoot, string runId, string summaryJson, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(RunDirectory(profile, projectRoot), "summaries");
        EnsureDirectory(directory);
        await WriteAsync(Path.Combine(directory, SafeName(runId) + ".json"), summaryJson, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeAsync(string profile, string projectRoot, int retentionDays, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (retentionDays <= 0)
        {
            return 0;
        }

        var cutoff = now.AddDays(-retentionDays);
        var entries = await ReadRunsAsync(profile, projectRoot, cancellationToken).ConfigureAwait(false);
        var kept = entries.Where(entry => entry.StartedAt >= cutoff).ToList();
        var removed = entries.Count - kept.Count;
        if (removed == 0)
        {
            return 0;
        }

        var directory = RunDirectory(profile, projectRoot);
        await WriteAsync(
            Path.Combine(directory, "runs.jsonl"),
            string.Concat(kept.Select(entry => JsonSerializer.Serialize(entry, LineOptions) + "\n")),
            cancellationToken).ConfigureAwait(false);

        foreach (var entry in entries.Except(kept))
        {
            var summary = Path.Combine(directory, "summaries", SafeName(entry.RunId) + ".json");
            if (File.Exists(summary))
            {
                File.Delete(summary);
            }
        }

        return removed;
    }

    public Task<int> DeleteAsync(string? profile, string? projectRoot, CancellationToken cancellationToken)
    {
        var target = profile is null
            ? Path.Combine(Location, "runs")
            : projectRoot is null
                ? Path.Combine(Location, "runs", SafeName(profile))
                : RunDirectory(profile, projectRoot);

        if (!Directory.Exists(target))
        {
            return Task.FromResult(0);
        }

        var count = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Count();
        Directory.Delete(target, recursive: true);
        return Task.FromResult(count);
    }

    public Task<bool> IsAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken) =>
        Task.FromResult(File.Exists(Path.Combine(RunDirectory(profile, projectRoot), "applied", SafeName(runId))));

    public async Task MarkAppliedAsync(string profile, string projectRoot, string runId, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(RunDirectory(profile, projectRoot), "applied");
        EnsureDirectory(directory);
        await WriteAsync(Path.Combine(directory, SafeName(runId)), DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
    }

    public static string ProjectId(string projectRoot) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectRoot))))[..16];

    private string RunDirectory(string profile, string projectRoot) =>
        Path.Combine(Location, "runs", SafeName(profile), ProjectId(projectRoot));

    private static string SafeName(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '_');
        }

        return builder.ToString();
    }

    private static void EnsureDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, OwnerDirectory);
        }
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, content, cancellationToken).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporary, OwnerFile);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
