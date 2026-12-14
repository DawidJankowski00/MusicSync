using System.Net;
using Microsoft.Extensions.DependencyInjection;
using MusicSync.PcServer.Auth;

namespace MusicSync.PcServer.Tests.Auth;

/// <summary>Several phones, each with its own key: add, rename, revoke, migration of the single key and last-seen.</summary>
public sealed class DeviceRegistryTests : IDisposable
{
    private const string PrimaryKey = "PRIMARYKEY23456789ABCDEF";
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-devices-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Start);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void The_single_key_of_earlier_versions_becomes_the_first_phone_and_still_works()
    {
        var registry = new DeviceRegistry(PrimaryKey, Store(), _time);

        var device = Assert.Single(registry.List());
        Assert.Equal((DeviceRegistry.PrimaryDeviceId, DeviceRegistry.DefaultPrimaryName, true), (device.Id, device.Name, device.IsPrimary));
        Assert.Equal(DeviceRegistry.PrimaryDeviceId, registry.Authenticate(PrimaryKey)?.Id);
        Assert.Null(registry.Authenticate(PrimaryKey + "X"));
        Assert.Null(registry.Authenticate(""));
    }

    [Fact]
    public void Added_phones_get_their_own_keys_and_a_revoked_key_is_refused_while_the_others_keep_working()
    {
        var registry = new DeviceRegistry(PrimaryKey, Store(), _time);

        var mum = registry.Add("  Mum's phone ");
        var kid = registry.Add("Kid");

        Assert.NotEqual(mum.ApiKey, kid.ApiKey);
        Assert.Equal("Mum's phone", mum.Device.Name);
        Assert.Equal(mum.Device.Id, registry.Authenticate(mum.ApiKey)?.Id);
        Assert.True(registry.Revoke(mum.Device.Id));
        Assert.Null(registry.Authenticate(mum.ApiKey));
        Assert.Equal(kid.Device.Id, registry.Authenticate(kid.ApiKey)?.Id);
        Assert.NotNull(registry.Authenticate(PrimaryKey));
        Assert.False(registry.Revoke(mum.Device.Id));
        Assert.Equal([DeviceRegistry.PrimaryDeviceId, kid.Device.Id], registry.List().Select(d => d.Id));
    }

    [Fact]
    public void Devices_names_and_revocations_survive_a_restart_through_the_file()
    {
        var first = new DeviceRegistry(PrimaryKey, Store(), _time);
        var mum = first.Add("Mum");
        var kid = first.Add("Kid");
        first.Rename(DeviceRegistry.PrimaryDeviceId, "Dad");
        first.Revoke(kid.Device.Id);

        var second = new DeviceRegistry(PrimaryKey, Store(), _time);

        Assert.Equal(["Dad", "Mum"], second.List().Select(d => d.Name));
        Assert.Equal(mum.Device.Id, second.Authenticate(mum.ApiKey)?.Id);
        Assert.Null(second.Authenticate(kid.ApiKey));
        Assert.DoesNotContain(PrimaryKey, File.ReadAllText(Path.Combine(_tempDir, JsonDeviceStore.FileName)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_first_phone_cannot_be_revoked_here_and_names_are_required()
    {
        var registry = new DeviceRegistry(PrimaryKey, Store(), _time);

        Assert.Throws<InvalidOperationException>(() => registry.Revoke(DeviceRegistry.PrimaryDeviceId));
        Assert.Throws<ArgumentException>(() => registry.Add("   "));
        Assert.False(registry.Rename("missing", "Name"));
        Assert.Equal(DeviceRegistry.MaxNameLength, registry.Add(new string('a', 100)).Device.Name.Length);
    }

    [Fact]
    public void Last_seen_is_saved_at_most_once_a_minute()
    {
        var store = new InMemoryDeviceStore();
        var registry = new DeviceRegistry(PrimaryKey, store, _time);
        var saves = store.SaveCount;

        registry.Authenticate(PrimaryKey);
        _time.Advance(TimeSpan.FromSeconds(30));
        registry.Authenticate(PrimaryKey);
        Assert.Equal(saves + 1, store.SaveCount);
        Assert.Equal(Start, registry.List()[0].LastSeenUtc);

        _time.Advance(TimeSpan.FromSeconds(31));
        registry.Authenticate(PrimaryKey);
        Assert.Equal(saves + 2, store.SaveCount);
        Assert.Equal(Start.AddSeconds(61), registry.List()[0].LastSeenUtc);
    }

    [Fact]
    public async Task Concurrent_requests_and_changes_keep_every_active_key_working()
    {
        var registry = new DeviceRegistry(PrimaryKey, Store(), _time);
        var keep = registry.Add("Keep");

        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            for (var n = 0; n < 50; n++)
            {
                Assert.NotNull(registry.Authenticate(keep.ApiKey));
                Assert.NotNull(registry.Authenticate(PrimaryKey));
                var temp = registry.Add($"Temp {i}-{n}");
                Assert.True(registry.Revoke(temp.Device.Id));
                Assert.Null(registry.Authenticate(temp.ApiKey));
            }
        }));
        await Task.WhenAll(tasks);

        Assert.Equal(2, registry.List().Count);
        Assert.Equal(2, new DeviceRegistry(PrimaryKey, Store(), _time).List().Count);
    }

    [Fact]
    public void A_damaged_devices_file_is_reported_instead_of_silently_dropping_phones()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, JsonDeviceStore.FileName), "{ not json");

        Assert.Throws<InvalidDataException>(() => new DeviceRegistry(PrimaryKey, Store(), _time));
    }

    [Fact]
    public async Task Through_http_an_added_phone_passes_and_after_revoking_it_gets_401_while_the_old_key_still_works()
    {
        using var factory = new MusicSyncServerFactory(extraSettings: new Dictionary<string, string?>
        {
            ["Server:DevicesFile"] = Path.Combine(_tempDir, JsonDeviceStore.FileName)
        });
        using var client = factory.CreateClient();
        var registry = factory.Services.GetRequiredService<DeviceRegistry>();
        var phone = registry.Add("Second phone");

        Assert.NotEqual(HttpStatusCode.Unauthorized, await GetJobsAsync(client, phone.ApiKey));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await GetJobsAsync(client, MusicSyncServerFactory.TestApiKey));
        registry.Revoke(phone.Device.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetJobsAsync(client, phone.ApiKey));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await GetJobsAsync(client, MusicSyncServerFactory.TestApiKey));
        Assert.True(File.Exists(Path.Combine(_tempDir, JsonDeviceStore.FileName)));
    }

    private static async Task<HttpStatusCode> GetJobsAsync(HttpClient client, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        request.Headers.Add(ApiKeyMiddleware.HeaderName, key);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private JsonDeviceStore Store() => new(Path.Combine(_tempDir, JsonDeviceStore.FileName));
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
