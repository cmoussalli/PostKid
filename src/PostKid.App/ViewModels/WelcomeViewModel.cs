using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;

namespace PostKid.App.ViewModels;

/// <summary>
/// The welcome dialog: shown once on the first launch, and again from Help. It explains how to
/// register PostKid's MCP server (postkid.exe) with Claude Code, Claude Desktop and Codex.
/// </summary>
public sealed partial class WelcomeViewModel : ObservableObject
{
    private const string ShownKey = "welcome.shown";

    public const string ClaudeCodeKey = "ClaudeCode";
    public const string ClaudeDesktopKey = "ClaudeDesktop";
    public const string CodexKey = "Codex";

    private readonly WorkspaceService _workspace;
    private CancellationTokenSource? _copiedCts;

    public WelcomeViewModel(WorkspaceService workspace)
    {
        _workspace = workspace;
        (CliPath, CliFound) = FindCli();

        var installFolder = CliFound ? Path.GetDirectoryName(CliPath)! : AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        AskPrompt = $"Add all MCPs in {installFolder}";

        var quoted = Quote(CliPath);
        ClaudeCodeCommand = $"claude mcp add --scope user postkid -- {quoted} mcp";
        CodexCommand = $"codex mcp add postkid -- {quoted} mcp";

        // Written by hand (not serialized) to keep "args" on one line.
        var command = JsonSerializer.Serialize(CliPath, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        ClaudeDesktopJson = $$"""
            {
              "mcpServers": {
                "postkid": {
                  "command": {{command}},
                  "args": ["mcp"]
                }
              }
            }
            """;

        // TOML literal strings ('...') take backslashes as-is, so Windows paths need no escaping.
        var tomlPath = CliPath.Contains('\'') ? JsonSerializer.Serialize(CliPath) : $"'{CliPath}'";
        CodexToml = $"[mcp_servers.postkid]\ncommand = {tomlPath}\nargs = [\"mcp\"]";
    }

    /// <summary>Full path of postkid.exe when it was found, else the bare command name.</summary>
    public string CliPath { get; }

    /// <summary>False in development builds (or a broken install) where postkid.exe is not next to the app or on PATH.</summary>
    public bool CliFound { get; }
    public bool CliMissing => !CliFound;

    /// <summary>One-line request that lets the assistant register the server itself.</summary>
    public string AskPrompt { get; }

    public string ClaudeCodeCommand { get; }
    public string ClaudeDesktopJson { get; }
    public string CodexCommand { get; }
    public string CodexToml { get; }

    public string ClaudeDesktopConfigPath =>
        OperatingSystem.IsWindows()
            ? @"%APPDATA%\Claude\claude_desktop_config.json"
            : "~/Library/Application Support/Claude/claude_desktop_config.json";

    public string CodexConfigPath => OperatingSystem.IsWindows() ? @"%USERPROFILE%\.codex\config.toml" : "~/.codex/config.toml";

    public string WorkspaceHint =>
        $"The assistant works on the workspace this app last opened ({_workspace.FileName}). To pin one, add --workspace \"path\\to\\file.postkid\" after mcp.";

    public bool ShouldShowOnStartup => !Preferences.Default.Get(ShownKey, false);

    [ObservableProperty] public partial bool IsOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClaudeCode), nameof(IsClaudeDesktop), nameof(IsCodex))]
    public partial string Client { get; set; } = ClaudeCodeKey;

    public bool IsClaudeCode => Client == ClaudeCodeKey;
    public bool IsClaudeDesktop => Client == ClaudeDesktopKey;
    public bool IsCodex => Client == CodexKey;

    /// <summary>Which snippet was just copied (its copy button reads "Copied ✓" for a moment).</summary>
    [ObservableProperty] public partial string? CopiedKey { get; set; }

    public void Open(string? client = null)
    {
        if (client is not null)
            Client = client;
        OnPropertyChanged(nameof(WorkspaceHint));
        CopiedKey = null;
        IsOpen = true;
        Preferences.Default.Set(ShownKey, true);
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void SelectClient(string key) => Client = key;

    [RelayCommand]
    private async Task Copy(string key)
    {
        var text = key switch
        {
            "ClaudeCodeCommand" => ClaudeCodeCommand,
            "ClaudeDesktopJson" => ClaudeDesktopJson,
            "CodexCommand" => CodexCommand,
            "CodexToml" => CodexToml,
            "AskPrompt" => AskPrompt,
            _ => null,
        };
        if (text is null)
            return;

        await Clipboard.Default.SetTextAsync(text);
        _copiedCts?.Cancel();
        var cts = _copiedCts = new CancellationTokenSource();
        CopiedKey = key;
        try
        {
            await Task.Delay(1600, cts.Token);
            CopiedKey = null;
        }
        catch (TaskCanceledException)
        {
            // another copy replaced this one
        }
    }

    private static (string Path, bool Found) FindCli()
    {
        if (!OperatingSystem.IsWindows())
            return ("postkid", false);

        // The setup installs postkid.exe next to PostKid.App.exe.
        var local = Path.Combine(AppContext.BaseDirectory, "postkid.exe");
        if (File.Exists(local))
            return (local, true);

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "postkid.exe");
                if (File.Exists(candidate))
                    return (candidate, true);
            }
            catch (ArgumentException)
            {
                // malformed PATH entry
            }
        }
        return ("postkid", false);
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
