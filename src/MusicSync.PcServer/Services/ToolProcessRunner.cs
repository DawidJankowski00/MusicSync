using System.Diagnostics;

namespace MusicSync.PcServer.Services;

/// <summary>
/// Przechwycony wynik uruchomienia procesu narzędzia CLI.
/// </summary>
public sealed record ToolProcessOutput(
    int ExitCode,
    string StandardOutput,
    string StandardError);

/// <summary>
/// Abstrakcja uruchamiania procesów narzędzi zewnętrznych bez powłoki systemowej.
/// </summary>
public interface IToolProcessRunner
{
    Task<ToolProcessOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Domyślna implementacja <see cref="IToolProcessRunner"/> oparta na <see cref="Process"/>.
/// </summary>
public sealed class SystemToolProcessRunner : IToolProcessRunner
{
    public async Task<ToolProcessOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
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

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return new ToolProcessOutput(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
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
                // Najlepsza próba zakończenia procesu przy anulowaniu żądania.
            }

            throw;
        }
    }
}
