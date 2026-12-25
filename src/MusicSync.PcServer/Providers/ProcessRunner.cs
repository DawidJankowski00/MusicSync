using System.Diagnostics;
using System.Text;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Wynik działania strumieniowanego procesu CLI.
/// </summary>
public sealed record ProcessRunResult(
    int ExitCode,
    string? LastOutputLine,
    string? LastErrorLine);

/// <summary>
/// Uruchamia proces zewnętrzny bez powłoki i raportuje na bieżąco linie stdout/stderr.
/// </summary>
public interface IStreamingProcessRunner
{
    Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Implementacja <see cref="IStreamingProcessRunner"/> z bezpiecznym przekazywaniem argumentów (<c>ArgumentList</c>)
/// oraz natychmiastowym zatrzymywaniem drzewa procesu na anulowanie.
/// </summary>
public sealed class ProcessRunner : IStreamingProcessRunner
{
    /// <summary>How long a killed process gets to disappear before the cancellation is reported.</summary>
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

    public async Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        cancellationToken.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start process '{fileName}'.");

        // Na Windows ReadLineAsync może wisieć do zamknięcia potoków przez potomka — ubijamy drzewo procesu od razu przy anulowaniu.
        using var cancelRegistration = cancellationToken.Register(() => TryKillProcessTree(process));

        var stdoutTask = ReadLinesAsync(process.StandardOutput, onOutputLine, cancellationToken);
        var stderrTask = ReadLinesAsync(process.StandardError, onOutputLine, cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var lastStdout = await stdoutTask.ConfigureAwait(false);
            var lastStderr = await stderrTask.ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessRunResult(process.ExitCode, lastStdout, lastStderr);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            // Killing only asks the system to end the process; until it is gone, it keeps its files open. WaitForExitAsync is not
            // enough: on Windows the exit code is there, and it returns, before the process has really ended.
            await ObserveQuietlyAsync(Task.Run(() => process.WaitForExit(KillTimeout), CancellationToken.None)).ConfigureAwait(false);
            await ObserveQuietlyAsync(stdoutTask).ConfigureAwait(false);
            await ObserveQuietlyAsync(stderrTask).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<string?> ReadLinesAsync(
        StreamReader reader,
        Action<string>? onOutputLine,
        CancellationToken cancellationToken)
    {
        string? lastNonEmpty = null;
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            lastNonEmpty = trimmed;
            onOutputLine?.Invoke(trimmed);
        }

        return lastNonEmpty;
    }

    private static async Task ObserveQuietlyAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // Ignorujemy wyjątki zamykanych strumieni po anulowaniu i zabiciu procesu.
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Najlepsza próba zatrzymania procesu potomnego przy anulowaniu.
        }
    }
}
