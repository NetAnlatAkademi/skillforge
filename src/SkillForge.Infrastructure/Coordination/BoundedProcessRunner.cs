using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using SkillForge.Application.Coordination;

namespace SkillForge.Infrastructure.Coordination;

public sealed class BoundedProcessRunner : IBoundedProcessRunner
{
    public async Task<BoundedProcessResult> RunAsync(BoundedProcessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startInfo = new ProcessStartInfo(request.FileName)
        {
            WorkingDirectory = request.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Clear();
        foreach (var (name, value) in request.Environment)
        {
            startInfo.Environment[name] = value;
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new BoundedProcessResult(BoundedProcessStatus.NotStarted, -1, string.Empty, string.Empty);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return new BoundedProcessResult(BoundedProcessStatus.NotStarted, -1, string.Empty, exception.Message);
        }

        using var limit = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(request.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token, timeout.Token);

        var budget = new OutputBudget(request.MaxOutputBytes, limit);
        var standardOutput = ReadBoundedAsync(process.StandardOutput, budget, linked.Token);
        var standardError = ReadBoundedAsync(process.StandardError, budget, linked.Token);

        try
        {
            if (request.StandardInput is not null)
            {
                await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), linked.Token).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        catch (OperationCanceledException)
        {
        }

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            var output = await standardOutput.ConfigureAwait(false);
            var error = await standardError.ConfigureAwait(false);
            if (budget.Exceeded)
            {
                return new BoundedProcessResult(BoundedProcessStatus.OutputTooLarge, process.ExitCode, string.Empty, string.Empty);
            }

            return new BoundedProcessResult(BoundedProcessStatus.Exited, process.ExitCode, output, error);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            var status = budget.Exceeded
                ? BoundedProcessStatus.OutputTooLarge
                : cancellationToken.IsCancellationRequested ? BoundedProcessStatus.Cancelled : BoundedProcessStatus.TimedOut;
            return new BoundedProcessResult(status, -1, string.Empty, string.Empty);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, OutputBudget budget, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var buffer = new char[8192];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (!budget.Take(Encoding.UTF8.GetByteCount(buffer, 0, read)))
                {
                    return string.Empty;
                }

                builder.Append(buffer, 0, read);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }

        return builder.ToString();
    }

    private sealed class OutputBudget(int maxBytes, CancellationTokenSource limit)
    {
        private long _used;

        public bool Exceeded { get; private set; }

        public bool Take(int bytes)
        {
            if (Interlocked.Add(ref _used, bytes) <= maxBytes)
            {
                return true;
            }

            Exceeded = true;
            limit.Cancel();
            return false;
        }
    }
}
