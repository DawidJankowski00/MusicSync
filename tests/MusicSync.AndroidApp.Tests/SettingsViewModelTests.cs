using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.Localization;
using MusicSync.AndroidApp.ViewModels;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

public sealed class SettingsViewModelTests
{
    private const string ValidUrl = "http://192.168.1.10:5000";
    private const string ApiKey = "secret-api-key-123";

    private const string ScannedUrl = "http://192.168.1.44:5222";
    private const string ScannedKey = "PAIR-1234-5678";
    private const string PairingCode = "musicsync://pair?url=http%3A%2F%2F192.168.1.44%3A5222&key=PAIR-1234-5678";

    private const string SuccessfulUpdateReport =
        """{"ytDlp":{"toolName":"yt-dlp","succeeded":true,"exitCode":0,"output":"Updated","errorMessage":null},"spotDl":{"toolName":"spotdl","succeeded":true,"exitCode":0,"output":"Successfully installed","errorMessage":null},"succeeded":true}""";

    private const string FailedUpdateReport =
        """{"ytDlp":{"toolName":"yt-dlp","succeeded":true,"exitCode":0,"output":"Updated","errorMessage":null},"spotDl":{"toolName":"spotdl","succeeded":false,"exitCode":1,"output":"line1\nline2","errorMessage":"Nie znaleziono pip w PATH."},"succeeded":false}""";

    [Fact]
    public async Task LoadAsync_fills_fields_from_store()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var viewModel = CreateViewModel(store);

        await viewModel.LoadAsync();

        Assert.Equal(ValidUrl, viewModel.ServerUrl);
        Assert.Equal(ApiKey, viewModel.ApiKey);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.Equal(1, store.LoadCalls);
    }

    [Fact]
    public async Task LoadAsync_shows_a_hint_when_nothing_is_saved()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(string.Empty, string.Empty) };
        var viewModel = CreateViewModel(store);

        await viewModel.LoadAsync();

        Assert.Contains("Set the PC server address", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_does_not_overwrite_fields_edited_after_the_first_load()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var viewModel = CreateViewModel(store);
        await viewModel.LoadAsync();

        viewModel.ServerUrl = "http://192.168.1.20:5000";
        await viewModel.LoadAsync();

        Assert.Equal("http://192.168.1.20:5000", viewModel.ServerUrl);
        Assert.Equal(1, store.LoadCalls);
    }

    [Fact]
    public async Task LoadAsync_reports_store_failure()
    {
        var store = new FakeSettingsStore { LoadException = new InvalidOperationException("no space left") };
        var viewModel = CreateViewModel(store);

        await viewModel.LoadAsync();

        Assert.Contains("Could not load settings", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("no space left", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAsync_normalizes_the_url_and_saves_the_trimmed_key()
    {
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(store);
        viewModel.ServerUrl = "  http://192.168.1.10:5000/  ";
        viewModel.ApiKey = $"  {ApiKey}  ";

        var saved = await viewModel.SaveAsync();

        Assert.True(saved);
        Assert.Equal(new SettingsValues(ValidUrl, ApiKey), store.Saved);
        Assert.Equal(ValidUrl, viewModel.ServerUrl);
        Assert.Equal(ApiKey, viewModel.ApiKey);
        Assert.Equal("Settings saved.", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData("en-US", "Settings saved.", "Enter the access key from the MusicSync window on the computer.")]
    [InlineData("pl-PL", "Zapisano ustawienia.", "Podaj klucz dostępu z okna MusicSync na komputerze.")]
    public async Task SaveAsync_messages_come_in_the_app_language(string culture, string saved, string keyMissing)
    {
        using var language = new UiCultureScope(culture);
        var viewModel = CreateViewModel(new FakeSettingsStore());
        viewModel.ServerUrl = ValidUrl;

        viewModel.ApiKey = string.Empty;
        await viewModel.SaveAsync();
        Assert.Equal(keyMissing, viewModel.StatusMessage);

        viewModel.ApiKey = ApiKey;
        await viewModel.SaveAsync();
        Assert.Equal(saved, viewModel.StatusMessage);
    }

    [Fact]
    public async Task SaveAsync_rejects_an_invalid_url_and_saves_nothing()
    {
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(store);
        viewModel.ServerUrl = "192.168.1.10:5000";
        viewModel.ApiKey = ApiKey;

        var saved = await viewModel.SaveAsync();

        Assert.False(saved);
        Assert.Null(store.Saved);
        Assert.Contains("valid http://", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAsync_rejects_an_empty_api_key()
    {
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(store);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = "   ";

        var saved = await viewModel.SaveAsync();

        Assert.False(saved);
        Assert.Null(store.Saved);
        Assert.Contains("access key", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAsync_reports_store_failure_and_resets_busy()
    {
        var store = new FakeSettingsStore { SaveException = new IOException("disk full") };
        var viewModel = CreateViewModel(store);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        var saved = await viewModel.SaveAsync();

        Assert.False(saved);
        Assert.Contains("Could not save settings", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task TestConnectionAsync_configures_the_client_and_shows_server_and_engines()
    {
        var client = new FakeSyncApiClient
        {
            Health = new HealthResponse("1.2.3", SpotDlAvailable: true, SpotifyDirectAvailable: false)
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = "http://192.168.1.10:5000/";
        viewModel.ApiKey = $" {ApiKey} ";

        await viewModel.TestConnectionAsync();

        Assert.Equal((ValidUrl, ApiKey), client.LastConfigure);
        Assert.Contains("1.2.3", viewModel.HealthDetails, StringComparison.Ordinal);
        Assert.Contains("spotDL: available", viewModel.HealthDetails, StringComparison.Ordinal);
        Assert.Contains("Spotify Direct: unavailable", viewModel.HealthDetails, StringComparison.Ordinal);
        Assert.Equal("The connection to the PC server works.", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task TestConnectionAsync_rejects_an_invalid_url_without_calling_the_server()
    {
        var client = new FakeSyncApiClient();
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = "ftp://192.168.1.10";

        await viewModel.TestConnectionAsync();

        Assert.Equal(0, client.HealthCalls);
        Assert.Contains("valid http://", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(viewModel.HealthDetails);
    }

    [Fact]
    public async Task TestConnectionAsync_shows_the_network_error_and_resets_busy()
    {
        var client = new FakeSyncApiClient
        {
            HealthException = new SyncApiException(
                SyncApiErrorKind.NetworkError,
                "Nie można połączyć się z serwerem PC.")
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;

        await viewModel.TestConnectionAsync();

        Assert.Equal("Nie można połączyć się z serwerem PC.", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData("en-US", "The PC server answers, but it does not accept this access key.")]
    [InlineData("pl-PL", "Serwer PC odpowiada, ale nie przyjmuje tego klucza dostępu.")]
    public async Task TestConnectionAsync_tells_a_wrong_key_apart_from_no_connection(string culture, string expected)
    {
        using var language = new UiCultureScope(culture);
        var client = new FakeSyncApiClient { UpdateStatusFactory = _ => Task.FromException<string>(WrongKey()) };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.TestConnectionAsync();

        Assert.StartsWith(expected, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("1.0.0", viewModel.HealthDetails, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task TestConnectionAsync_without_a_key_says_that_the_server_answers_and_the_key_is_missing()
    {
        var client = new FakeSyncApiClient();
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = "  ";

        await viewModel.TestConnectionAsync();

        Assert.StartsWith("The PC server answers, but the access key is missing.", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("1.0.0", viewModel.HealthDetails, StringComparison.Ordinal);
        Assert.Equal(0, client.UpdateStatusCalls);
    }

    [Fact]
    public async Task A_scanned_code_with_an_accepted_key_is_saved_without_tapping_save()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var viewModel = CreateViewModel(store);
        await viewModel.LoadAsync();

        var saved = await viewModel.ApplyPairingCodeAsync(PairingCode);

        Assert.True(saved);
        Assert.Equal(new SettingsValues(ScannedUrl, ScannedKey), store.Saved);
        Assert.Equal("The phone is connected to the PC server. The address and key are saved.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_scanned_code_with_a_rejected_key_leaves_the_saved_settings_and_the_fields()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var client = new FakeSyncApiClient();
        var viewModel = CreateViewModel(store, client);
        await viewModel.LoadAsync();
        client.UpdateStatusFactory = _ => Task.FromException<string>(WrongKey());

        var saved = await viewModel.ApplyPairingCodeAsync(PairingCode);

        Assert.False(saved);
        Assert.Null(store.Saved);
        Assert.Equal((ValidUrl, ApiKey), (viewModel.ServerUrl, viewModel.ApiKey));
        Assert.Contains("Show a new code on the computer", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(viewModel.HealthDetails);
    }

    [Fact]
    public async Task A_scanned_code_with_the_server_off_is_not_saved_but_stays_in_the_fields()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var client = new FakeSyncApiClient { HealthException = new SyncApiException(SyncApiErrorKind.NetworkError, "Cannot connect.") };
        var viewModel = CreateViewModel(store, client);
        await viewModel.LoadAsync();

        var saved = await viewModel.ApplyPairingCodeAsync(PairingCode);

        Assert.False(saved);
        Assert.Null(store.Saved);
        Assert.StartsWith("Cannot connect. The scanned address and key are not saved yet.", viewModel.StatusMessage, StringComparison.Ordinal);

        Assert.True(await viewModel.SaveAsync());
        Assert.Equal(new SettingsValues(ScannedUrl, ScannedKey), store.Saved);
    }

    [Fact]
    public async Task A_scanned_code_that_cannot_be_stored_reports_the_failure()
    {
        var viewModel = CreateViewModel(new FakeSettingsStore { SaveException = new IOException("disk full") });

        Assert.False(await viewModel.ApplyPairingCodeAsync(PairingCode));

        Assert.Contains("Could not save settings", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_ignores_a_second_call_while_one_is_running()
    {
        var pending = new TaskCompletionSource<HealthResponse>();
        var client = new FakeSyncApiClient { HealthFactory = _ => pending.Task };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;

        var first = viewModel.TestConnectionAsync();
        Assert.True(viewModel.IsBusy);

        var second = viewModel.TestConnectionAsync();
        Assert.Equal(1, client.HealthCalls);

        pending.SetResult(new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: true));
        await Task.WhenAll(first, second);

        Assert.False(viewModel.IsBusy);
        Assert.Contains("Spotify Direct: available", viewModel.HealthDetails, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateToolsAsync_shows_a_short_success_message_for_a_successful_report()
    {
        var client = new FakeSyncApiClient { UpdateToolsReport = SuccessfulUpdateReport };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal(1, client.UpdateToolsCalls);
        Assert.Equal((ValidUrl, ApiKey), client.LastConfigure);
        Assert.Equal("Tools on the PC updated (yt-dlp and spotDL).", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task UpdateToolsAsync_shows_which_tool_failed_instead_of_the_raw_json()
    {
        var client = new FakeSyncApiClient { UpdateToolsReport = FailedUpdateReport };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Contains("The update failed", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("spotDL", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Nie znaleziono pip w PATH.", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("{", viewModel.StatusMessage);
        Assert.DoesNotContain("output", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("line1", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("succeeded", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task UpdateToolsAsync_treats_an_unreadable_report_as_a_short_error()
    {
        var client = new FakeSyncApiClient { UpdateToolsReport = "to nie jest JSON" };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Contains("the update result could not be read", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("to nie jest JSON", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateToolsAsync_treats_the_empty_report_as_success()
    {
        var client = new FakeSyncApiClient { UpdateToolsReport = "OK" };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal("The PC server updated the tools.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task UpdateToolsAsync_uses_the_dedicated_update_client()
    {
        var healthClient = new FakeSyncApiClient();
        var updateClient = new FakeSyncApiClient { UpdateToolsReport = SuccessfulUpdateReport };
        var viewModel = new SettingsViewModel(new FakeSettingsStore(), healthClient, updateClient);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal(1, updateClient.UpdateToolsCalls);
        Assert.Equal(0, healthClient.UpdateToolsCalls);
        Assert.Equal((ValidUrl, ApiKey), updateClient.LastConfigure);
        Assert.Null(healthClient.LastConfigure);
    }

    [Fact]
    public void Tools_update_client_uses_short_timeout_for_async_polling()
    {
        using var health = SettingsHttpClients.CreateForHealth();
        using var update = SettingsHttpClients.CreateForToolsUpdate();

        Assert.Equal(TimeSpan.FromSeconds(30), update.Timeout);
        Assert.True(update.Timeout <= TimeSpan.FromSeconds(30));
        Assert.True(health.Timeout <= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task UpdateToolsAsync_polls_status_until_completed_and_shows_success_without_blocking_http()
    {
        var statuses = new Queue<string>(
        [
            """{"state":"running","succeeded":null}""",
            """{"state":"running","succeeded":null}""",
            """{"state":"completed","succeeded":true,"ytDlp":{"toolName":"yt-dlp","succeeded":true,"exitCode":0,"output":"Updated"},"spotDl":{"toolName":"spotdl","succeeded":true,"exitCode":0,"output":"Updated"},"errorMessage":null}"""
        ]);
        var delays = new List<TimeSpan>();
        var client = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"running","succeeded":null}""",
            UpdateStatusFactory = _ => Task.FromResult(statuses.Dequeue())
        };
        var viewModel = new SettingsViewModel(
            new FakeSettingsStore(),
            client,
            toolUpdatePollInterval: TimeSpan.FromMilliseconds(250),
            maxToolUpdatePolls: 5,
            delayAsync: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal(1, client.UpdateToolsCalls);
        Assert.Equal(3, client.UpdateStatusCalls);
        Assert.Equal(3, delays.Count);
        Assert.All(delays, d => Assert.Equal(TimeSpan.FromMilliseconds(250), d));
        Assert.Equal("Tools on the PC updated (yt-dlp and spotDL).", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData("en-US", "The tools update waits until the PC finishes a download or reading a playlist.")]
    [InlineData("pl-PL", "Aktualizacja narzędzi czeka, aż PC skończy pobieranie albo odczyt playlisty.")]
    public async Task UpdateToolsAsync_says_that_the_update_waits_for_a_download(string culture, string expected)
    {
        const string waiting = """{"state":"running","succeeded":null,"waitingForDownload":true}""";
        using var language = new UiCultureScope(culture);
        var client = new FakeSyncApiClient { UpdateToolsReport = waiting, UpdateStatusFactory = _ => Task.FromResult(waiting) };
        var viewModel = new SettingsViewModel(new FakeSettingsStore(), client, delayAsync: (_, _) => Task.CompletedTask)
        {
            ServerUrl = ValidUrl,
            ApiKey = ApiKey
        };

        await viewModel.UpdateToolsAsync();
        Assert.StartsWith(expected, viewModel.StatusMessage, StringComparison.Ordinal);

        // The same after a return to the screen, and the usual text once the update has started.
        await viewModel.RefreshToolUpdateStatusAsync();
        Assert.StartsWith(expected, viewModel.StatusMessage, StringComparison.Ordinal);
        client.UpdateStatusFactory = _ => Task.FromResult("""{"state":"running","succeeded":null}""");
        await viewModel.RefreshToolUpdateStatusAsync();
        Assert.DoesNotContain(expected, viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateToolsAsync_shows_how_to_update_the_tools_of_a_container_without_calling_it_a_failure()
    {
        var client = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"completed","succeeded":false,"errorMessage":"Update the image.","managedOutside":true}"""
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal("Update the image.", viewModel.StatusMessage);
        Assert.Equal(0, client.UpdateStatusCalls);
    }

    [Fact]
    public async Task UpdateToolsAsync_polls_status_and_reports_short_failure_without_raw_json()
    {
        var client = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"running"}""",
            UpdateStatusFactory = _ => Task.FromResult(
                """{"state":"completed","succeeded":false,"ytDlp":{"toolName":"yt-dlp","succeeded":true,"exitCode":0,"output":"ok"},"spotDl":{"toolName":"spotdl","succeeded":false,"exitCode":1,"output":"pip raw noise","errorMessage":"Nie znaleziono pip w PATH."},"errorMessage":"spotDL: Nie znaleziono pip w PATH."}""")
        };
        var viewModel = new SettingsViewModel(
            new FakeSettingsStore(),
            client,
            toolUpdatePollInterval: TimeSpan.FromMilliseconds(10),
            maxToolUpdatePolls: 5,
            delayAsync: (_, _) => Task.CompletedTask);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal(1, client.UpdateStatusCalls);
        Assert.Contains("The update failed", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("spotDL", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Nie znaleziono pip w PATH.", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("{", viewModel.StatusMessage);
        Assert.DoesNotContain("pip raw noise", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task UpdateToolsAsync_reports_background_continuation_when_polling_loses_network_or_is_canceled()
    {
        var netClient = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"running"}""",
            UpdateStatusFactory = _ => Task.FromException<string>(new SyncApiException(
                SyncApiErrorKind.NetworkError,
                "Connection reset"))
        };
        var netVm = new SettingsViewModel(
            new FakeSettingsStore(),
            netClient,
            toolUpdatePollInterval: TimeSpan.Zero,
            delayAsync: (_, _) => Task.CompletedTask);
        netVm.ServerUrl = ValidUrl;
        netVm.ApiKey = ApiKey;

        await netVm.UpdateToolsAsync();

        Assert.Contains("is still running on the PC", netVm.StatusMessage, StringComparison.Ordinal);
        Assert.False(netVm.IsBusy);

        using var cts = new CancellationTokenSource();
        var cancelClient = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"running"}""",
            UpdateStatusFactory = _ =>
            {
                cts.Cancel();
                return Task.FromCanceled<string>(cts.Token);
            }
        };
        var cancelVm = new SettingsViewModel(
            new FakeSettingsStore(),
            cancelClient,
            toolUpdatePollInterval: TimeSpan.Zero,
            delayAsync: (_, _) => Task.CompletedTask);
        cancelVm.ServerUrl = ValidUrl;
        cancelVm.ApiKey = ApiKey;

        await cancelVm.UpdateToolsAsync(cts.Token);

        Assert.Contains("is still running on the PC", cancelVm.StatusMessage, StringComparison.Ordinal);
        Assert.False(cancelVm.IsBusy);
    }

    [Fact]
    public async Task RefreshToolUpdateStatusAsync_shows_idle_running_and_completed_states()
    {
        var responses = new Queue<string>(
        [
            """{"state":"idle","succeeded":null}""",
            """{"state":"running","succeeded":null}""",
            """{"state":"completed","succeeded":true,"ytDlp":{"succeeded":true},"spotDl":{"succeeded":true}}"""
        ]);
        var client = new FakeSyncApiClient
        {
            UpdateStatusFactory = _ => Task.FromResult(responses.Dequeue())
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.RefreshToolUpdateStatusAsync();
        Assert.Contains("No tools update is running", viewModel.StatusMessage, StringComparison.Ordinal);

        await viewModel.RefreshToolUpdateStatusAsync();
        Assert.Contains("in progress on the PC", viewModel.StatusMessage, StringComparison.Ordinal);

        await viewModel.RefreshToolUpdateStatusAsync();
        Assert.Equal("Tools on the PC updated (yt-dlp and spotDL).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task LoadAsync_refreshes_tool_update_status_on_reentry_without_overwriting_edited_fields()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var statuses = new Queue<string>(
        [
            """{"state":"idle","succeeded":null}""",
            """{"state":"running","succeeded":null}""",
            """{"state":"completed","succeeded":true,"ytDlp":{"succeeded":true},"spotDl":{"succeeded":true}}"""
        ]);
        var client = new FakeSyncApiClient
        {
            UpdateStatusFactory = _ => Task.FromResult(statuses.Dequeue())
        };
        var viewModel = CreateViewModel(store, client);

        await viewModel.LoadAsync();
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.Equal(1, store.LoadCalls);

        viewModel.ServerUrl = "http://192.168.1.25:5000";

        await viewModel.LoadAsync();
        Assert.Equal("http://192.168.1.25:5000", viewModel.ServerUrl);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal("Tools update in progress on the PC...", viewModel.StatusMessage);

        await viewModel.LoadAsync();
        Assert.Equal("Tools on the PC updated (yt-dlp and spotDL).", viewModel.StatusMessage);
        Assert.Equal(3, client.UpdateStatusCalls);
    }

    [Fact]
    public async Task LoadAsync_ignores_status_endpoint_errors_when_server_is_unreachable()
    {
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var client = new FakeSyncApiClient
        {
            UpdateStatusFactory = _ => Task.FromException<string>(
                new SyncApiException(SyncApiErrorKind.NetworkError, "Connection refused"))
        };
        var viewModel = CreateViewModel(store, client);

        await viewModel.LoadAsync();

        Assert.Equal(ValidUrl, viewModel.ServerUrl);
        Assert.Equal(ApiKey, viewModel.ApiKey);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.Equal(1, client.UpdateStatusCalls);
    }

    [Fact]
    public async Task UpdateToolsAsync_unlocks_IsBusy_after_short_polling_window_and_shows_return_hint()
    {
        var statusCall = 0;
        var client = new FakeSyncApiClient
        {
            UpdateToolsReport = """{"state":"running"}""",
            UpdateStatusFactory = _ =>
            {
                statusCall++;
                return Task.FromResult(statusCall <= 5
                    ? """{"state":"running"}"""
                    : """{"state":"completed","succeeded":true,"ytDlp":{"succeeded":true},"spotDl":{"succeeded":true}}""");
            }
        };
        var store = new FakeSettingsStore { Stored = new SettingsValues(ValidUrl, ApiKey) };
        var viewModel = new SettingsViewModel(
            store,
            client,
            toolUpdatePollInterval: TimeSpan.Zero,
            delayAsync: (_, _) => Task.CompletedTask);
        await viewModel.LoadAsync();
        statusCall = 0;

        await viewModel.UpdateToolsAsync();

        Assert.False(viewModel.IsBusy);
        Assert.Equal(5, statusCall);
        Assert.Contains("Come back to Settings in a moment", viewModel.StatusMessage, StringComparison.Ordinal);

        await viewModel.LoadAsync();
        Assert.Equal("Tools on the PC updated (yt-dlp and spotDL).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task UpdateToolsAsync_requires_an_api_key()
    {
        var client = new FakeSyncApiClient();
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = " ";

        await viewModel.UpdateToolsAsync();

        Assert.Equal(0, client.UpdateToolsCalls);
        Assert.Contains("access key", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateToolsAsync_shows_the_unauthorized_message()
    {
        var client = new FakeSyncApiClient
        {
            UpdateToolsException = new SyncApiException(
                SyncApiErrorKind.Unauthorized,
                "Odmowa dostępu (401): nieprawidłowy lub brakujący klucz X-Api-Key.")
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;
        viewModel.ApiKey = ApiKey;

        await viewModel.UpdateToolsAsync();

        Assert.Equal(
            "Odmowa dostępu (401): nieprawidłowy lub brakujący klucz X-Api-Key.",
            viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Status_and_busy_changes_raise_PropertyChanged()
    {
        var client = new FakeSyncApiClient
        {
            Health = new HealthResponse("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: true)
        };
        var viewModel = CreateViewModel(client: client);
        viewModel.ServerUrl = ValidUrl;

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        await viewModel.TestConnectionAsync();

        Assert.Contains(nameof(SettingsViewModel.StatusMessage), changed);
        Assert.Contains(nameof(SettingsViewModel.IsBusy), changed);
        Assert.Contains(nameof(SettingsViewModel.IsNotBusy), changed);
        Assert.Contains(nameof(SettingsViewModel.HealthDetails), changed);
    }

    private static SyncApiException WrongKey() =>
        new(SyncApiErrorKind.Unauthorized, "Access denied (401).", System.Net.HttpStatusCode.Unauthorized);

    private static SettingsViewModel CreateViewModel(
        FakeSettingsStore? store = null,
        FakeSyncApiClient? client = null) =>
        new(store ?? new FakeSettingsStore(), client ?? new FakeSyncApiClient());

    private sealed class FakeSettingsStore : ISettingsStore
    {
        public SettingsValues Stored { get; set; } = new(string.Empty, string.Empty);

        public SettingsValues? Saved { get; private set; }

        public int LoadCalls { get; private set; }

        public Exception? LoadException { get; set; }

        public Exception? SaveException { get; set; }

        public Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCalls++;
            return LoadException is null
                ? Task.FromResult(Stored)
                : Task.FromException<SettingsValues>(LoadException);
        }

        public Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default)
        {
            if (SaveException is not null)
            {
                return Task.FromException(SaveException);
            }

            Saved = values;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSyncApiClient : ISyncApiClient
    {
        public HealthResponse Health { get; set; } = new("1.0.0", SpotDlAvailable: true, SpotifyDirectAvailable: false);

        public Func<CancellationToken, Task<HealthResponse>>? HealthFactory { get; set; }

        public Exception? HealthException { get; set; }

        public string UpdateToolsReport { get; set; } = "OK";

        public Func<CancellationToken, Task<string>>? UpdateStatusFactory { get; set; }

        public Exception? UpdateToolsException { get; set; }

        public int HealthCalls { get; private set; }

        public int UpdateToolsCalls { get; private set; }

        public int UpdateStatusCalls { get; private set; }

        public (string BaseUrl, string ApiKey)? LastConfigure { get; private set; }

        public void Configure(string baseUrl, string apiKey) => LastConfigure = (baseUrl, apiKey);

        public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
        {
            HealthCalls++;
            if (HealthException is not null)
            {
                return Task.FromException<HealthResponse>(HealthException);
            }

            return HealthFactory?.Invoke(cancellationToken) ?? Task.FromResult(Health);
        }

        public Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default)
        {
            UpdateToolsCalls++;
            return UpdateToolsException is null
                ? Task.FromResult(UpdateToolsReport)
                : Task.FromException<string>(UpdateToolsException);
        }

        public Task<string> GetToolsUpdateStatusAsync(CancellationToken cancellationToken = default)
        {
            UpdateStatusCalls++;
            return UpdateStatusFactory?.Invoke(cancellationToken)
                ?? Task.FromResult("""{"state":"idle","succeeded":null}""");
        }

        public Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadFileAsync(
            Guid jobId,
            string fileName,
            Stream destination,
            string? expectedSha256 = null,
            IProgress<long>? bytesDownloadedProgress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
