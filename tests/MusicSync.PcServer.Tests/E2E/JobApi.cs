using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using MusicSync.PcServer.Tests.Auth;
using MusicSync.Shared;

namespace MusicSync.PcServer.Tests.E2E;

/// <summary>Kroki klienta API wspólne dla testów przebiegu zadania: zlecenie, czekanie, pobranie pliku.</summary>
internal static class JobApi
{
    public static HttpClient CreateClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", MusicSyncServerFactory.TestApiKey);
        return client;
    }

    public static async Task<Guid> PostSpotDlJobAsync(HttpClient client, string url)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/jobs",
            new CreateJobRequest(url, DownloadEngine.SpotDl, "mp3"),
            MusicSyncJson.Options);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("jobId").GetGuid();
    }

    public static async Task<JobStatusResponse> WaitForFinishAsync(HttpClient client, Guid jobId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        JobStatusResponse? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await client.GetFromJsonAsync<JobStatusResponse>($"/api/jobs/{jobId:D}", MusicSyncJson.Options);
            if (last?.Status is JobStatus.Completed or JobStatus.PartiallyCompleted or JobStatus.Failed)
            {
                return last;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            $"Zadanie {jobId} nie skończyło się w {timeout}. Ostatni stan: {last?.Status}, '{last?.LastMessage}'.");
    }

    public static async Task<byte[]> DownloadFileAsync(HttpClient client, Guid jobId, string fileName)
    {
        using var response = await client.GetAsync($"/api/jobs/{jobId:D}/files/{Uri.EscapeDataString(fileName)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/mpeg", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadAsByteArrayAsync();
    }
}
