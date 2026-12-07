using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Pełny ekran odtwarzanego utworu: okładka, postęp z przewijaniem, sterowanie, tryby i kolejka.</summary>
public partial class NowPlayingPage : ContentPage
{
    private readonly NowPlayingViewModel _viewModel;
    private readonly IAudioOutputController _audioOutput;
    private bool _isUserDragging;

    public NowPlayingPage(NowPlayingViewModel viewModel, IAudioOutputController audioOutput)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _audioOutput = audioOutput;
        BindingContext = _viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
    }

    protected override void OnDisappearing()
    {
        _isUserDragging = false;
        _viewModel.Detach();
        base.OnDisappearing();
    }

    private async void OnCollapseClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync("..");
        }
    }

    private void OnSeekDragStarted(object? sender, EventArgs e)
    {
        _isUserDragging = true;
        _viewModel.BeginSeek();
    }

    private void OnSeekValueChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_isUserDragging)
        {
            _viewModel.PreviewSeek(e.NewValue);
        }
    }

    private async void OnSeekDragCompleted(object? sender, EventArgs e)
    {
        _isUserDragging = false;
        await _viewModel.CommitSeekAsync(SeekSlider.Value);
    }

    private async void OnShuffleClicked(object? sender, EventArgs e) => await _viewModel.ToggleShuffleAsync();

    private async void OnPreviousClicked(object? sender, EventArgs e) => await _viewModel.PreviousAsync();

    private async void OnPlayPauseClicked(object? sender, EventArgs e) => await _viewModel.TogglePlayPauseAsync();

    private async void OnNextClicked(object? sender, EventArgs e) => await _viewModel.NextAsync();

    private async void OnRepeatClicked(object? sender, EventArgs e) => await _viewModel.CycleRepeatAsync();

    private async void OnAudioOutputClicked(object? sender, EventArgs e)
    {
        await _audioOutput.OpenSwitcherAsync(() => Navigation.PushModalAsync(new AudioOutputSheet(_audioOutput)));
    }

    private async void OnQueueClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync(ShellPlayerNavigator.QueueRoute);
        }
    }
}
