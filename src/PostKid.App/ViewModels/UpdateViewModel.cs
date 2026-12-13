using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Updates;

namespace PostKid.App.ViewModels;

/// <summary>
/// Checks GitHub for a newer PostKid release (a few seconds after start-up, and from Help) and
/// drives the "update available" toast. A version the user chose to skip is not offered again on
/// start-up, but a manual check still shows it.
/// </summary>
public sealed partial class UpdateViewModel(DialogService dialogs) : ObservableObject
{
    private const string SkippedKey = "update.skipped";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private ReleaseInfo? _release;
    private bool _checking;

    /// <summary>
    /// The app version ("1.1.0"), from ApplicationDisplayVersion, which MAUI writes into the assembly's
    /// informational version. AppInfo.VersionString is not used: an unpackaged Windows app reports the
    /// generated package manifest's version there (e.g. 1.0.0.1), not ApplicationDisplayVersion.
    /// </summary>
    public static string CurrentVersion { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var informational = typeof(UpdateViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        foreach (var candidate in new[] { informational, AppInfo.Current.VersionString })
            if (UpdateChecker.TryParseVersion(candidate, out var v))
                return UpdateChecker.Display(v);
        return "0.0.0";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle))]
    public partial bool IsAvailable { get; set; }

    public string Title => _release is null ? "" : $"PostKid {UpdateChecker.Display(_release.Version)} is available";
    public string Subtitle => $"You have {CurrentVersion}. Download the setup and run it: it updates in place and keeps your workspaces.";

    /// <summary>Background check on start-up: silent on errors and when up to date.</summary>
    public async Task CheckOnStartupAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(4));
        await CheckAsync(manual: false);
    }

    [RelayCommand]
    private Task CheckNow() => CheckAsync(manual: true);

    private async Task CheckAsync(bool manual)
    {
        if (_checking)
            return;
        _checking = true;
        try
        {
            var latest = await UpdateChecker.GetLatestAsync(Http, CurrentVersion);
            if (latest is not null && UpdateChecker.IsNewer(latest, CurrentVersion))
            {
                var skipped = Preferences.Default.Get(SkippedKey, "");
                if (manual || skipped != latest.Tag)
                {
                    _release = latest;
                    IsAvailable = false; // re-raise so the toast animates in again on a manual check
                    IsAvailable = true;
                    return;
                }
            }
            if (manual)
                await dialogs.AlertAsync("Check for updates", $"You're up to date: PostKid {CurrentVersion} is the latest version.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (manual)
                await dialogs.AlertAsync("Check for updates", $"Could not reach GitHub to check for updates.\n\n{ex.Message}");
        }
        finally
        {
            _checking = false;
        }
    }

    [RelayCommand]
    private async Task Download()
    {
        if (_release is null)
            return;
        await Launcher.Default.OpenAsync(_release.DownloadUrl ?? _release.PageUrl);
        IsAvailable = false;
    }

    [RelayCommand]
    private async Task ReleaseNotes()
    {
        if (_release is not null)
            await Launcher.Default.OpenAsync(_release.PageUrl);
    }

    [RelayCommand]
    private void Dismiss() => IsAvailable = false;

    [RelayCommand]
    private void Skip()
    {
        if (_release is not null)
            Preferences.Default.Set(SkippedKey, _release.Tag);
        IsAvailable = false;
    }
}
