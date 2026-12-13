using System.Windows.Input;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.App.Controls;

/// <summary>
/// Plain-text editor that colours JSON as you type (keys, strings, numbers, literals, punctuation,
/// <c>{{variables}}</c> and comments). Colouring is applied when <see cref="Language"/> is JSON, or
/// when it is Text / JavaScript and the content looks like JSON. Native work lives in the
/// platform <c>CodeEditorHandler</c> (RichEditBox on Windows, the text view's storage on Mac).
/// </summary>
public sealed class CodeEditor : Editor
{
    /// <summary>Larger documents are left uncoloured (the response view shows at most 1.5 million characters).</summary>
    internal const int MaxHighlightLength = 1_500_000;

    public static readonly BindableProperty LanguageProperty =
        BindableProperty.Create(nameof(Language), typeof(RawLanguage), typeof(CodeEditor), RawLanguage.Text,
            propertyChanged: (b, _, _) => ((CodeEditor)b).Handler?.UpdateValue(nameof(Language)));

    /// <summary>Run on Ctrl + Enter while the editor has focus (Windows; the editor would otherwise keep the key).</summary>
    public static readonly BindableProperty SubmitCommandProperty =
        BindableProperty.Create(nameof(SubmitCommand), typeof(ICommand), typeof(CodeEditor));

    public RawLanguage Language
    {
        get => (RawLanguage)GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    public ICommand? SubmitCommand
    {
        get => (ICommand?)GetValue(SubmitCommandProperty);
        set => SetValue(SubmitCommandProperty, value);
    }

    internal bool ShouldHighlight(string text) =>
        text.Length <= MaxHighlightLength && Language switch
        {
            RawLanguage.Json => true,
            RawLanguage.Xml or RawLanguage.Html => false,
            _ => JsonHighlighter.LooksLikeJson(text),
        };

    internal void Submit()
    {
        if (SubmitCommand is { } command && command.CanExecute(null))
            command.Execute(null);
    }

    /// <summary>Colour for a token kind in the current theme (SyntaxKeyLight / SyntaxKeyDark … in Colors.xaml).</summary>
    internal static Color TokenColor(JsonTokenKind kind)
    {
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        return ThemeHelper.Resource($"Syntax{kind}{(dark ? "Dark" : "Light")}");
    }

    internal Color BaseTextColor() =>
        TextColor ?? ThemeHelper.Resource(Application.Current?.RequestedTheme == AppTheme.Dark ? "TextDark" : "TextLight");
}
