using System.Diagnostics;
using MusicSync.PcTray.Updates;

namespace MusicSync.PcTray.Tests.Updates;

/// <summary>Records the process it is asked to start and starts nothing (or throws what the test wants).</summary>
internal sealed class RecordingProcessStarter : IProcessStarter
{
    public List<ProcessStartInfo> Started { get; } = [];

    public Exception? Throw { get; set; }

    public void Start(ProcessStartInfo startInfo)
    {
        if (Throw is not null)
        {
            throw Throw;
        }

        Started.Add(startInfo);
    }
}

internal sealed class FakeReleaseSource(ReleaseLookup lookup) : IServerReleaseSource
{
    public ReleaseLookup Lookup { get; set; } = lookup;

    public int Calls { get; private set; }

    public Task<ReleaseLookup> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(Lookup);
    }

    public static FakeReleaseSource NewerRelease() => new(new ReleaseLookup(ReleaseLookupStatus.Found, ReleaseSamples.Release()));
}

/// <summary>A downloader that returns a fixed result; a verified result points to a real temporary file.</summary>
internal sealed class FakeDownloader(UpdateDownloadResult result) : IServerUpdateDownloader
{
    public int Calls { get; private set; }

    public TaskCompletionSource? Gate { get; set; }

    public async Task<UpdateDownloadResult> DownloadAsync(ServerRelease release, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        return result;
    }
}
