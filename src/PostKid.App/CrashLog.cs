namespace PostKid.App;

/// <summary>Appends unexpected exceptions to crash.log in the app data folder (never inside the workspace).</summary>
public static class CrashLog
{
    public static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "crash.log");

    public static void Write(Exception? ex)
    {
        if (ex is null)
            return;
        try
        {
            File.AppendAllText(FilePath, $"[{DateTimeOffset.Now:O}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }
}
