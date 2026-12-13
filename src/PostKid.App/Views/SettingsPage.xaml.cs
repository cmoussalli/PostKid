using PostKid.App.ViewModels;

namespace PostKid.App.Views;

public partial class SettingsPage : ContentPage
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
    }

    public SettingsViewModel ViewModel { get; }
}
