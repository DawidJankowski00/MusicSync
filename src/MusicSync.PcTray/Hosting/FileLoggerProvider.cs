using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MusicSync.PcTray.Hosting;

/// <summary>
/// Log serwera do plików <c>server-RRRRMMDD.log</c> (domyślnie w %LOCALAPPDATA%\MusicSync\logs).
/// Rotacja: nowy plik każdego dnia i po przekroczeniu <c>maxFileBytes</c> (<c>server-RRRRMMDD.1.log</c>, …);
/// zostaje <c>retainedFiles</c> najnowszych plików, starsze są usuwane.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const string FilePrefix = "server-";

    private readonly string _directory;
    private readonly TimeProvider _timeProvider;
    private readonly long _maxFileBytes;
    private readonly int _retainedFiles;
    private readonly LogLevel _minimumLevel;
    private readonly Lock _gate = new();

    private StreamWriter? _writer;
    private string? _currentDate;
    private int _currentPart;
    private bool _disposed;

    public FileLoggerProvider(
        string directory,
        TimeProvider? timeProvider = null,
        long maxFileBytes = 10 * 1024 * 1024,
        int retainedFiles = 10,
        LogLevel minimumLevel = LogLevel.Information)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFileBytes, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedFiles, 1);

        _directory = directory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxFileBytes = maxFileBytes;
        _retainedFiles = retainedFiles;
        _minimumLevel = minimumLevel;
    }

    public string Directory => _directory;

    /// <summary>Ścieżka pliku, do którego trafia teraz log (null przed pierwszym wpisem).</summary>
    public string? CurrentFilePath { get; private set; }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = _timeProvider.GetLocalNow();
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" [").Append(ShortLevel(level)).Append("] ")
            .Append(category).Append(": ")
            .Append(message);
        if (exception is not null)
        {
            line.AppendLine().Append(exception);
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var writer = GetWriter(now);
                writer.WriteLine(line.ToString());
                writer.Flush();
            }
            catch (IOException)
            {
                // Log nie może wyłączyć serwera (np. pełny dysk); kolejny wpis spróbuje otworzyć plik ponownie.
                _writer?.Dispose();
                _writer = null;
            }
            catch (UnauthorizedAccessException)
            {
                _writer?.Dispose();
                _writer = null;
            }
        }
    }

    internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimumLevel;

    private StreamWriter GetWriter(DateTimeOffset now)
    {
        var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_writer is not null && date == _currentDate && _writer.BaseStream.Length < _maxFileBytes)
        {
            return _writer;
        }

        _writer?.Dispose();
        _writer = null;

        if (date != _currentDate)
        {
            _currentDate = date;
            _currentPart = 0;
        }

        System.IO.Directory.CreateDirectory(_directory);

        // Szukamy pierwszej części dnia, która ma jeszcze miejsce (też po ponownym uruchomieniu programu).
        string path;
        while (true)
        {
            path = Path.Combine(_directory, FileName(date, _currentPart));
            if (!File.Exists(path) || new FileInfo(path).Length < _maxFileBytes)
            {
                break;
            }

            _currentPart++;
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        CurrentFilePath = path;
        DeleteOldFiles(path);
        return _writer;
    }

    private void DeleteOldFiles(string currentPath)
    {
        try
        {
            var old = new DirectoryInfo(_directory)
                .GetFiles(FilePrefix + "*.log")
                .Where(file => !string.Equals(file.FullName, Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file => SortKey(file.Name), StringComparer.Ordinal)
                .Skip(_retainedFiles - 1);

            foreach (var file in old)
            {
                file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sprzątanie starych logów jest najlepszą próbą.
        }
    }

    /// <summary>server-20261209.log, potem server-20261209.001.log, server-20261209.002.log, …</summary>
    private static string FileName(string date, int part) =>
        part == 0 ? $"{FilePrefix}{date}.log" : $"{FilePrefix}{date}.{part:D3}.log";

    /// <summary>Klucz „data.część” (część 0 = plik bez numeru), rosnący od najstarszego do najnowszego pliku.</summary>
    internal static string SortKey(string fileName)
    {
        var core = Path.GetFileNameWithoutExtension(fileName);
        if (core.StartsWith(FilePrefix, StringComparison.Ordinal))
        {
            core = core[FilePrefix.Length..];
        }

        var dot = core.IndexOf('.');
        var date = dot < 0 ? core : core[..dot];
        var part = dot < 0 ? "000" : core[(dot + 1)..].PadLeft(3, '0');
        return date + "." + part;
    }

    private static string ShortLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???"
    };

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
