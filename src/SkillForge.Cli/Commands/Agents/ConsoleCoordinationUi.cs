using SkillForge.Application.Coordination;
using SkillForge.Domain.Coordination;

namespace SkillForge.Cli.Commands.Agents;

internal sealed class ConsoleCoordinationUi : ICoordinationObserver, IShareApprover
{
    internal const string RemoteWarning =
        "WARNING: real providers (Codex, Claude Code, Gemini CLI) send what you approve to their remote services. " +
        "The fake provider runs locally and sends nothing.";

    private readonly TextWriter _output;
    private readonly TextReader _input;
    private readonly bool _interactive;
    private readonly bool _approveAll;
    private readonly HashSet<string> _preApproved;
    private readonly Lock _gate = new();

    internal ConsoleCoordinationUi(TextWriter output, TextReader input, bool interactive, IEnumerable<string> preApproved, bool approveAll = false)
    {
        _output = output;
        _input = input;
        _interactive = interactive;
        _approveAll = approveAll;
        _preApproved = new HashSet<string>(preApproved, StringComparer.Ordinal);
    }

    public void Stage(string stage, string detail)
    {
        lock (_gate)
        {
            _output.WriteLine($"[{stage}] {detail}");
        }
    }

    public Task<bool> ApproveAsync(SharePayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var fingerprint = payload.Fingerprint();

        lock (_gate)
        {
            _output.WriteLine();
            _output.WriteLine($"── Share preview · {payload.Participant.Name} ({payload.Participant.Kind}, account: {payload.Account ?? "-"}) · phase: {payload.Phase} · role: {payload.Participant.Role} ──");
            _output.WriteLine(payload.Participant.Kind == ProviderKind.Fake
                ? "Destination: local fake process (nothing leaves this machine)."
                : "Destination: REMOTE provider service. " + RemoteWarning);
            _output.WriteLine($"Task: {Shorten(payload.Task, 300)}");
            if (payload.AcceptanceCriteria.Length > 0)
            {
                _output.WriteLine($"Acceptance criteria: {Shorten(payload.AcceptanceCriteria, 300)}");
            }

            _output.WriteLine("Files:");
            foreach (var file in payload.Files)
            {
                _output.WriteLine($"  {file.Path}  sha256:{file.Sha256[..12]}  {file.Content.Length} chars");
            }

            if (payload.Findings.Count > 0)
            {
                _output.WriteLine($"Structured findings shared: {payload.Findings.Count}");
                foreach (var finding in payload.Findings)
                {
                    _output.WriteLine($"  {finding.File}:{finding.Line} [{finding.Agent}] {Shorten(finding.Recommendation, 120)}");
                }
            }

            if (payload.Diff is not null)
            {
                _output.WriteLine($"Diff shared: {payload.Diff.Split('\n').Length} lines");
            }

            foreach (var objection in payload.Objections)
            {
                _output.WriteLine($"Objection shared: {Shorten(objection, 160)}");
            }

            _output.WriteLine($"Approval fingerprint: {fingerprint}");

            if (_approveAll || _preApproved.Contains(fingerprint))
            {
                _output.WriteLine("Approved.");
                return Task.FromResult(true);
            }

            if (!_interactive)
            {
                _output.WriteLine($"Not approved (non-interactive). Pass --approve {fingerprint} to send exactly this content.");
                return Task.FromResult(false);
            }

            return Task.FromResult(Ask($"Send this to {payload.Participant.Name}? [y/N] "));
        }
    }

    internal bool Confirm(string question)
    {
        lock (_gate)
        {
            if (_approveAll)
            {
                _output.WriteLine(question + "yes (--yes)");
                return true;
            }

            return _interactive && Ask(question);
        }
    }

    private bool Ask(string question)
    {
        _output.Write(question);
        _output.Flush();
        var answer = _input.ReadLine()?.Trim();
        return string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
            || string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
    }

    private static string Shorten(string text, int length) =>
        text.Length <= length ? text : text[..length] + "…";
}
