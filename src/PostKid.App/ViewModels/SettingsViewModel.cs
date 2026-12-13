using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Models;
using PostKid.Core.Storage;
using PostKid.Core.Text;

namespace PostKid.App.ViewModels;

public sealed partial class RecentWorkspaceItem(string path, SettingsViewModel owner) : ObservableObject
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public bool Exists => File.Exists(Path);
    public string State => Exists ? "" : "missing";

    [RelayCommand] private Task Open() => owner.OpenPathAsync(Path);
    [RelayCommand] private void Forget() => owner.Forget(this);
}

public sealed partial class SettingsViewModel(WorkspaceService workspace, DialogService dialogs, NavigationService navigation) : ObservableObject
{
    private bool _loading;

    public IReadOnlyList<Option<ThemePreference>> Themes { get; } =
        [new(ThemePreference.System, "Match system"), new(ThemePreference.Light, "Light"), new(ThemePreference.Dark, "Dark")];

    public ObservableCollection<RecentWorkspaceItem> Recent { get; } = [];

    [ObservableProperty] public partial string WorkspacePath { get; set; } = "";
    [ObservableProperty] public partial string WorkspaceSize { get; set; } = "";
    [ObservableProperty] public partial Option<ThemePreference>? SelectedTheme { get; set; }
    [ObservableProperty] public partial string TimeoutSeconds { get; set; } = "30";
    [ObservableProperty] public partial bool FollowRedirects { get; set; }
    [ObservableProperty] public partial bool VerifySsl { get; set; }
    [ObservableProperty] public partial bool AddDefaultHeaders { get; set; }
    [ObservableProperty] public partial string HistoryLimit { get; set; } = "500";
    [ObservableProperty] public partial bool SaveResponses { get; set; }
    [ObservableProperty] public partial string MaxBodyKb { get; set; } = "1024";

    public string DefaultLocation => WorkspaceService.DefaultPath;

    public Task LoadAsync()
    {
        _loading = true;
        try
        {
            var s = workspace.Settings;
            WorkspacePath = workspace.FilePath;
            WorkspaceSize = File.Exists(workspace.FilePath) ? BodyFormatter.FormatSize(new FileInfo(workspace.FilePath).Length) : "";
            SelectedTheme = Themes.First(t => t.Value == s.Theme);
            TimeoutSeconds = s.RequestTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            FollowRedirects = s.FollowRedirects;
            VerifySsl = s.VerifySsl;
            AddDefaultHeaders = s.AddDefaultHeaders;
            HistoryLimit = s.HistoryLimit.ToString(CultureInfo.InvariantCulture);
            SaveResponses = s.SaveResponsesInHistory;
            MaxBodyKb = s.MaxHistoryBodyKb.ToString(CultureInfo.InvariantCulture);

            Recent.Clear();
            foreach (var p in workspace.RecentWorkspaces.Where(p => !string.Equals(p, workspace.FilePath, StringComparison.OrdinalIgnoreCase)))
                Recent.Add(new RecentWorkspaceItem(p, this));
        }
        finally
        {
            _loading = false;
        }
        return Task.CompletedTask;
    }

    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is nameof(WorkspacePath) or nameof(WorkspaceSize))
            return;
        await PersistAsync();
    }

    private async Task PersistAsync()
    {
        var s = workspace.Settings;
        s.Theme = SelectedTheme?.Value ?? ThemePreference.System;
        s.RequestTimeoutSeconds = ParseInt(TimeoutSeconds, s.RequestTimeoutSeconds, 0, 3600);
        s.FollowRedirects = FollowRedirects;
        s.VerifySsl = VerifySsl;
        s.AddDefaultHeaders = AddDefaultHeaders;
        s.HistoryLimit = ParseInt(HistoryLimit, s.HistoryLimit, 0, 100_000);
        s.SaveResponsesInHistory = SaveResponses;
        s.MaxHistoryBodyKb = ParseInt(MaxBodyKb, s.MaxHistoryBodyKb, 0, 1024 * 1024);
        await workspace.SaveSettingsAsync();
    }

    private static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) ? Math.Clamp(v, min, max) : fallback;

    // ───────────── Workspace file ─────────────

    [RelayCommand]
    private async Task OpenWorkspace()
    {
        var path = await dialogs.PickWorkspaceFileAsync();
        if (path is not null)
            await OpenPathAsync(path);
    }

    [RelayCommand]
    private async Task NewWorkspace()
    {
        var path = await dialogs.PickWorkspaceSaveLocationAsync("workspace" + Workspace.FileExtension);
        if (path is not null)
            await OpenPathAsync(path);
    }

    [RelayCommand]
    private async Task MoveWorkspace()
    {
        var path = await dialogs.PickWorkspaceSaveLocationAsync(Path.GetFileName(workspace.FilePath));
        if (path is null || string.Equals(path, workspace.FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        var deleteOld = await dialogs.ConfirmAsync("Move workspace",
            $"PostKid will copy your workspace to\n{path}\nand use it from there.\n\nDelete the original file afterwards?",
            "Move (delete original)", "Copy (keep original)");
        try
        {
            await workspace.MoveAsync(path, deleteOld);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Move failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveCopy()
    {
        var name = Path.GetFileNameWithoutExtension(workspace.FilePath) + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + Workspace.FileExtension;
        var path = await dialogs.PickWorkspaceSaveLocationAsync(name);
        if (path is null) return;
        try
        {
            await workspace.SaveCopyAsync(path);
            await dialogs.AlertAsync("Backup created", path);
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Backup failed", ex.Message);
        }
    }

    [RelayCommand]
    private void Reveal() => DialogService.RevealInFileManager(workspace.FilePath);

    [RelayCommand]
    private async Task CopyPath() => await Clipboard.Default.SetTextAsync(workspace.FilePath);

    public async Task OpenPathAsync(string path)
    {
        if (string.Equals(path, workspace.FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        if (!await workspace.CanSwitchAsync())
            return;
        try
        {
            await workspace.OpenAsync(path);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Could not open workspace", $"{path}\n\n{ex.Message}");
        }
    }

    public void Forget(RecentWorkspaceItem item)
    {
        workspace.RemoveRecent(item.Path);
        Recent.Remove(item);
    }

    [RelayCommand]
    private async Task ClearHistory()
    {
        if (!await dialogs.ConfirmAsync("Clear history", "Delete every entry in the request history?", "Clear")) return;
        await workspace.Current.ClearHistoryAsync();
        WorkspaceSize = BodyFormatter.FormatSize(new FileInfo(workspace.FilePath).Length);
        workspace.NotifyDataChanged("history");
    }

    [RelayCommand]
    private Task Close() => navigation.PopAsync();
}
