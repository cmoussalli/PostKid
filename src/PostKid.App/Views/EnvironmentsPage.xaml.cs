using PostKid.App.ViewModels;

namespace PostKid.App.Views;

public partial class EnvironmentsPage : ContentPage
{
    public EnvironmentsPage(EnvironmentsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
    }

    public EnvironmentsViewModel ViewModel { get; }
}
