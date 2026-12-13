using CommunityToolkit.Maui;
using CommunityToolkit.Maui.Storage;
using Microsoft.Extensions.Logging;
using PostKid.App.Services;
using PostKid.App.ViewModels;
using PostKid.App.Views;

namespace PostKid.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit();

        builder.ConfigureMauiHandlers(handlers =>
        {
            PlatformTweaks.Apply();
#if WINDOWS || MACCATALYST
            handlers.AddHandler<Controls.CodeEditor, Controls.CodeEditorHandler>();
#endif
        });

        // The workspace (SQLite file) is opened before any UI is built, so every
        // screen can rely on WorkspaceService.Current being available.
        var workspace = new WorkspaceService();
        workspace.InitializeAsync().GetAwaiter().GetResult();

        builder.Services.AddSingleton(workspace);
        builder.Services.AddSingleton(FileSaver.Default);
        builder.Services.AddSingleton<DialogService>();
        builder.Services.AddSingleton<NavigationService>();
        builder.Services.AddSingleton<RequestRunner>();

        builder.Services.AddSingleton<WelcomeViewModel>();
        builder.Services.AddSingleton<UpdateViewModel>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();
        builder.Services.AddTransient<EnvironmentsViewModel>();
        builder.Services.AddTransient<EnvironmentsPage>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<CollectionSettingsViewModel>();
        builder.Services.AddTransient<CollectionSettingsPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
