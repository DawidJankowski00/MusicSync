using ZXing.Net.Maui;

namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Pełnoekranowa strona skanera kodów QR dla parowania z serwerem PC.
/// Zwraca surowy tekst pierwszego odczytanego kodu QR przez <see cref="ResultTask"/>
/// albo <c>null</c> po anulowaniu przez użytkownika.
/// </summary>
public partial class QrScanPage : ContentPage
{
    private readonly TaskCompletionSource<string?> _resultTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _completed;

    public QrScanPage()
    {
        InitializeComponent();
        BarcodeReader.Options = new BarcodeReaderOptions
        {
            Formats = BarcodeFormat.QrCode,
            AutoRotate = true,
            Multiple = false
        };
    }

    public Task<string?> ResultTask => _resultTcs.Task;

    protected override void OnDisappearing()
    {
        BarcodeReader.IsDetecting = false;
        if (Interlocked.Exchange(ref _completed, 1) == 0)
        {
            _resultTcs.TrySetResult(null);
        }

        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CancelAndCloseAsync();
        return true;
    }

    private void OnBarcodesDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        var rawValue = e.Results?.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Value))?.Value;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return;
        }

        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            BarcodeReader.IsDetecting = false;
            try
            {
                await Navigation.PopModalAsync(animated: true);
            }
            catch
            {
                // Ignorujemy błąd zamknięcia, jeśli strona została już zdjęta ze stosu nawigacji.
            }

            _resultTcs.TrySetResult(rawValue);
        });
    }

    private async void OnCancelClicked(object? sender, EventArgs e) =>
        await CancelAndCloseAsync();

    private async Task CancelAndCloseAsync()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        BarcodeReader.IsDetecting = false;
        try
        {
            await Navigation.PopModalAsync(animated: true);
        }
        catch
        {
        }

        _resultTcs.TrySetResult(null);
    }
}
