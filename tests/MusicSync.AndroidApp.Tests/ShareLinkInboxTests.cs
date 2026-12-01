using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests;

public sealed class ShareLinkInboxTests
{
    [Fact]
    public void TryPublishSharedText_stores_pending_url_for_cold_start_and_consumes_once()
    {
        var inbox = new ShareLinkInbox();

        var published = inbox.TryPublishSharedText("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M");

        Assert.True(published);
        Assert.Equal("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", inbox.PendingUrl);
        Assert.Equal("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", inbox.ConsumePendingUrl());
        Assert.Null(inbox.PendingUrl);
        Assert.Null(inbox.ConsumePendingUrl());
    }

    [Fact]
    public void TryPublishSharedText_notifies_subscriber_without_deadlock_when_consumed_in_handler()
    {
        var inbox = new ShareLinkInbox();
        string? receivedInEvent = null;
        string? consumedInHandler = null;

        inbox.LinkReceived += (_, url) =>
        {
            receivedInEvent = url;
            consumedInHandler = inbox.ConsumePendingUrl();
        };

        var published = inbox.TryPublishSharedText("Album: https://open.spotify.com/album/1ATL5GLyefJaxhQzSPVrLX");

        Assert.True(published);
        Assert.Equal("https://open.spotify.com/album/1ATL5GLyefJaxhQzSPVrLX", receivedInEvent);
        Assert.Equal("https://open.spotify.com/album/1ATL5GLyefJaxhQzSPVrLX", consumedInHandler);
        Assert.Null(inbox.PendingUrl);
    }

    [Fact]
    public void TryPublishSharedText_ignores_invalid_text_without_overwriting_pending_url()
    {
        var inbox = new ShareLinkInbox();
        inbox.TryPublishSharedText("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT");

        var raised = false;
        inbox.LinkReceived += (_, _) => raised = true;

        var published = inbox.TryPublishSharedText("brak linku");

        Assert.False(published);
        Assert.False(raised);
        Assert.Equal("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", inbox.PendingUrl);
    }
}
