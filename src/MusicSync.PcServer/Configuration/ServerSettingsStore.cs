using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync.PcServer.Configuration;

/// <summary>
/// Odczyt i atomowy zapis ustawień serwera (<c>Server:ApiKey</c>, <c>Server:Port</c>, <c>Server:Discovery</c>)
/// z zachowaniem wszystkich pozostałych sekcji i pól w <c>appsettings.Local.json</c> (np. <c>SpotifyDirect</c>, <c>SpotDl</c>).
/// </summary>
public sealed class ServerSettingsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonDocumentOptions ParseDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true
    };

    public ServerSettingsStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Ścieżka pliku ustawień nie może być pusta.", nameof(filePath));
        }

        FilePath = Path.GetFullPath(filePath);
    }

    public string FilePath { get; }

    public static ServerSettingsStore CreateDefault(string? configDirectory = null) =>
        new(ServerPaths.GetUserSettingsFilePath(configDirectory));

    public ServerSettings Load()
    {
        if (!File.Exists(FilePath))
        {
            return new ServerSettings();
        }

        var json = File.ReadAllText(FilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ServerSettings();
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, ParseDocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Plik ustawień '{FilePath}' zawiera nieprawidłowy JSON.", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Plik ustawień '{FilePath}' musi mieć obiekt JSON jako korzeń.");
            }

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "Server", out var server)
                || server.ValueKind != JsonValueKind.Object)
            {
                return new ServerSettings();
            }

            var apiKey = TryGetPropertyIgnoreCase(server, "ApiKey", out var apiKeyEl)
                && apiKeyEl.ValueKind == JsonValueKind.String
                    ? apiKeyEl.GetString() ?? string.Empty
                    : string.Empty;

            var port = TryGetValidPort(server, "Port", ServerPaths.DefaultPort);

            var discoveryEnabled = true;
            var discoveryPort = ServerPaths.DefaultDiscoveryPort;
            if (TryGetPropertyIgnoreCase(server, "Discovery", out var discovery)
                && discovery.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(discovery, "Enabled", out var enabledEl)
                    && enabledEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    discoveryEnabled = enabledEl.GetBoolean();
                }

                discoveryPort = TryGetValidPort(discovery, "Port", ServerPaths.DefaultDiscoveryPort);
            }

            return new ServerSettings(
                apiKey,
                port,
                new ServerDiscoverySettings(discoveryEnabled, discoveryPort));
        }
    }

    public void Save(ServerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidatePort(settings.Port, "Port");
        ValidatePort(settings.Discovery.Port, "Discovery.Port");

        var root = LoadExistingRootForUpdate();
        var server = GetOrCreateChildObjectIgnoreCase(root, "Server");
        SetPropertyIgnoreCase(server, "ApiKey", JsonValue.Create(settings.ApiKey ?? string.Empty));
        SetPropertyIgnoreCase(server, "Port", JsonValue.Create(settings.Port));

        var discovery = GetOrCreateChildObjectIgnoreCase(server, "Discovery");
        SetPropertyIgnoreCase(discovery, "Enabled", JsonValue.Create(settings.Discovery.Enabled));
        SetPropertyIgnoreCase(discovery, "Port", JsonValue.Create(settings.Discovery.Port));

        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);

        var fileName = Path.GetFileName(FilePath);
        var tempPath = Path.Combine(directory, $".{fileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var payload = root.ToJsonString(WriteJsonOptions) + Environment.NewLine;
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8NoBom))
            {
                writer.Write(payload);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private JsonObject LoadExistingRootForUpdate()
    {
        if (!File.Exists(FilePath))
        {
            return new JsonObject();
        }

        var existing = File.ReadAllText(FilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(existing))
        {
            return new JsonObject();
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(existing, nodeOptions: null, documentOptions: ParseDocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Plik ustawień '{FilePath}' zawiera nieprawidłowy JSON.", ex);
        }

        return parsed as JsonObject
            ?? throw new InvalidDataException($"Plik ustawień '{FilePath}' musi mieć obiekt JSON jako korzeń.");
    }

    private static JsonObject GetOrCreateChildObjectIgnoreCase(JsonObject parent, string preferredKey)
    {
        if (TryFindKeyIgnoreCase(parent, preferredKey, out var actualKey))
        {
            if (parent[actualKey] is JsonObject existing)
            {
                return existing;
            }

            var replacement = new JsonObject();
            parent[actualKey] = replacement;
            return replacement;
        }

        var created = new JsonObject();
        parent[preferredKey] = created;
        return created;
    }

    private static void SetPropertyIgnoreCase(JsonObject target, string preferredKey, JsonNode? value)
    {
        var key = TryFindKeyIgnoreCase(target, preferredKey, out var actualKey) ? actualKey : preferredKey;
        target[key] = value;
    }

    private static bool TryFindKeyIgnoreCase(JsonObject obj, string key, out string actualKey)
    {
        foreach (var entry in obj)
        {
            if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                actualKey = entry.Key;
                return true;
            }
        }

        actualKey = key;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static int TryGetValidPort(JsonElement obj, string name, int fallback)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var portEl)
            && portEl.ValueKind == JsonValueKind.Number
            && portEl.TryGetInt32(out var parsed)
            && parsed is >= 1 and <= 65535)
        {
            return parsed;
        }

        return fallback;
    }

    private static void ValidatePort(int port, string paramName)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(paramName, port, "Port musi mieścić się w zakresie 1–65535.");
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Ignorujemy błąd sprzątania pliku tymczasowego — najważniejszy jest pierwotny wyjątek zapisu.
        }
    }
}
