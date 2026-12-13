using System.Text.Json;
using PostKid.Core.Models;
using PostKid.Core.Storage;

namespace PostKid.App.Services;

/// <summary>
/// Owns the currently open workspace file. The only thing kept outside the workspace is
/// the pointer to it (and a short "recent files" list) in the OS preferences store, so the
/// user decides where all their data lives.
/// </summary>
public sealed class WorkspaceService
{
    private const string PathKey = "workspace.path";
    private const string RecentKey = "workspace.recent";
    private const int MaxRecent = 8;

    private Workspace? _current;

    public Workspace Current => _current ?? throw new InvalidOperationException("No workspace is open.");
    public AppSettings Settings { get; private set; } = new();

    /// <summary>Set when the remembered workspace could not be opened at startup.</summary>
    public string? StartupWarning { get; private set; }

    public event EventHandler? WorkspaceChanged;
    public event EventHandler? SettingsChanged;

    /// <summary>Raised by secondary screens after they change data ("environments", "collections").</summary>
    public event EventHandler<string>? DataChanged;

    /// <summary>Asked before switching to another workspace (the main screen uses it to protect unsaved tabs).</summary>
    public Func<Task<bool>>? ConfirmSwitchAsync { get; set; }

    public void NotifyDataChanged(string what) => DataChanged?.Invoke(this, what);

    public async Task<bool> CanSwitchAsync() => ConfirmSwitchAsync is null || await ConfirmSwitchAsync();

    public static string DefaultPath => Path.Combine(FileSystem.AppDataDirectory, "workspace" + Workspace.FileExtension);

    public string FilePath => Current.FilePath;
    public string FileName => Path.GetFileName(Current.FilePath);

    public async Task InitializeAsync()
    {
        // `PostKid.App.exe path\to\file.postkid` (e.g. from a file association) wins over the remembered file.
        var fromArgs = Environment.GetCommandLineArgs().Skip(1)
            .FirstOrDefault(a => !a.StartsWith('-') && (a.EndsWith(Workspace.FileExtension, StringComparison.OrdinalIgnoreCase)
                                                        || a.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
                                                        || a.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)));
        var remembered = fromArgs ?? Preferences.Default.Get(PathKey, DefaultPath);
        try
        {
            await OpenCoreAsync(remembered).ConfigureAwait(false);
        }
        catch (Exception ex) when (!string.Equals(remembered, DefaultPath, StringComparison.OrdinalIgnoreCase))
        {
            StartupWarning = $"Could not open \"{remembered}\" ({ex.Message}). Opened the default workspace instead.";
            await OpenCoreAsync(DefaultPath).ConfigureAwait(false);
        }
        StartWatchingExternalChanges();
    }

    // ───────────── Changes made by the postkid CLI / MCP server ─────────────

    private static readonly TimeSpan ExternalPollInterval = TimeSpan.FromSeconds(2);
    private string? _externalStamp;
    private int _watching;

    /// <summary>
    /// Polls the stamp the <c>postkid</c> CLI bumps after it changes the workspace (one cheap SELECT) and raises
    /// <see cref="DataChanged"/> with "external" so the open screens reload.
    /// </summary>
    private void StartWatchingExternalChanges()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(ExternalPollInterval);
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                var ws = _current;
                if (ws is null)
                    continue;
                try
                {
                    var stamp = await ws.GetExternalChangeAsync().ConfigureAwait(false);
                    if (!ReferenceEquals(ws, _current) || stamp == _externalStamp)
                        continue;
                    _externalStamp = stamp;
                    // The CLI only ever changes the active environment among the settings.
                    var fresh = await ws.GetSettingsAsync().ConfigureAwait(false);
                    Settings.ActiveEnvironmentId = fresh.ActiveEnvironmentId;
                    DataChanged?.Invoke(this, "external");
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
                {
                    // Busy or temporarily unavailable (e.g. a sync client holds the file): try again next tick.
                }
            }
        });
    }

    public async Task OpenAsync(string path)
    {
        await OpenCoreAsync(path).ConfigureAwait(false);
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenCoreAsync(string path)
    {
        var ws = await Workspace.OpenAsync(path).ConfigureAwait(false);
        var settings = await ws.GetSettingsAsync().ConfigureAwait(false);
        _externalStamp = await ws.GetExternalChangeAsync().ConfigureAwait(false);
        _current?.Close();
        _current = ws;
        Settings = settings;
        Preferences.Default.Set(PathKey, ws.FilePath);
        AddRecent(ws.FilePath);
    }

    /// <summary>Copies the workspace to <paramref name="destination"/> and switches to it. Optionally deletes the original.</summary>
    public async Task MoveAsync(string destination, bool deleteOriginal)
    {
        var old = Current.FilePath;
        await Current.BackupToAsync(destination).ConfigureAwait(false);
        await OpenAsync(destination).ConfigureAwait(false);
        if (deleteOriginal)
        {
            try
            {
                File.Delete(old);
                RemoveRecent(old);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public Task SaveCopyAsync(string destination) => Current.BackupToAsync(destination);

    public async Task SaveSettingsAsync()
    {
        await Current.SaveSettingsAsync(Settings).ConfigureAwait(false);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ───────────── Recent files ─────────────

    public IReadOnlyList<string> RecentWorkspaces
    {
        get
        {
            try
            {
                var json = Preferences.Default.Get(RecentKey, "[]");
                return JsonSerializer.Deserialize(json, PostKid.Core.CoreJson.Default.ListString) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    private void AddRecent(string path)
    {
        var list = RecentWorkspaces.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Insert(0, path);
        SaveRecent(list.Take(MaxRecent).ToList());
    }

    public void RemoveRecent(string path) =>
        SaveRecent(RecentWorkspaces.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList());

    private static void SaveRecent(List<string> list) =>
        Preferences.Default.Set(RecentKey, JsonSerializer.Serialize(list, PostKid.Core.CoreJson.Default.ListString));
}
