using MusicSync.AndroidApp.Services.Player;
using MusicSync.AndroidApp.ViewModels;

namespace MusicSync.AndroidApp.Views;

/// <summary>Full-screen currently playing track: cover art, seekable progress, controls, modes, queue, and slide-down dismissal.</summary>
public partial class NowPlayingPage : ContentPage
{
    private readonly NowPlayingViewModel _viewModel;
    private readonly IAudioOutputController _audioOutput;
    private readonly ShellPlayerNavigator? _navigator;
    private bool _isUserDragging;
    private bool _animateOnOpen = true;
    private bool _hasOpened;
    private bool _isAnimatingOpen;
    private bool _isClosing;
    private bool _isPanActive;
    private bool _isVerticalSwipe;
    private double _activeDragOffsetY;
    private double _lastDragDeltaY;

    public NowPlayingPage(
        NowPlayingViewModel viewModel,
        IAudioOutputController audioOutput,
        IPlayerNavigator? navigator = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _audioOutput = audioOutput;
        _navigator = navigator as ShellPlayerNavigator;
        _animateOnOpen = _navigator is null || !_navigator.IsReducedMotion;
        BindingContext = _viewModel;
        RootHost.SizeChanged += OnRootHostSizeChanged;
    }

    /// <summary>Configures initial visual state before modal push so no un-animated frame flashes before layout.</summary>
    internal void PrepareForOpen(bool animate)
    {
        _animateOnOpen = animate;
        _hasOpened = false;
        _isClosing = false;
        SheetRoot.Opacity = animate ? 0 : 1;
        SheetRoot.TranslationY = 0;
        Backdrop.Opacity = animate ? 0 : NowPlayingMotionPolicy.MaxBackdropOpacity;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
        TryStartOpenAnimation();
    }

    protected override void OnDisappearing()
    {
        _isUserDragging = false;
        ResetPanTracking();
        _viewModel.Detach();
        base.OnDisappearing();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler is null)
        {
            _navigator?.NotifyNowPlayingClosed();
        }
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync();
        return true;
    }

    private void OnRootHostSizeChanged(object? sender, EventArgs e) => TryStartOpenAnimation();

    private void TryStartOpenAnimation()
    {
        if (_hasOpened || RootHost.Height <= 0)
        {
            return;
        }

        _hasOpened = true;
        _ = PlayOpenAnimationAsync();
    }

    private async Task PlayOpenAnimationAsync()
    {
        var plan = _animateOnOpen
            ? (_navigator?.GetOpenMotionPlan() ?? NowPlayingMotionPolicy.ForOpen(reducedMotion: false))
            : new NowPlayingMotionPlan(false, 0);

        if (!plan.Animate || RootHost.Height <= 0)
        {
            SheetRoot.TranslationY = 0;
            SheetRoot.Opacity = 1;
            Backdrop.Opacity = NowPlayingMotionPolicy.MaxBackdropOpacity;
            return;
        }

        _isAnimatingOpen = true;
        try
        {
            SheetRoot.TranslationY = RootHost.Height;
            SheetRoot.Opacity = 1;
            Backdrop.Opacity = 0;
            await Task.WhenAll(
                SheetRoot.TranslateToAsync(0, 0, plan.DurationMs, Easing.CubicOut),
                Backdrop.FadeToAsync(NowPlayingMotionPolicy.MaxBackdropOpacity, plan.DurationMs, Easing.CubicOut));
        }
        finally
        {
            _isAnimatingOpen = false;
        }
    }

    internal async Task CloseAsync()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        ResetPanTracking();
        SheetRoot.CancelAnimations();
        Backdrop.CancelAnimations();

        try
        {
            var plan = _navigator?.GetCloseMotionPlan() ?? NowPlayingMotionPolicy.ForClose(reducedMotion: false);
            if (plan.Animate && RootHost.Height > 0)
            {
                await Task.WhenAll(
                    SheetRoot.TranslateToAsync(0, RootHost.Height, plan.DurationMs, Easing.CubicOut),
                    Backdrop.FadeToAsync(0, plan.DurationMs, Easing.CubicOut));
            }
            else
            {
                Backdrop.Opacity = 0;
            }

            if (Navigation.ModalStack.Contains(this))
            {
                await Navigation.PopModalAsync(animated: false);
            }
            else if (Shell.Current is not null)
            {
                await Shell.Current.GoToAsync("..", animate: false);
            }
        }
        finally
        {
            _isClosing = false;
            _navigator?.NotifyNowPlayingClosed();
        }
    }

    private async void OnCollapseClicked(object? sender, EventArgs e) => await CloseAsync();

    private void OnSheetPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (_isUserDragging || _isClosing || _isAnimatingOpen)
        {
            if (e.StatusType is GestureStatus.Completed or GestureStatus.Canceled)
            {
                ResetPanTracking();
            }

            return;
        }

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _isPanActive = true;
                _isVerticalSwipe = false;
                _activeDragOffsetY = 0;
                _lastDragDeltaY = 0;
                break;

            case GestureStatus.Running:
                if (!_isPanActive)
                {
                    return;
                }

                if (!_isVerticalSwipe)
                {
                    if (e.TotalY > 8 && Math.Abs(e.TotalY) > Math.Abs(e.TotalX) * 1.2)
                    {
                        _isVerticalSwipe = true;
                        SheetRoot.CancelAnimations();
                        Backdrop.CancelAnimations();
                    }
                    else
                    {
                        return;
                    }
                }

                var offset = NowPlayingMotionPolicy.ClampDragOffset(e.TotalY);
                _lastDragDeltaY = offset - _activeDragOffsetY;
                _activeDragOffsetY = offset;
                SheetRoot.TranslationY = offset;
                Backdrop.Opacity = NowPlayingMotionPolicy.BackdropOpacity(offset, RootHost.Height);
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                if (!_isPanActive)
                {
                    return;
                }

                var wasSwipe = _isVerticalSwipe;
                var draggedY = _activeDragOffsetY;
                var lastDelta = _lastDragDeltaY;
                ResetPanTracking();

                if (!wasSwipe)
                {
                    return;
                }

                if (NowPlayingMotionPolicy.ShouldDismissAfterDrag(draggedY, RootHost.Height, lastDelta))
                {
                    _ = CloseAsync();
                }
                else
                {
                    _ = SnapBackAsync();
                }

                break;
        }
    }

    private async Task SnapBackAsync()
    {
        var plan = _navigator?.GetSnapBackMotionPlan() ?? NowPlayingMotionPolicy.ForSnapBack(reducedMotion: false);
        if (!plan.Animate)
        {
            SheetRoot.TranslationY = 0;
            Backdrop.Opacity = NowPlayingMotionPolicy.MaxBackdropOpacity;
            return;
        }

        await Task.WhenAll(
            SheetRoot.TranslateToAsync(0, 0, plan.DurationMs, Easing.CubicOut),
            Backdrop.FadeToAsync(NowPlayingMotionPolicy.MaxBackdropOpacity, plan.DurationMs, Easing.CubicOut));
    }

    private void ResetPanTracking()
    {
        _isPanActive = false;
        _isVerticalSwipe = false;
        _activeDragOffsetY = 0;
        _lastDragDeltaY = 0;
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
        if (_navigator is not null)
        {
            await _navigator.OpenQueueAsync();
        }
        else if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync(ShellPlayerNavigator.QueueRoute);
        }
    }
}
