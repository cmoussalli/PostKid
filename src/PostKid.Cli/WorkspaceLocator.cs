using System.Text.Json;
using PostKid.Core.Storage;

namespace PostKid.Cli;

/// <summary>
/// Finds the workspace file the CLI should use, in this order:
/// <c>--workspace</c>, the <c>POSTKID_WORKSPACE</c> environment variable, the file the desktop app
/// last opened (read from its preferences), then the app's default workspace.
/// </summary>
internal static class WorkspaceLocator
{
    public const string EnvironmentVariable = "POSTKID_WORKSPACE";

    // Unpackaged MAUI on Windows: %LOCALAPPDATA%\<Company>\<ApplicationId>\{Data,Settings}.
    private static string AppRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PostKid", "dev.postkid.app");

    public static string DefaultWorkspacePath => Path.Combine(AppRoot, "Data", "workspace" + Workspace.FileExtension);

    private static string PreferencesPath => Path.Combine(AppRoot, "Settings", "preferences.dat");

    public static (string Path, string Origin) Resolve(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return (Path.GetFullPath(Environment.ExpandEnvironmentVariables(explicitPath.Trim('"'))), "--workspace");

        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return (Path.GetFullPath(Environment.ExpandEnvironmentVariables(fromEnv.Trim('"'))), EnvironmentVariable);

        if (!OperatingSystem.IsWindows())
            throw new CliException($"Pass --workspace <file> or set {EnvironmentVariable} (the app's preferences can only be read on Windows).");

        if (ReadAppWorkspacePath() is { } fromApp && File.Exists(fromApp))
            return (fromApp, "the desktop app's last opened workspace");

        return (DefaultWorkspacePath, "the default workspace");
    }

    /// <summary>The "workspace.path" preference written by the desktop app (MAUI stores it as JSON).</summary>
    private static string? ReadAppWorkspacePath()
    {
        try
        {
            if (!File.Exists(PreferencesPath))
                return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(PreferencesPath));
            foreach (var container in doc.RootElement.EnumerateObject())
            {
                if (container.Value.ValueKind == JsonValueKind.Object
                    && container.Value.TryGetProperty("workspace.path", out var p)
                    && p.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(p.GetString()))
                    return p.GetString();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}

/// <summary>A user-facing error: printed without a stack trace by the CLI, returned as the tool error text over MCP.</summary>
internal sealed class CliException(string message) : ModelContextProtocol.McpException(message);
