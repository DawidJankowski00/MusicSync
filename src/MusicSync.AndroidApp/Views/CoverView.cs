using System.ComponentModel;
using MusicSync.AndroidApp.ViewModels;
using Microsoft.Maui.Controls.Shapes;

namespace MusicSync.AndroidApp.Views;

/// <summary>
/// Okładka: kolorowe tło z monogramem, a po wczytaniu obrazu z pliku — sam obraz.
/// Obraz wczytuje się dopiero, gdy kontrolka trafi na ekran (listy są wirtualizowane).
/// </summary>
public sealed class CoverView : ContentView
{
    public static readonly BindableProperty CoverProperty = BindableProperty.Create(
        nameof(Cover), typeof(CoverArtViewModel), typeof(CoverView), null,
        propertyChanged: (bindable, oldValue, newValue) =>
            ((CoverView)bindable).OnCoverChanged(oldValue as CoverArtViewModel, newValue as CoverArtViewModel));

    public static readonly BindableProperty CornerRadiusProperty = BindableProperty.Create(
        nameof(CornerRadius), typeof(double), typeof(CoverView), 8d,
        propertyChanged: (bindable, _, newValue) => ((CoverView)bindable).ApplyCornerRadius((double)newValue));

    private readonly Border _border;
    private readonly Label _monogram;
    private readonly Image _image;

    public CoverView()
    {
        _monogram = new Label
        {
            TextColor = Colors.White,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        _image = new Image { Aspect = Aspect.AspectFill, IsVisible = false };

        var grid = new Grid();
        grid.Children.Add(_monogram);
        grid.Children.Add(_image);

        _border = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(8) },
            BackgroundColor = Colors.DimGray,
            Content = grid
        };
        Content = _border;
        SizeChanged += (_, _) => _monogram.FontSize = Math.Max(10, Math.Min(Width, Height) * 0.34);
    }

    public CoverArtViewModel? Cover
    {
        get => (CoverArtViewModel?)GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    private void ApplyCornerRadius(double radius) =>
        _border.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(radius) };

    private void OnCoverChanged(CoverArtViewModel? oldCover, CoverArtViewModel? newCover)
    {
        if (oldCover is not null)
        {
            oldCover.PropertyChanged -= OnCoverPropertyChanged;
        }

        if (newCover is null)
        {
            _monogram.Text = string.Empty;
            _image.IsVisible = false;
            _image.Source = null;
            return;
        }

        newCover.PropertyChanged += OnCoverPropertyChanged;
        Render(newCover);
        _ = newCover.EnsureLoadedAsync();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler is null && Cover is { } cover)
        {
            cover.PropertyChanged -= OnCoverPropertyChanged;
        }
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is not null && Cover is { } cover)
        {
            cover.PropertyChanged -= OnCoverPropertyChanged;
            cover.PropertyChanged += OnCoverPropertyChanged;
            Render(cover);
            _ = cover.EnsureLoadedAsync();
        }
    }

    private void OnCoverPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is CoverArtViewModel cover)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                // Komórka mogła zostać w międzyczasie zrecyklingowana na inną okładkę.
                if (ReferenceEquals(Cover, cover))
                {
                    Render(cover);
                }
            });
        }
    }

    private void Render(CoverArtViewModel cover)
    {
        _border.BackgroundColor = Color.TryParse(cover.ColorHex, out var color) ? color : Colors.DimGray;
        _monogram.Text = cover.Monogram;
        if (cover.ImageBytes is { Length: > 0 } bytes)
        {
            _image.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
            _image.IsVisible = true;
            _monogram.IsVisible = false;
        }
        else
        {
            _image.IsVisible = false;
            _monogram.IsVisible = true;
        }
    }
}
