namespace PostKid.App.Services;

/// <summary>Opens secondary screens (settings, environments, collection settings) as full-window modal pages.</summary>
public sealed class NavigationService(IServiceProvider services)
{
    private static INavigation Navigation =>
        Application.Current?.Windows.FirstOrDefault()?.Page?.Navigation ?? throw new InvalidOperationException("No window is open.");

    public async Task<TPage> PushAsync<TPage>(Func<TPage, Task>? initialize = null) where TPage : Page
    {
        var page = services.GetRequiredService<TPage>();
        if (initialize is not null)
            await initialize(page);
        await Navigation.PushModalAsync(page, animated: false);
        return page;
    }

    public Task PopAsync() => Navigation.ModalStack.Count > 0 ? Navigation.PopModalAsync(animated: false) : Task.CompletedTask;
}
