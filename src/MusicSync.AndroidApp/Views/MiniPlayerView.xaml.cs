using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Pasek bieżącego utworu (okładka, tytuł, wykonawcy, pauza/wznów, cienki pasek postępu).
/// Dotknięcie otwiera pełny ekran odtwarzacza. Ukryty, gdy nic nie jest w kolejce.
/// </summary>
public partial class MiniPlayerView : ContentView
{
    private readonly MiniPlayerViewModel? _viewModel;

    public MiniPlayerView()
    {
        InitializeComponent();
        _viewModel = IPlatformApplication.Current?.Services?.GetService<MiniPlayerViewModel>();
        if (_viewModel is null)
        {
            IsVisible = false;
            return;
        }

        BindingContext = _viewModel;
    }

    /// <summary>
    /// Dokłada pasek bieżącego utworu na dole strony — nad dolnym paskiem zakładek.
    /// Wywoływane raz w konstruktorze strony, po <c>InitializeComponent()</c>.
    /// </summary>
    public static void AttachTo(ContentPage page)
    {
        var content = page.Content;
        if (content is null)
        {
            return;
        }

        page.Content = null;
        var host = new Grid { RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)] };
        host.Add(content, 0, 0);
        host.Add(new MiniPlayerView(), 0, 1);
        page.Content = host;
    }

    private async void OnOpenTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.OpenAsync();
        }
    }

    private async void OnPlayPauseClicked(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.TogglePlayPauseAsync();
        }
    }
}
