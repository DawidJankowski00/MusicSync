namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Zakładka startowa „Odtwarzacz”: na tym etapie stan pusty z przejściem do zakładki „Dodaj playlistę”.
/// </summary>
public partial class PlayerPage : ContentPage
{
    public PlayerPage()
    {
        InitializeComponent();
    }

    private async void OnAddPlaylistClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync("//MainPage");
        }
    }
}
