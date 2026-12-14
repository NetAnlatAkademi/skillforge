using System.Text;
using SkillForge.Application.Abstractions;

namespace SkillForge.Application.Coordination;

public enum ApplyOutcome
{
    Applied,
    AlreadyApplied,
    ContentChanged,
    Refused,
}

public sealed record ApplyResult(ApplyOutcome Outcome, string? Detail);

public sealed class CoordinationApplier
{
    private readonly ICoordinationStore _store;
    private readonly IFileSystem _fileSystem;
    private readonly IHashCalculator _hash;
    private readonly ShareGuard _guard;

    public CoordinationApplier(ICoordinationStore store, IFileSystem fileSystem, IHashCalculator hash)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _hash = hash ?? throw new ArgumentNullException(nameof(hash));
        _guard = new ShareGuard(fileSystem);
    }

    public async Task<ApplyResult> ApplyAsync(string projectRoot, CoordinationReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.CanApply || report.ProfileName is null)
        {
            return new ApplyResult(ApplyOutcome.Refused, "the run did not produce an applicable, verified patch");
        }

        var root = _fileSystem.GetFullPath(projectRoot);
        if (await _store.IsAppliedAsync(report.ProfileName, root, report.RunId, cancellationToken).ConfigureAwait(false))
        {
            return new ApplyResult(ApplyOutcome.AlreadyApplied, report.RunId);
        }

        var paths = report.PatchedFiles.Select(file => file.Path).ToList();
        var check = _guard.Check(root, paths, paths);
        if (!check.IsClean)
        {
            return new ApplyResult(ApplyOutcome.Refused, string.Join(", ", check.Rejected.Select(item => $"{item.Path}: {item.Code}")));
        }

        var pending = new List<PatchedFile>();
        foreach (var file in report.PatchedFiles)
        {
            var bytes = await _fileSystem.ReadAllBytesAsync(Path.Combine(root, file.Path), cancellationToken).ConfigureAwait(false);
            var current = _hash.ComputeSha256(bytes);
            if (string.Equals(current, _hash.ComputeSha256(Encoding.UTF8.GetBytes(file.NewContent)), StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(current, file.BaselineSha256, StringComparison.Ordinal))
            {
                return new ApplyResult(ApplyOutcome.ContentChanged, $"{file.Path} changed after the agents saw it; run the review again");
            }

            pending.Add(file);
        }

        foreach (var file in pending)
        {
            await _fileSystem.WriteAllTextAsync(Path.Combine(root, file.Path), file.NewContent, cancellationToken).ConfigureAwait(false);
        }

        await _store.MarkAppliedAsync(report.ProfileName, root, report.RunId, cancellationToken).ConfigureAwait(false);
        return new ApplyResult(pending.Count == 0 ? ApplyOutcome.AlreadyApplied : ApplyOutcome.Applied, string.Join(", ", pending.Select(file => file.Path)));
    }
}
