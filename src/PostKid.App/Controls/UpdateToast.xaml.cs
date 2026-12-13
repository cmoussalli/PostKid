using System.ComponentModel;
using PostKid.App.ViewModels;

namespace PostKid.App.Controls;

/// <summary>Follows <see cref="UpdateViewModel.IsAvailable"/>: slides in from below, fades out.</summary>
public partial class UpdateToast : ContentView
{
    private UpdateViewModel? _viewModel;

    public UpdateToast() => InitializeComponent();

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = BindingContext as UpdateViewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UpdateViewModel.IsAvailable) || _viewModel is null)
            return;

        if (_viewModel.IsAvailable)
        {
            Card.Opacity = 0;
            Card.TranslationY = 24;
            IsVisible = true;
            await Task.WhenAll(Card.FadeToAsync(1, 220), Card.TranslateToAsync(0, 0, 320, Easing.CubicOut));
        }
        else if (IsVisible)
        {
            await Task.WhenAll(Card.FadeToAsync(0, 150), Card.TranslateToAsync(0, 16, 150, Easing.CubicIn));
            if (_viewModel?.IsAvailable != true)
                IsVisible = false;
        }
    }
}
