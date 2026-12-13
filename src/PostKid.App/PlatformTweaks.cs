using Microsoft.Maui.Handlers;

namespace PostKid.App;

/// <summary>Small native adjustments that XAML styles cannot express.</summary>
internal static class PlatformTweaks
{
    private static bool _applied;

    public static void Apply()
    {
        if (_applied)
            return;
        _applied = true;

#if WINDOWS
        // Let combo boxes fill their (self-drawn) container instead of sizing to content.
        PickerHandler.Mapper.AppendToMapping("PostKidStretch", (handler, _) =>
            handler.PlatformView.HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch);

        // Keep long JSON lines readable in the body editors: no forced wrapping, horizontal scroll instead.
        EditorHandler.Mapper.AppendToMapping("PostKidNoWrap", (handler, _) =>
        {
            handler.PlatformView.TextWrapping = Microsoft.UI.Xaml.TextWrapping.NoWrap;
            Microsoft.UI.Xaml.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(handler.PlatformView, Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto);
        });
#endif
    }
}
