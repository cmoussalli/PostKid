using System.ComponentModel;
using System.Diagnostics;
using PostKid.App.ViewModels;

namespace PostKid.App.Controls;

/// <summary>
/// The welcome dialog. Follows <see cref="WelcomeViewModel.IsOpen"/>: fades in and out, and runs the
/// header animation only while it is visible.
/// </summary>
public partial class WelcomeOverlay : ContentView
{
    private readonly AssistantHeroDrawable _hero = new();
    private readonly Stopwatch _clock = new();
    private WelcomeViewModel? _viewModel;
    private IDispatcherTimer? _timer;

    public WelcomeOverlay()
    {
        InitializeComponent();
        Hero.Drawable = _hero;

        // A fixed card height (capped by the window) keeps the tabs from jumping when the
        // instructions under them change length; the middle part scrolls when needed.
        SizeChanged += (_, _) =>
        {
            if (Height > 0)
                Card.HeightRequest = Math.Min(CardHeight, Height - Card.Margin.VerticalThickness);
        };
    }

    private const double CardHeight = 770;

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = BindingContext as WelcomeViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            if (_viewModel.IsOpen)
                _ = ShowAsync();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WelcomeViewModel.IsOpen) || _viewModel is null)
            return;
        _ = _viewModel.IsOpen ? ShowAsync() : HideAsync();
    }

    private async Task ShowAsync()
    {
        SetBackdrop(0);
        Card.Opacity = 0;
        Card.Scale = 0.96;
        IsVisible = true;
        StartAnimation();
        await Task.WhenAll(
            AnimateBackdropAsync(0, BackdropAlpha, 160),
            Card.FadeToAsync(1, 180),
            Card.ScaleToAsync(1, 240, Easing.CubicOut));
    }

    private async Task HideAsync()
    {
        await Task.WhenAll(
            AnimateBackdropAsync(BackdropAlpha, 0, 120),
            Card.FadeToAsync(0, 120),
            Card.ScaleToAsync(0.97, 120, Easing.CubicIn));
        if (_viewModel?.IsOpen == true)
            return; // reopened while fading out
        IsVisible = false;
        _timer?.Stop();
        _clock.Reset();
    }

    private const double BackdropAlpha = 0.5;

    // The backdrop is dimmed through its colour: an opacity animation on it was not rendered on Windows.
    private void SetBackdrop(double alpha) => Backdrop.BackgroundColor = Color.FromRgba(0, 0, 0, alpha);

    private Task AnimateBackdropAsync(double from, double to, uint length)
    {
        var done = new TaskCompletionSource();
        Backdrop.AbortAnimation("Dim");
        new Animation(SetBackdrop, from, to, Easing.CubicOut).Commit(Backdrop, "Dim", 16, length, finished: (_, _) => done.TrySetResult());
        return done.Task;
    }

    private void StartAnimation()
    {
        if (_timer is null)
        {
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += (_, _) =>
            {
                _hero.Time = _clock.Elapsed.TotalSeconds;
                _hero.Dark = Application.Current?.RequestedTheme == AppTheme.Dark;
                Hero.Invalidate();
            };
        }
        _clock.Restart();
        _timer.Start();
    }
}
