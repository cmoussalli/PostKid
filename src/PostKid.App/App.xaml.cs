using PostKid.App.Views;

namespace PostKid.App;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
    }

    // The page is resolved here (not injected into the constructor) so that the
    // application resources above are loaded before any XAML references them.
    protected override Window CreateWindow(IActivationState? activationState) => new(_services.GetRequiredService<MainPage>())
    {
        Title = "PostKid",
        Width = 1440,
        Height = 900,
        MinimumWidth = 1000,
        MinimumHeight = 640,
    };
}
