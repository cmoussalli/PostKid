using System.Windows.Input;
using PostKid.App.ViewModels;

namespace PostKid.App.Views;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private bool _acceleratorsAdded;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await _viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            await DisplayAlertAsync("PostKid", "Something went wrong while loading the workspace:\n" + ex.Message, "OK");
        }
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
#if WINDOWS
        // MAUI only renders MenuBarItems inside Shell/NavigationPage on Windows, so the same
        // shortcuts are registered as native keyboard accelerators on the page root instead.
        if (_acceleratorsAdded || Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement root)
            return;
        _acceleratorsAdded = true;

        const Windows.System.VirtualKeyModifiers ctrl = Windows.System.VirtualKeyModifiers.Control;
        const Windows.System.VirtualKeyModifiers ctrlShift = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift;
        Add(root, Windows.System.VirtualKey.Enter, ctrl, _viewModel.SendCurrentCommand);
        Add(root, Windows.System.VirtualKey.S, ctrl, _viewModel.SaveCurrentCommand);
        Add(root, Windows.System.VirtualKey.N, ctrl, _viewModel.NewRequestCommand);
        Add(root, Windows.System.VirtualKey.N, ctrlShift, _viewModel.NewCollectionCommand);
        Add(root, Windows.System.VirtualKey.W, ctrl, _viewModel.CloseTabCommand);
        Add(root, Windows.System.VirtualKey.Tab, ctrl, _viewModel.NextTabCommand);
        Add(root, Windows.System.VirtualKey.O, ctrl, _viewModel.OpenWorkspaceCommand);
        Add(root, Windows.System.VirtualKey.I, ctrl, _viewModel.ImportCommand);
        Add(root, Windows.System.VirtualKey.I, ctrlShift, _viewModel.ImportOpenApiCommand);
        Add(root, Windows.System.VirtualKey.E, ctrl, _viewModel.OpenEnvironmentsCommand);
        Add(root, Windows.System.VirtualKey.Number1, ctrl, _viewModel.SelectSidebarCommand, "Collections");
        Add(root, Windows.System.VirtualKey.Number2, ctrl, _viewModel.SelectSidebarCommand, "History");
        Add(root, Windows.System.VirtualKey.F1, Windows.System.VirtualKeyModifiers.None, _viewModel.ShowWelcomeCommand);

        // Esc closes the welcome dialog; when it is not open the key is left alone.
        var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            if (!_viewModel.Welcome.IsOpen)
                return;
            _viewModel.Welcome.CloseCommand.Execute(null);
            e.Handled = true;
        };
        root.KeyboardAccelerators.Add(escape);
#endif
    }

#if WINDOWS
    private static void Add(Microsoft.UI.Xaml.UIElement root, Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers, ICommand command, object? parameter = null)
    {
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            if (command.CanExecute(parameter))
                command.Execute(parameter);
            e.Handled = true;
        };
        root.KeyboardAccelerators.Add(accelerator);
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
    }
#endif
}
