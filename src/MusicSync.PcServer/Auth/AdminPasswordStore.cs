using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicSync.PcServer.Auth;

/// <summary>
/// The owner password of the web configuration (<c>/admin</c>), kept as a salted PBKDF2-SHA256 hash in
/// <c>admin.json</c> next to <c>appsettings.Local.json</c> (a separate file, so the Windows tray app's settings are
/// never rewritten). Every new password gets a new session stamp, so older admin cookies stop working.
/// Thread-safe; written atomically.
/// </summary>
public sealed class AdminPasswordStore
{
    public const string FileName = "admin.json";
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 256;
    public const int DefaultIterations = 210_000;

    private const int SaltSize = 16;
    private const int HashSize = 32;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _gate = new();
    private readonly int _iterations;
    private AdminPasswordFile? _current;

    public AdminPasswordStore(string filePath, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        FilePath = Path.GetFullPath(filePath);
        _iterations = iterations;
        _current = Read();
    }

    public string FilePath { get; }

    public bool HasPassword
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    /// <summary>Changes on every new password; a cookie with another stamp is no longer valid.</summary>
    public string? SessionStamp
    {
        get
        {
            lock (_gate)
            {
                return _current?.Stamp;
            }
        }
    }

    /// <summary>Null when the password is acceptable, else the reason (for the form).</summary>
    public static string? ValidateNewPassword(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinPasswordLength ? "too-short"
        : password.Length > MaxPasswordLength ? "too-long"
        : null;

    /// <summary>Sets a new password (and a new session stamp).</summary>
    public void SetPassword(string password)
    {
        if (ValidateNewPassword(password) is { } problem)
        {
            throw new ArgumentException($"The password is not acceptable ({problem}).", nameof(password));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, _iterations, HashAlgorithmName.SHA256, HashSize);
        var file = new AdminPasswordFile(
            1,
            "PBKDF2-SHA256",
            _iterations,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

        lock (_gate)
        {
            Write(file);
            _current = file;
        }
    }

    /// <summary>True when <paramref name="password"/> is the owner password (constant-time compare).</summary>
    public bool Verify(string? password)
    {
        AdminPasswordFile? current;
        lock (_gate)
        {
            current = _current;
        }

        if (current is null || string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(current.Salt);
            var expected = Convert.FromBase64String(current.Hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password), salt, current.Iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Removes the password, so <c>/admin</c> asks for a setup code again; existing cookies stop working.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            _current = null;
        }
    }

    private AdminPasswordFile? Read()
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            var file = JsonSerializer.Deserialize<AdminPasswordFile>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions);
            return file is { Iterations: > 0, Salt.Length: > 0, Hash.Length: > 0, Stamp.Length: > 0 } ? file : throw new JsonException("Missing fields.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"The web configuration password file '{FilePath}' is damaged. Delete it to set a new password.", ex);
        }
    }

    private void Write(AdminPasswordFile file)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(file, JsonOptions) + Environment.NewLine, Utf8NoBom);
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

    private sealed record AdminPasswordFile(int Version, string Algorithm, int Iterations, string Salt, string Hash, string Stamp);
}
