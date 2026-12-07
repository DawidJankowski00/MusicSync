using Microsoft.Maui.Controls.Shapes;
using MusicSync.AndroidApp.Services.Player;
using MauiPath = Microsoft.Maui.Controls.Shapes.Path;

namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Wektorowa ikona bieżącego wyjścia dźwięku (głośnik, słuchawki przewodowe, Bluetooth, USB).
/// Gdy wybrane jest wyjście inne niż głośnik telefonu, świeci kolorem akcentu (<c>#FF7A1A</c>).
/// </summary>
public sealed class AudioOutputIconView : ContentView
{
    private static readonly PathGeometryConverter GeometryConverter = new();

    private static readonly Color DefaultAccent = Color.FromArgb("#FF7A1A");
    private static readonly Color DefaultInactive = Color.FromArgb("#BDBDBD");

    private const string SpeakerPathData =
        "M3,9V15H7L12,20V4L7,9H3ZM16.5,12C16.5,10.23 15.48,8.71 14,7.97V16.02C15.48,15.29 16.5,13.77 16.5,12ZM14,3.23V5.29C16.89,6.15 19,8.83 19,12C19,15.17 16.89,17.85 14,18.71V20.77C18.01,19.86 21,16.28 21,12C21,7.72 18.01,4.14 14,3.23Z";

    private const string WiredPathData =
        "M12,3A9,9 0 0,0 3,12V19A2,2 0 0,0 5,21H9V13H5V12A7,7 0 0,1 12,5A7,7 0 0,1 19,12V13H15V21H19A2,2 0 0,0 21,19V12A9,9 0 0,0 12,3Z";

    private const string BluetoothPathData =
        "M17.71,7.71L12,2H11V9.59L6.41,5L5,6.41L10.59,12L5,17.59L6.41,19L11,14.41V22H12L17.71,16.29L13.41,12L17.71,7.71ZM13,5.83L14.88,7.71L13,9.59V5.83ZM14.88,16.29L13,18.17V14.41L14.88,16.29Z";

    private const string UsbPathData =
        "M15,7V11H16V13H13V5H15L12,1L9,5H11V13H8V10.93C8.7,10.56 9.2,9.85 9.2,9A2.2,2.2 0 0,0 7,6.8A2.2,2.2 0 0,0 4.8,9C4.8,9.85 5.3,10.56 6,10.93V13A2,2 0 0,0 8,15H11V18.05C10.29,18.41 9.8,19.15 9.8,20A2.2,2.2 0 0,0 12,22.2A2.2,2.2 0 0,0 14.2,20C14.2,19.15 13.71,18.41 13,18.05V15H16A2,2 0 0,0 18,13V11H19V7H15Z";

    private const string OtherPathData =
        "M12,3A9,9 0 1,0 21,12A9,9 0 0,0 12,3ZM12,17A5,5 0 1,1 17,12A5,5 0 0,1 12,17Z";

    public static readonly BindableProperty KindProperty = BindableProperty.Create(
        nameof(Kind),
        typeof(AudioOutputKind),
        typeof(AudioOutputIconView),
        AudioOutputKind.Speaker,
        propertyChanged: (bindable, _, _) => ((AudioOutputIconView)bindable).UpdateIcon());

    public static readonly BindableProperty IsActiveProperty = BindableProperty.Create(
        nameof(IsActive),
        typeof(bool),
        typeof(AudioOutputIconView),
        false,
        propertyChanged: (bindable, _, _) => ((AudioOutputIconView)bindable).UpdateIcon());

    private readonly MauiPath _path;

    public AudioOutputIconView()
    {
        _path = new MauiPath
        {
            Aspect = Stretch.Uniform,
            StrokeThickness = 0,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        Content = _path;
        UpdateIcon();
    }

    public AudioOutputKind Kind
    {
        get => (AudioOutputKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private void UpdateIcon()
    {
        var data = Kind switch
        {
            AudioOutputKind.Wired => WiredPathData,
            AudioOutputKind.Bluetooth => BluetoothPathData,
            AudioOutputKind.Usb => UsbPathData,
            AudioOutputKind.Other => OtherPathData,
            _ => SpeakerPathData
        };

        _path.Data = (Geometry)GeometryConverter.ConvertFromInvariantString(data)!;
        var tint = IsActive ? ResolveColor("Accent", DefaultAccent) : ResolveColor("TextSecondary", DefaultInactive);
        _path.Fill = new SolidColorBrush(tint);
    }

    private static Color ResolveColor(string key, Color fallback)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var raw) == true && raw is Color color)
        {
            return color;
        }

        return fallback;
    }
}

/// <summary>
/// Zapasowy arkusz wyboru wyjścia dźwięku (pokazywany, gdy systemowe okno MediaRouter nie otwiera się).
/// Aktualizuje się na żywo po podłączeniu lub odłączeniu urządzenia.
/// </summary>
public partial class AudioOutputSheet : ContentPage
{
    private readonly IAudioOutputController _controller;

    public AudioOutputSheet(IAudioOutputController controller)
    {
        InitializeComponent();
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.StateChanged += OnControllerStateChanged;
        _controller.Refresh();
        Render(_controller.State);
    }

    protected override void OnDisappearing()
    {
        _controller.StateChanged -= OnControllerStateChanged;
        base.OnDisappearing();
    }

    private void OnControllerStateChanged(object? sender, AudioOutputState state)
    {
        if (MainThread.IsMainThread)
        {
            Render(state);
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(() => Render(state));
        }
    }

    private void Render(AudioOutputState state)
    {
        DevicesContainer.Children.Clear();
        foreach (var device in state.Devices)
        {
            var isCurrent = device.Id == state.CurrentDevice.Id;
            DevicesContainer.Children.Add(BuildRow(device, isCurrent));
        }

        AutoButton.IsVisible = state.HasPreferredDevice;
    }

    private View BuildRow(AudioOutputDevice device, bool isCurrent)
    {
        var accent = ResolveColor("Accent", "#FF7A1A");
        var surfaceElevated = ResolveColor("SurfaceElevated", "#222222");
        var surfaceBorder = ResolveColor("SurfaceBorder", "#2E2E2E");
        var textPrimary = ResolveColor("TextPrimary", "#F5F5F5");
        var textSecondary = ResolveColor("TextSecondary", "#BDBDBD");

        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            ],
            ColumnSpacing = 12
        };

        var icon = new AudioOutputIconView
        {
            Kind = device.Kind,
            IsActive = isCurrent,
            WidthRequest = 22,
            HeightRequest = 22,
            VerticalOptions = LayoutOptions.Center
        };
        grid.Add(icon, 0, 0);

        var labels = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = device.Name,
                    TextColor = isCurrent ? accent : textPrimary,
                    FontSize = 15,
                    FontAttributes = isCurrent ? FontAttributes.Bold : FontAttributes.None,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1
                },
                new Label
                {
                    Text = AudioOutputDeviceClassifier.KindLabel(device.Kind),
                    TextColor = textSecondary,
                    FontSize = 12
                }
            }
        };
        grid.Add(labels, 1, 0);

        if (isCurrent)
        {
            grid.Add(
                new Label
                {
                    Text = "✓",
                    TextColor = accent,
                    FontSize = 16,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                },
                2,
                0);
        }

        var border = new Border
        {
            BackgroundColor = surfaceElevated,
            Stroke = isCurrent ? accent : surfaceBorder,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(12) },
            Padding = new Thickness(14, 12),
            Content = grid
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            await _controller.SelectDeviceAsync(device.Id);
            await CloseAsync();
        };
        border.GestureRecognizers.Add(tap);
        return border;
    }

    private async void OnResetDefaultClicked(object? sender, EventArgs e)
    {
        await _controller.ResetToDefaultAsync();
        await CloseAsync();
    }

    private async void OnCloseClicked(object? sender, EventArgs e) => await CloseAsync();

    private async void OnBackdropTapped(object? sender, TappedEventArgs e) => await CloseAsync();

    private async Task CloseAsync()
    {
        if (Navigation.ModalStack.Contains(this))
        {
            await Navigation.PopModalAsync();
        }
    }

    private static Color ResolveColor(string key, string fallbackHex)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var raw) == true && raw is Color color)
        {
            return color;
        }

        return Color.FromArgb(fallbackHex);
    }
}
