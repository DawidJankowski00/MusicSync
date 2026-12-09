using Microsoft.Win32;

namespace MusicSync.PcTray.Hosting;

/// <summary>Wpisy klucza Run (osobno, żeby testy używały atrapy zamiast prawdziwego rejestru).</summary>
public interface IRunKeyStore
{
    string? GetValue(string name);

    void SetValue(string name, string value);

    void DeleteValue(string name);
}

/// <summary>
/// Klucz <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>: Windows uruchamia te programy po zalogowaniu
/// użytkownika. Zapis w HKCU nie wymaga uprawnień administratora.
/// </summary>
public sealed class RegistryRunKeyStore : IRunKeyStore
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? GetValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(name) as string;
    }

    public void SetValue(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>
/// Włącza i wyłącza start programu po zalogowaniu do Windows. Wpis zawiera ścieżkę programu w cudzysłowie
/// (ścieżki z „Program Files” mają spacje) i argument <see cref="AutostartArgument"/>, żeby program wiedział,
/// że wystartował sam i nie pokazywał powiadomień.
/// </summary>
public sealed class AutostartManager
{
    public const string ValueName = "MusicSyncServer";

    public const string AutostartArgument = "--autostart";

    private readonly IRunKeyStore _store;
    private readonly string _executablePath;

    public AutostartManager(IRunKeyStore store, string executablePath)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = Path.GetFullPath(executablePath);
    }

    /// <summary>Polecenie zapisywane w kluczu Run dla tego programu.</summary>
    public string Command => $"\"{_executablePath}\" {AutostartArgument}";

    /// <summary>
    /// Włączony tylko wtedy, gdy wpis wskazuje na ten program. Wpis starej instalacji w innym folderze
    /// liczy się jako wyłączony, więc <see cref="Enable"/> go poprawi.
    /// </summary>
    public bool IsEnabled =>
        _store.GetValue(ValueName) is { } value &&
        string.Equals(value.Trim(), Command, StringComparison.OrdinalIgnoreCase);

    public void Enable() => _store.SetValue(ValueName, Command);

    public void Disable() => _store.DeleteValue(ValueName);

    public void Set(bool enabled)
    {
        if (enabled)
        {
            Enable();
        }
        else
        {
            Disable();
        }
    }
}
