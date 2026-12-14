using System.Security.Cryptography;
using System.Text;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcServer.Auth;

/// <summary>A paired phone as shown to the owner (never with its key).</summary>
public sealed record PairedDevice(
    string Id,
    string Name,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastSeenUtc,
    bool IsPrimary);

/// <summary>A newly added phone and its key, which is shown only this once.</summary>
public sealed record NewDevice(PairedDevice Device, string ApiKey);

/// <summary>
/// Phones allowed to use the API, each with its own key. The primary device is the key from
/// <c>Server:ApiKey</c> (the key the Windows tray app shows and the phone paired before this list existed);
/// it can be renamed but is changed only where it is configured. Other devices can be added, renamed and revoked.
/// Thread-safe; changes are saved through <see cref="IDeviceStore"/>.
/// </summary>
public sealed class DeviceRegistry
{
    public const string PrimaryDeviceId = "primary";
    public const string DefaultPrimaryName = "First phone";
    public const int MaxNameLength = 60;

    /// <summary>Last-seen is saved at most this often per device, so every request does not write a file.</summary>
    public static readonly TimeSpan LastSeenInterval = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly IDeviceStore _store;
    private readonly TimeProvider _time;
    private readonly string _primaryKey;
    private readonly List<StoredDevice> _devices;

    public DeviceRegistry(string? primaryApiKey, IDeviceStore? store = null, TimeProvider? timeProvider = null)
    {
        _primaryKey = primaryApiKey?.Trim() ?? string.Empty;
        _store = store ?? new InMemoryDeviceStore();
        _time = timeProvider ?? TimeProvider.System;

        var loaded = _store.Load()
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
        _devices = [.. loaded.Where(d => !d.IsPrimary && !string.Equals(d.Id, PrimaryDeviceId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(d.Key))];

        // Migration: the single key of earlier versions becomes the device "First phone".
        var primary = loaded.FirstOrDefault(d => d.IsPrimary || string.Equals(d.Id, PrimaryDeviceId, StringComparison.Ordinal));
        if (_primaryKey.Length > 0)
        {
            _devices.Insert(0, (primary ?? new StoredDevice(PrimaryDeviceId, DefaultPrimaryName, null, _time.GetUtcNow(), null))
                with { Id = PrimaryDeviceId, Key = null, IsPrimary = true });
        }
    }

    /// <summary>All active devices, the primary first.</summary>
    public IReadOnlyList<PairedDevice> List()
    {
        lock (_gate)
        {
            return _devices.Select(ToPublic).ToList();
        }
    }

    /// <summary>Adds a phone with a new random key and returns the key (it is not shown again).</summary>
    public NewDevice Add(string name)
    {
        var cleanName = CleanName(name);
        lock (_gate)
        {
            string key;
            do
            {
                key = ApiKeyGenerator.Generate();
            }
            while (string.Equals(key, _primaryKey, StringComparison.Ordinal) || _devices.Any(d => d.Key == key));

            var device = new StoredDevice(Guid.NewGuid().ToString("N"), cleanName, key, _time.GetUtcNow(), null);
            _devices.Add(device);
            SaveLocked();
            return new NewDevice(ToPublic(device), key);
        }
    }

    /// <summary>Renames a device; false when there is no such device.</summary>
    public bool Rename(string id, string name)
    {
        var cleanName = CleanName(name);
        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0)
            {
                return false;
            }

            _devices[index] = _devices[index] with { Name = cleanName };
            SaveLocked();
            return true;
        }
    }

    /// <summary>
    /// Removes a device, so its key gets 401 from now on; false when there is no such device. The primary device
    /// cannot be revoked here: its key is <c>Server:ApiKey</c> and is changed in the server configuration.
    /// </summary>
    public bool Revoke(string id)
    {
        lock (_gate)
        {
            var index = IndexOf(id);
            if (index < 0)
            {
                return false;
            }

            if (_devices[index].IsPrimary)
            {
                throw new InvalidOperationException(
                    "The first phone uses the server key (Server:ApiKey); change that key in the server configuration instead.");
            }

            _devices.RemoveAt(index);
            SaveLocked();
            return true;
        }
    }

    /// <summary>
    /// The device that owns <paramref name="providedKey"/>, or null. Every key is compared in constant time and all
    /// of them are checked, so the response time does not tell which key (or how much of it) matched.
    /// Updates the device's last-seen time (saved at most once per <see cref="LastSeenInterval"/>).
    /// </summary>
    public PairedDevice? Authenticate(string? providedKey)
    {
        if (string.IsNullOrEmpty(providedKey))
        {
            return null;
        }

        var provided = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey));
        lock (_gate)
        {
            var match = -1;
            for (var i = 0; i < _devices.Count; i++)
            {
                var key = _devices[i].IsPrimary ? _primaryKey : _devices[i].Key;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (CryptographicOperations.FixedTimeEquals(provided, SHA256.HashData(Encoding.UTF8.GetBytes(key))) && match < 0)
                {
                    match = i;
                }
            }

            if (match < 0)
            {
                return null;
            }

            var now = _time.GetUtcNow();
            var device = _devices[match];
            if (device.LastSeenUtc is not { } seen || now - seen >= LastSeenInterval)
            {
                _devices[match] = device = device with { LastSeenUtc = now };
                TrySaveLocked();
            }

            return ToPublic(device);
        }
    }

    private int IndexOf(string? id) =>
        string.IsNullOrWhiteSpace(id) ? -1 : _devices.FindIndex(d => string.Equals(d.Id, id.Trim(), StringComparison.Ordinal));

    private void SaveLocked() => _store.Save([.. _devices]);

    private void TrySaveLocked()
    {
        try
        {
            SaveLocked();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Last-seen is informative; a failed write must not refuse a phone with a valid key.
        }
    }

    private static string CleanName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("A device name is required.", nameof(name));
        }

        return trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    private static PairedDevice ToPublic(StoredDevice device) =>
        new(device.Id, device.Name, device.CreatedAtUtc, device.LastSeenUtc, device.IsPrimary);
}
