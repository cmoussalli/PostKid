using PostKid.App.ViewModels;

namespace PostKid.App.Views;

public partial class CollectionSettingsPage : ContentPage
{
    public CollectionSettingsPage(CollectionSettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
    }

    public CollectionSettingsViewModel ViewModel { get; }
}
