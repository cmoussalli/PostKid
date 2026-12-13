using Foundation;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using PostKid.Core.Text;
using UIKit;

namespace PostKid.App.Controls;

/// <summary>
/// Mac: the stock editor (a UITextView) with colours applied as attributes on its text storage.
/// Attribute changes don't touch the text, the selection or the undo stack.
/// </summary>
public sealed class CodeEditorHandler : EditorHandler
{
    public static readonly PropertyMapper<CodeEditor, CodeEditorHandler> CodeMapper = CreateMapper();

    public CodeEditorHandler() : base(CodeMapper) { }

    private static PropertyMapper<CodeEditor, CodeEditorHandler> CreateMapper()
    {
        var mapper = new PropertyMapper<CodeEditor, CodeEditorHandler>(Mapper);
        // Re-colour after anything that rewrites the text or its base attributes.
        foreach (var key in new[] { nameof(IEditor.Text), nameof(ITextStyle.TextColor), nameof(ITextStyle.Font), nameof(ITextStyle.CharacterSpacing) })
            mapper.AppendToMapping(key, (h, _) => h.Highlight());
        mapper.Add(nameof(CodeEditor.Language), (h, _) => h.Highlight());
        return mapper;
    }

    private void Highlight()
    {
        if (VirtualView is not CodeEditor view || PlatformView is not { } textView)
            return;
        if (textView.MarkedTextRange is not null)
            return; // an IME composition is in progress; colour once it is committed

        var storage = textView.TextStorage;
        var text = storage.Value ?? "";
        storage.BeginEditing();
        try
        {
            storage.AddAttribute(UIStringAttributeKey.ForegroundColor, view.BaseTextColor().ToPlatform(), new NSRange(0, storage.Length));
            if (view.ShouldHighlight(text))
            {
                var palette = Enum.GetValues<JsonTokenKind>().ToDictionary(k => k, k => CodeEditor.TokenColor(k).ToPlatform());
                foreach (var token in JsonHighlighter.Tokenize(text))
                    storage.AddAttribute(UIStringAttributeKey.ForegroundColor, palette[token.Kind], new NSRange(token.Start, token.Length));
            }
        }
        finally
        {
            storage.EndEditing();
        }
    }
}
