using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;

namespace MusicSync.AndroidApp.Tests.Schedule;

/// <summary>Sekcja „Playlisty” w Ustawieniach: włącznik automatycznej aktualizacji i data ostatniego przebiegu.</summary>
public sealed class PlaylistScheduleSettingsViewModelTests
{
    private readonly MemoryScheduleStore _store = new();
    private readonly RecordingScheduler _scheduler = new();

    [Fact]
    public void Switch_is_on_by_default_and_says_no_automatic_update_happened_yet()
    {
        var vm = new PlaylistScheduleSettingsViewModel(_store, _scheduler);
        vm.Load();

        Assert.True(vm.AutoUpdateEnabled);
        Assert.Equal("Automatic update has not run yet.", vm.LastAutoUpdateText);
        Assert.Empty(_scheduler.Calls);
    }

    [Fact]
    public void Turning_off_saves_the_choice_and_cancels_the_background_task_at_once()
    {
        var vm = new PlaylistScheduleSettingsViewModel(_store, _scheduler);
        vm.Load();

        vm.AutoUpdateEnabled = false;

        Assert.False(_store.State.AutoUpdateEnabled);
        Assert.Equal([false], _scheduler.Calls);
        Assert.Contains("disabled", vm.StatusMessage, StringComparison.Ordinal);

        vm.AutoUpdateEnabled = true;

        Assert.True(_store.State.AutoUpdateEnabled);
        Assert.Equal([false, true], _scheduler.Calls);

        using (new UiCultureScope("pl-PL"))
        {
            vm.AutoUpdateEnabled = false;
            Assert.Contains("wyłączona", vm.StatusMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Switching_keeps_the_date_of_the_last_automatic_update()
    {
        var at = new DateTimeOffset(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);
        _store.State = new PlaylistScheduleState(true, at, "Zaktualizowano 2/2 playlist");
        var vm = new PlaylistScheduleSettingsViewModel(_store, _scheduler);
        vm.Load();

        vm.AutoUpdateEnabled = false;

        Assert.Equal(at, _store.State.LastAutoUpdateUtc);
        Assert.Contains(at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), vm.LastAutoUpdateText, StringComparison.Ordinal);
        Assert.Contains("Zaktualizowano 2/2 playlist", vm.LastAutoUpdateText, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_save_keeps_the_switch_where_it_was_and_explains_why()
    {
        var vm = new PlaylistScheduleSettingsViewModel(_store, _scheduler);
        vm.Load();
        _store.FailSave = true;

        vm.AutoUpdateEnabled = false;

        Assert.True(vm.AutoUpdateEnabled);
        Assert.Empty(_scheduler.Calls);
        Assert.Contains("Preferences niedostępne", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_shows_a_date_written_in_the_background_meanwhile()
    {
        var vm = new PlaylistScheduleSettingsViewModel(_store, _scheduler);
        vm.Load();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _store.State = _store.State with { LastAutoUpdateUtc = DateTimeOffset.UtcNow };
        vm.Load();

        Assert.StartsWith("Last automatic update:", vm.LastAutoUpdateText, StringComparison.Ordinal);
        Assert.Contains(nameof(vm.LastAutoUpdateText), changed);

        using (new UiCultureScope("pl-PL"))
        {
            Assert.StartsWith("Ostatnia automatyczna aktualizacja:", vm.LastAutoUpdateText, StringComparison.Ordinal);
        }
    }

    private sealed class RecordingScheduler : IPlaylistAutoUpdateScheduler
    {
        public List<bool> Calls { get; } = [];

        public void Apply(bool enabled) => Calls.Add(enabled);
    }
}
