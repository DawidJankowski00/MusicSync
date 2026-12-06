using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Lista następnych utworów w kolejce z możliwością przeskoku do wybranego.</summary>
public partial class QueuePage : ContentPage
{
    private readonly QueueViewModel _viewModel;

    public QueuePage(QueueViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Detach();
        base.OnDisappearing();
    }

    private async void OnUpcomingTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is QueueTrackItem item)
        {
            await _viewModel.SkipToAsync(item);
        }
    }
}
