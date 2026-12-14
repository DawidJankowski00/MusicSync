using System.Text;
using System.Text.Json;

namespace MusicSync.PcServer.Auth;

/// <summary>One saved device entry. The primary device has no key here: its key is <c>Server:ApiKey</c>.</summary>
public sealed record StoredDevice(
    string Id,
    string Name,
    string? Key,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastSeenUtc,
    bool IsPrimary = false);

/// <summary>Saved list of paired devices.</summary>
public interface IDeviceStore
{
    IReadOnlyList<StoredDevice> Load();

    void Save(IReadOnlyList<StoredDevice> devices);
}

/// <summary>
/// Paired devices in <c>devices.json</c> next to <c>appsettings.Local.json</c>. A separate file so that
/// last-seen updates never rewrite the settings the Windows tray app edits. Written atomically.
/// </summary>
public sealed class JsonDeviceStore : IDeviceStore
{
    public const string FileName = "devices.json";
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public JsonDeviceStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
    }

    public string FilePath { get; }

    /// <summary>Reads the list; a missing or empty file is an empty list. A damaged file is an error, so no phone is lost silently.</summary>
    public IReadOnlyList<StoredDevice> Load()
    {
        if (!File.Exists(FilePath))
        {
            return [];
        }

        var json = File.ReadAllText(FilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var data = JsonSerializer.Deserialize<DeviceFile>(json, JsonOptions);
            return data?.Devices?.Where(d => d is not null && !string.IsNullOrWhiteSpace(d.Id)).ToList() ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"The paired devices file '{FilePath}' is damaged. Fix it or delete it (phones then pair again).", ex);
        }
    }

    public void Save(IReadOnlyList<StoredDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var payload = JsonSerializer.Serialize(new DeviceFile(CurrentVersion, [.. devices]), JsonOptions);
            File.WriteAllText(tempPath, payload + Environment.NewLine, Utf8NoBom);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private sealed record DeviceFile(int Version, List<StoredDevice>? Devices);
}

/// <summary>Keeps the list in memory only (unit tests, or a server without a config folder).</summary>
public sealed class InMemoryDeviceStore : IDeviceStore
{
    private IReadOnlyList<StoredDevice> _devices = [];

    public int SaveCount { get; private set; }

    public IReadOnlyList<StoredDevice> Load() => _devices;

    public void Save(IReadOnlyList<StoredDevice> devices)
    {
        _devices = [.. devices];
        SaveCount++;
    }
}
