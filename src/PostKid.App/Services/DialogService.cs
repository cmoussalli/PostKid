using System.Text;
using CommunityToolkit.Maui.Storage;
using PostKid.Core.Storage;

namespace PostKid.App.Services;

/// <summary>Thin wrapper over page dialogs and file pickers so view models stay testable and tidy.</summary>
public sealed class DialogService(IFileSaver fileSaver)
{
    private static Page CurrentPage
    {
        get
        {
            var root = Application.Current?.Windows.FirstOrDefault()?.Page
                ?? throw new InvalidOperationException("No window is open.");
            return root.Navigation.ModalStack.LastOrDefault() ?? root;
        }
    }

    public Task AlertAsync(string title, string message) =>
        MainThread.InvokeOnMainThreadAsync(() => CurrentPage.DisplayAlertAsync(title, message, "OK"));

    public Task<bool> ConfirmAsync(string title, string message, string accept = "Yes", string cancel = "Cancel") =>
        MainThread.InvokeOnMainThreadAsync(() => CurrentPage.DisplayAlertAsync(title, message, accept, cancel));

    public Task<string?> PromptAsync(string title, string message, string initial = "", string accept = "OK", string placeholder = "", int maxLength = 200) =>
        MainThread.InvokeOnMainThreadAsync(() =>
            CurrentPage.DisplayPromptAsync(title, message, accept, "Cancel", placeholder, maxLength: maxLength, initialValue: initial));

    /// <summary>Returns the chosen option or null.</summary>
    public async Task<string?> ChooseAsync(string title, params string[] options)
    {
        var choice = await MainThread.InvokeOnMainThreadAsync(() => CurrentPage.DisplayActionSheetAsync(title, "Cancel", null, options));
        return choice is null || choice == "Cancel" ? null : choice;
    }

    // ───────────── Files ─────────────

    private static readonly FilePickerFileType WorkspaceFileTypes = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.WinUI] = [Workspace.FileExtension, ".db", ".sqlite", ".sqlite3"],
        [DevicePlatform.MacCatalyst] = ["public.database", "public.data"],
    });

    private static readonly FilePickerFileType JsonFileTypes = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.WinUI] = [".json", ".postman_collection", ".postman_environment"],
        [DevicePlatform.MacCatalyst] = ["public.json", "public.data"],
    });

    public async Task<string?> PickWorkspaceFileAsync()
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Open a PostKid workspace", FileTypes = WorkspaceFileTypes });
        return result?.FullPath;
    }

    public async Task<string?> PickJsonFileAsync(string title)
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title, FileTypes = JsonFileTypes });
        return result?.FullPath;
    }

    public async Task<string?> PickAnyFileAsync(string title)
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title });
        return result?.FullPath;
    }

    /// <summary>Asks where to place a workspace file. Returns the chosen path or null.</summary>
    public async Task<string?> PickWorkspaceSaveLocationAsync(string suggestedName)
    {
        // An empty file is a valid (empty) SQLite database, so the saver can create it for us.
        using var empty = new MemoryStream();
        var result = await fileSaver.SaveAsync(suggestedName, empty, CancellationToken.None);
        return result.IsSuccessful ? result.FilePath : null;
    }

    public async Task<string?> SaveTextFileAsync(string suggestedName, string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var result = await fileSaver.SaveAsync(suggestedName, stream, CancellationToken.None);
        return result.IsSuccessful ? result.FilePath : null;
    }

    public async Task<string?> SaveBytesAsync(string suggestedName, byte[] content)
    {
        using var stream = new MemoryStream(content);
        var result = await fileSaver.SaveAsync(suggestedName, stream, CancellationToken.None);
        return result.IsSuccessful ? result.FilePath : null;
    }

    public static void RevealInFileManager(string path)
    {
#if WINDOWS
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
#elif MACCATALYST
        _ = Launcher.Default.OpenAsync(new OpenFileRequest("Workspace", new ReadOnlyFile(Path.GetDirectoryName(path)!)));
#endif
    }
}
