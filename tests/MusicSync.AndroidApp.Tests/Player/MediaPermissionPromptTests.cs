using MusicSync.AndroidApp.Playback;

namespace MusicSync.AndroidApp.Tests.Player;

public sealed class MediaPermissionPromptTests
{
    [Fact]
    public async Task First_entry_asks_once_and_grant_hides_the_banner()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Granted };
        var store = new FakeStore();
        var prompt = new MediaPermissionPrompt(permission, store);

        Assert.True(await prompt.OnAppearingAsync());

        Assert.Equal(1, permission.Requests);
        Assert.True(store.WasAsked);
        Assert.False(prompt.IsVisible);
    }

    [Fact]
    public async Task Refusal_does_not_block_and_shows_a_message_with_retry()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Denied };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());

        Assert.False(await prompt.OnAppearingAsync());

        Assert.True(prompt.IsVisible);
        Assert.Equal(MediaPermissionPrompt.DeniedMessage, prompt.Message);
    }

    [Fact]
    public async Task Later_entries_do_not_ask_again_by_themselves()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Denied };
        var store = new FakeStore();
        var prompt = new MediaPermissionPrompt(permission, store);
        await prompt.OnAppearingAsync();

        await prompt.OnAppearingAsync();
        await new MediaPermissionPrompt(permission, store).OnAppearingAsync();

        Assert.Equal(1, permission.Requests);
        Assert.True(prompt.IsVisible);
    }

    [Fact]
    public async Task Already_granted_never_asks_and_shows_nothing()
    {
        var permission = new FakePermission { Status = MediaPermissionStatus.Granted };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());

        Assert.True(await prompt.OnAppearingAsync());

        Assert.Equal(0, permission.Requests);
        Assert.False(prompt.IsVisible);
    }

    [Fact]
    public async Task Retry_asks_again_and_grant_tells_the_page_to_reload_the_library()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Denied, AskAgain = true };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());
        await prompt.OnAppearingAsync();
        permission.OnRequest = MediaPermissionStatus.Granted;

        Assert.True(await prompt.RetryAsync());

        Assert.Equal(2, permission.Requests);
        Assert.False(prompt.IsVisible);
    }

    [Fact]
    public async Task When_android_no_longer_asks_retry_opens_app_settings()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Denied, AskAgain = false };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());
        await prompt.OnAppearingAsync();

        Assert.False(await prompt.RetryAsync());

        Assert.Equal(1, permission.Requests);
        Assert.Equal(1, permission.SettingsOpened);
        Assert.Equal(MediaPermissionPrompt.SettingsMessage, prompt.Message);
        Assert.True(prompt.IsVisible);
    }

    [Fact]
    public async Task Permission_granted_in_settings_is_seen_when_the_app_comes_back()
    {
        var permission = new FakePermission { OnRequest = MediaPermissionStatus.Denied };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());
        await prompt.OnAppearingAsync();
        permission.Status = MediaPermissionStatus.Granted;

        Assert.True(await prompt.OnAppearingAsync());

        Assert.False(prompt.IsVisible);
        Assert.Equal(1, permission.Requests);
    }

    [Fact]
    public async Task Request_failure_such_as_missing_manifest_entry_is_a_refusal_not_a_crash()
    {
        var permission = new FakePermission { RequestThrows = true };
        var prompt = new MediaPermissionPrompt(permission, new FakeStore());

        Assert.False(await prompt.OnAppearingAsync());

        Assert.True(prompt.IsVisible);
    }

    private sealed class FakePermission : IMediaPermission
    {
        public MediaPermissionStatus Status { get; set; } = MediaPermissionStatus.Denied;
        public MediaPermissionStatus OnRequest { get; set; } = MediaPermissionStatus.Denied;
        public bool AskAgain { get; set; } = true;
        public bool RequestThrows { get; set; }
        public int Requests { get; private set; }
        public int SettingsOpened { get; private set; }

        public MediaPermissionStatus Check() => Status;

        public Task<MediaPermissionStatus> RequestAsync()
        {
            Requests++;
            if (RequestThrows)
            {
                throw new InvalidOperationException("READ_MEDIA_AUDIO nie jest zadeklarowane w manifeście.");
            }

            Status = OnRequest;
            return Task.FromResult(Status);
        }

        public bool CanAskAgain() => AskAgain;

        public void OpenAppSettings() => SettingsOpened++;
    }

    private sealed class FakeStore : IMediaPermissionPromptStore
    {
        public bool WasAsked { get; set; }
    }
}
