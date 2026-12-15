using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync.PcServer.Configuration;

/// <summary>
/// Reads and atomically writes the server settings (<c>Server:ApiKey</c>, <c>Server:Port</c>, <c>Server:Discovery</c>)
/// keeping every other section and field of <c>appsettings.Local.json</c> (e.g. <c>SpotifyDirect</c>, <c>SpotDl</c>).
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
            throw new ArgumentException("The settings file path cannot be empty.", nameof(filePath));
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
            throw new InvalidDataException($"Settings file '{FilePath}' contains invalid JSON.", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Settings file '{FilePath}' must have a JSON object as its root.");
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

        WriteAtomically(root);
    }

    /// <summary>
    /// <c>Server:Updates</c>; a missing file, section or value gives the defaults (automatic checks on).
    /// </summary>
    public ServerUpdateSettings LoadUpdateSettings()
    {
        if (!File.Exists(FilePath))
        {
            return new ServerUpdateSettings();
        }

        var json = File.ReadAllText(FilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ServerUpdateSettings();
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, ParseDocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Settings file '{FilePath}' contains invalid JSON.", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && TryGetPropertyIgnoreCase(doc.RootElement, "Server", out var server)
                && server.ValueKind == JsonValueKind.Object
                && TryGetPropertyIgnoreCase(server, "Updates", out var updates)
                && updates.ValueKind == JsonValueKind.Object
                && TryGetPropertyIgnoreCase(updates, "AutoCheck", out var autoCheck)
                && autoCheck.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return new ServerUpdateSettings(autoCheck.GetBoolean());
            }

            return new ServerUpdateSettings();
        }
    }

    /// <summary>Writes only <c>Server:Updates</c>; every other section and field stays as it is.</summary>
    public void SaveUpdateSettings(ServerUpdateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var root = LoadExistingRootForUpdate();
        var server = GetOrCreateChildObjectIgnoreCase(root, "Server");
        var updates = GetOrCreateChildObjectIgnoreCase(server, "Updates");
        SetPropertyIgnoreCase(updates, "AutoCheck", JsonValue.Create(settings.AutoCheck));

        WriteAtomically(root);
    }

    /// <summary>
    /// Writes only <c>Server:Port</c> (skipped when <paramref name="port"/> is null, e.g. the environment sets it)
    /// and <c>Server:Discovery:Enabled</c>. The key and the discovery port are never written, so a key given
    /// elsewhere (<c>Server__ApiKey</c>) is not hidden by an empty one in this file.
    /// </summary>
    public void SavePortAndDiscovery(int? port, bool discoveryEnabled)
    {
        if (port is { } value)
        {
            ValidatePort(value, "Port");
        }

        var root = LoadExistingRootForUpdate();
        var server = GetOrCreateChildObjectIgnoreCase(root, "Server");
        if (port is { } newPort)
        {
            SetPropertyIgnoreCase(server, "Port", JsonValue.Create(newPort));
        }

        var discovery = GetOrCreateChildObjectIgnoreCase(server, "Discovery");
        SetPropertyIgnoreCase(discovery, "Enabled", JsonValue.Create(discoveryEnabled));
        WriteAtomically(root);
    }

    /// <summary><c>Tools:AutoUpdate:Enabled</c> from the file, or null when it is not set there (the default applies).</summary>
    public bool? LoadToolsAutoUpdate()
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        var root = LoadExistingRootForUpdate();
        return TryFindKeyIgnoreCase(root, "Tools", out var toolsKey)
            && root[toolsKey] is JsonObject tools
            && TryFindKeyIgnoreCase(tools, "AutoUpdate", out var autoKey)
            && tools[autoKey] is JsonObject auto
            && TryFindKeyIgnoreCase(auto, "Enabled", out var enabledKey)
            && auto[enabledKey] is JsonValue value
            && value.TryGetValue<bool>(out var enabled)
                ? enabled
                : null;
    }

    /// <summary>Writes only <c>Tools:AutoUpdate:Enabled</c>; every other section and field stays as it is.</summary>
    public void SaveToolsAutoUpdate(bool enabled)
    {
        var root = LoadExistingRootForUpdate();
        var tools = GetOrCreateChildObjectIgnoreCase(root, "Tools");
        var auto = GetOrCreateChildObjectIgnoreCase(tools, "AutoUpdate");
        SetPropertyIgnoreCase(auto, "Enabled", JsonValue.Create(enabled));
        WriteAtomically(root);
    }

    private void WriteAtomically(JsonObject root)
    {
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
            throw new InvalidDataException($"Settings file '{FilePath}' contains invalid JSON.", ex);
        }

        return parsed as JsonObject
            ?? throw new InvalidDataException($"Settings file '{FilePath}' must have a JSON object as its root.");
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
            throw new ArgumentOutOfRangeException(paramName, port, "The port must be in the range 1–65535.");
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
            // Ignore a failure to clean up the temporary file — the original write exception matters most.
        }
    }
}
