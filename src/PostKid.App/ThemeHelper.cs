using PostKid.Core.Models;

namespace PostKid.App;

public static class ThemeHelper
{
    public static void Apply(ThemePreference preference)
    {
        if (Application.Current is null)
            return;
        Application.Current.UserAppTheme = preference switch
        {
            ThemePreference.Light => AppTheme.Light,
            ThemePreference.Dark => AppTheme.Dark,
            _ => AppTheme.Unspecified,
        };
    }

    public static Color Resource(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color c ? c : Colors.Gray;

    public static Color MethodColor(string? method) => (method ?? "").ToUpperInvariant() switch
    {
        "GET" => Color.FromArgb("#1FA463"),
        "POST" => Color.FromArgb("#E09B12"),
        "PUT" => Color.FromArgb("#3B82F6"),
        "PATCH" => Color.FromArgb("#A855F7"),
        "DELETE" => Color.FromArgb("#EF4444"),
        "HEAD" => Color.FromArgb("#14B8A6"),
        "OPTIONS" => Color.FromArgb("#EC4899"),
        _ => Color.FromArgb("#8B8B96"),
    };
}
