using Microsoft.Extensions.Logging;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>Log do pliku: format wpisu, nowy plik każdego dnia i po przekroczeniu rozmiaru, usuwanie starych plików.</summary>
public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly TempDirectory _dir = new("musicsync-tray-logs-");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Writes_timestamped_line_with_level_and_category_and_skips_below_minimum_level()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 18, 30, 5, TimeSpan.Zero));
        using (var provider = new FileLoggerProvider(_dir.Path, clock))
        {
            var logger = provider.CreateLogger("MusicSync.Test");
            logger.LogDebug("niewidoczny");
            logger.LogWarning("Port {Port} zajęty", 5222);
            logger.LogError(new InvalidOperationException("boom"), "Błąd startu");
        }

        var text = File.ReadAllText(_dir.Combine("server-20261209.log"));
        Assert.DoesNotContain("niewidoczny", text);
        Assert.Contains("2026-12-09 ", text);
        Assert.Contains("[WRN] MusicSync.Test: Port 5222 zajęty", text);
        Assert.Contains("[ERR] MusicSync.Test: Błąd startu", text);
        Assert.Contains("System.InvalidOperationException: boom", text);
    }

    [Fact]
    public void Starts_a_new_file_when_the_size_limit_is_reached()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        using (var provider = new FileLoggerProvider(_dir.Path, clock, maxFileBytes: 1024, retainedFiles: 10))
        {
            var logger = provider.CreateLogger("C");
            for (var i = 0; i < 40; i++)
            {
                logger.LogInformation("wpis {Index} {Padding}", i, new string('x', 80));
            }
        }

        var files = Directory.GetFiles(_dir.Path, "server-*.log").Select(Path.GetFileName).Order().ToList();
        Assert.Contains("server-20261209.log", files);
        Assert.Contains("server-20261209.001.log", files);
        Assert.True(files.Count >= 3);
        Assert.All(files, name => Assert.True(new FileInfo(_dir.Combine(name!)).Length < 1024 + 200));
    }

    [Fact]
    public void Starts_a_new_file_when_the_day_changes()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 23, 59, 0, TimeSpan.Zero));
        using (var provider = new FileLoggerProvider(_dir.Path, clock))
        {
            var logger = provider.CreateLogger("C");
            logger.LogInformation("przed północą");
            clock.Now = clock.Now.AddMinutes(2);
            logger.LogInformation("po północy");
        }

        Assert.Contains("przed północą", File.ReadAllText(_dir.Combine("server-20261209.log")));
        Assert.Contains("po północy", File.ReadAllText(_dir.Combine("server-20261210.log")));
    }

    [Fact]
    public void Keeps_only_the_newest_files()
    {
        foreach (var name in new[] { "server-20261201.log", "server-20261202.log", "server-20261203.log", "server-20261203.001.log" })
        {
            File.WriteAllText(_dir.Combine(name), "stary");
        }

        File.WriteAllText(_dir.Combine("inny-plik.log"), "nie nasz");
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero));

        using (var provider = new FileLoggerProvider(_dir.Path, clock, retainedFiles: 3))
        {
            provider.CreateLogger("C").LogInformation("dzisiaj");
        }

        var left = Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["inny-plik.log", "server-20261203.001.log", "server-20261203.log", "server-20261209.log"], left);
    }

    [Fact]
    public void After_program_restart_appends_to_todays_file()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero));
        using (var first = new FileLoggerProvider(_dir.Path, clock))
        {
            first.CreateLogger("C").LogInformation("pierwszy start");
        }

        using (var second = new FileLoggerProvider(_dir.Path, clock))
        {
            second.CreateLogger("C").LogInformation("drugi start");
        }

        var text = File.ReadAllText(_dir.Combine("server-20261209.log"));
        Assert.Contains("pierwszy start", text);
        Assert.Contains("drugi start", text);
    }

    [Theory]
    [InlineData("server-20261209.log", "20261209.000")]
    [InlineData("server-20261209.001.log", "20261209.001")]
    [InlineData("server-20261209.012.log", "20261209.012")]
    public void Sort_key_orders_base_file_before_its_numbered_parts(string name, string expected) =>
        Assert.Equal(expected, FileLoggerProvider.SortKey(name));

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
