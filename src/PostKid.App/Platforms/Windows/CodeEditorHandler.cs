using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PostKid.Core.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Clipboard = Windows.ApplicationModel.DataTransfer.Clipboard;
using FocusManager = Microsoft.UI.Xaml.Input.FocusManager;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;
using MenuFlyout = Microsoft.UI.Xaml.Controls.MenuFlyout;
using MenuFlyoutItem = Microsoft.UI.Xaml.Controls.MenuFlyoutItem;
using MenuFlyoutSeparator = Microsoft.UI.Xaml.Controls.MenuFlyoutSeparator;
using ScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility;
using ScrollViewer = Microsoft.UI.Xaml.Controls.ScrollViewer;
using SolidColorBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using TextWrapping = Microsoft.UI.Xaml.TextWrapping;
using Visibility = Microsoft.UI.Xaml.Visibility;
using WColor = Windows.UI.Color;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace PostKid.App.Controls;

/// <summary>
/// Windows: a <see cref="RichEditBox"/> used as a plain-text editor so runs can be coloured.
/// Text is exchanged with the view as plain text with \n line breaks.
/// <list type="bullet">
/// <item>Colouring a range costs tens of microseconds, so a pass over a large document is done in
/// short slices on the UI thread at low priority, starting where the user is looking (top of the
/// text when it is set, the caret after an edit). The UI stays responsive at any size.</item>
/// <item>Colour changes are formatting, which RichEdit would record as undo steps, so its undo is
/// off and a small text-snapshot undo/redo (Ctrl+Z, Ctrl+Y / Ctrl+Shift+Z) is kept here.</item>
/// <item>A RichEditBox with <c>IsReadOnly</c> ignores character colours, so the native box stays
/// editable: for a read-only view, editing keys, paste and cut are refused, and an edit that
/// still gets in (IME, drag and drop) is reverted.</item>
/// <item>The box re-applies its Foreground to the whole document on its first layout after being
/// hidden, so colouring waits until it has a size, and a remembered coloured character is checked
/// after layout / focus changes.</item>
/// </list>
/// </summary>
public sealed partial class CodeEditorHandler : ViewHandler<CodeEditor, RichEditBox>
{
    private static readonly TimeSpan SliceBudget = TimeSpan.FromMilliseconds(25);
    private const int TokensPerChunk = 64;
    private const int MaxUndoSteps = 200;

    public static readonly IPropertyMapper<CodeEditor, CodeEditorHandler> Mapper =
        new PropertyMapper<CodeEditor, CodeEditorHandler>(ViewMapper)
        {
            [nameof(IEditor.Text)] = (h, v) => h.SetPlatformText(v.Text ?? ""),
            [nameof(ITextStyle.TextColor)] = (h, _) => h.ApplyTextColor(),
            [nameof(ITextStyle.Font)] = (h, _) => h.ApplyFont(),
            [nameof(IPlaceholder.Placeholder)] = (h, v) => h.PlatformView.PlaceholderText = v.Placeholder ?? "",
            [nameof(IPlaceholder.PlaceholderColor)] = (h, _) => h.ApplyPlaceholderColor(),
            [nameof(CodeEditor.Language)] = (h, _) => h.Recolour(h.FirstVisiblePosition(), textIsFresh: false),
        };

    /// <summary>Whether GetText returns RichEdit's final paragraph mark; detected on first use.</summary>
    private static bool? s_finalEopReturned;

    private string _text = "";          // current content, \n line breaks
    private bool _syncQueued;

    // Colouring pass state.
    private int _passId;
    private List<JsonToken> _tokens = [];
    private int _docLength;
    private int _startToken;
    private int _doneTokens;
    private WColor _baseColor;
    private WColor[] _palette = [];
    private bool _recolourPending;      // waiting for the box to get a size
    private int _pendingFrom;
    private bool _pendingFresh;
    private (int Position, WColor Color)? _colourProbe;

    // Undo.
    private readonly List<string> _undo = [];
    private readonly List<string> _redo = [];
    private DateTime _lastEditAt;
    private int _lastEditDelta;

    public CodeEditorHandler() : base(Mapper, ViewCommandMapper) { }

    private bool ReadOnly => VirtualView?.IsReadOnly == true;

    protected override RichEditBox CreatePlatformView()
    {
        var box = new RichEditBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
            SelectionFlyout = null,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        box.Document.UndoLimit = 0;
        box.ContextFlyout = BuildContextMenu();
        return box;
    }

    protected override void ConnectHandler(RichEditBox platformView)
    {
        base.ConnectHandler(platformView);
        platformView.TextChanging += OnTextChanging;
        platformView.Paste += OnPaste;
        platformView.PreviewKeyDown += OnPreviewKeyDown;
        platformView.SizeChanged += OnLayoutOrFocusChanged;
        platformView.GotFocus += OnLayoutOrFocusChanged;
        platformView.LostFocus += OnLayoutOrFocusChanged;
    }

    protected override void DisconnectHandler(RichEditBox platformView)
    {
        platformView.TextChanging -= OnTextChanging;
        platformView.Paste -= OnPaste;
        platformView.PreviewKeyDown -= OnPreviewKeyDown;
        platformView.SizeChanged -= OnLayoutOrFocusChanged;
        platformView.GotFocus -= OnLayoutOrFocusChanged;
        platformView.LostFocus -= OnLayoutOrFocusChanged;
        _passId++; // stops a running pass
        base.DisconnectHandler(platformView);
    }

    // ───────────── text in / out ─────────────

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private string ReadRaw()
    {
        PlatformView.Document.GetText(TextGetOptions.None, out var raw);
        return raw;
    }

    /// <summary>Platform content as \n text, without RichEdit's trailing paragraph mark.</summary>
    private string ReadPlatformText()
    {
        var raw = ReadRaw();
        if (s_finalEopReturned == true && raw.EndsWith('\r'))
            raw = raw[..^1];
        return Normalize(raw);
    }

    /// <summary>Replaces the document; the new text starts out in the base colour.</summary>
    private void WriteRaw(string text)
    {
        var doc = PlatformView.Document;
        // New text takes the format at the insertion point: clear first and give the empty
        // document the base colour, so nothing inherits a token colour from the old content.
        doc.SetText(TextSetOptions.None, "");
        if (VirtualView is { } view)
            doc.GetRange(0, int.MaxValue).CharacterFormat.ForegroundColor = view.BaseTextColor().ToWindowsColor();
        var raw = text.Replace('\n', '\r');
        doc.SetText(TextSetOptions.None, raw);

        if (s_finalEopReturned is null)
        {
            var back = ReadRaw();
            s_finalEopReturned = back.Length == raw.Length + 1 && back.EndsWith('\r');
        }
    }

    /// <summary>Text set from the view (binding, tab switch, Beautify). Resets undo history.</summary>
    private void SetPlatformText(string text)
    {
        var normalized = Normalize(text);
        if (normalized == _text && s_finalEopReturned is not null)
            return;
        _text = normalized;
        _undo.Clear();
        _redo.Clear();
        WriteRaw(normalized);
        Recolour(0, textIsFresh: true);
    }

    private void OnTextChanging(RichEditBox sender, RichEditBoxTextChangingEventArgs args)
    {
        if (!args.IsContentChanging || _syncQueued)
            return;
        // Read the document once the edit has been fully applied.
        _syncQueued = true;
        sender.DispatcherQueue.TryEnqueue(SyncFromPlatform);
    }

    private void SyncFromPlatform()
    {
        _syncQueued = false;
        if (VirtualView is null || PlatformView is null)
            return;
        var text = ReadPlatformText();
        if (text == _text)
            return;

        var selection = PlatformView.Document.Selection;
        if (ReadOnly)
        {
            // An edit slipped past the key / paste filters: put the content back.
            var (start, end) = (selection.StartPosition, selection.EndPosition);
            WriteRaw(_text);
            selection.SetRange(Math.Min(start, _text.Length), Math.Min(end, _text.Length));
            Recolour(start, textIsFresh: true);
            return;
        }

        RecordUndo(_text, text);
        _text = text;
        ((ITextInput)VirtualView).Text = text;
        Recolour(selection.StartPosition, textIsFresh: false);
    }

    // ───────────── colouring ─────────────

    private void OnLayoutOrFocusChanged(object sender, RoutedEventArgs e) =>
        PlatformView?.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, VerifyColours);

    /// <summary>Runs a pass that was waiting for a size, or redoes one whose colours were wiped.</summary>
    private void VerifyColours()
    {
        if (PlatformView is not { } box)
            return;
        if (_recolourPending)
        {
            if (box.ActualWidth > 0)
                Recolour(_pendingFrom, _pendingFresh);
            return;
        }
        if (_colourProbe is { } probe
            && box.Document.GetRange(probe.Position, probe.Position + 1).CharacterFormat.ForegroundColor != probe.Color)
            Recolour(FirstVisiblePosition(), textIsFresh: false);
    }

    private int FirstVisiblePosition()
    {
        try
        {
            return PlatformView.Document.GetRangeFromPoint(new Windows.Foundation.Point(0, 0), PointOptions.ClientCoordinates).StartPosition;
        }
        catch (Exception)
        {
            return PlatformView.Document.Selection.StartPosition;
        }
    }

    /// <summary>
    /// Starts a colouring pass over the whole document, beginning near <paramref name="from"/>.
    /// <paramref name="textIsFresh"/>: the text was just written in the base colour, so text
    /// without tokens needs no work.
    /// </summary>
    private void Recolour(int from, bool textIsFresh)
    {
        if (PlatformView is not { } box || VirtualView is not { } view)
            return;
        var passId = ++_passId;

        if (box.ActualWidth == 0)
        {
            // Hidden or not laid out yet: colours set now would be wiped by the first layout.
            _recolourPending = true;
            _pendingFrom = from;
            _pendingFresh = textIsFresh; // the latest request describes the current text
            return;
        }
        _recolourPending = false;
        _pendingFresh = false;

        var raw = ReadRaw(); // token positions must match the document (\r line breaks)
        _docLength = raw.Length;
        _baseColor = view.BaseTextColor().ToWindowsColor();
        _palette = Enum.GetValues<JsonTokenKind>().Select(k => CodeEditor.TokenColor(k).ToWindowsColor()).ToArray();
        _tokens = view.ShouldHighlight(raw) ? JsonHighlighter.Tokenize(raw) : [];
        _colourProbe = null;

        if (_tokens.Count == 0)
        {
            if (!textIsFresh)
                box.Document.GetRange(0, int.MaxValue).CharacterFormat.ForegroundColor = _baseColor;
            return;
        }

        // Start a little before the first token at or after `from`, so the edited line is included.
        var first = _tokens.BinarySearch(new JsonToken(from, 0, default), Comparer<JsonToken>.Create((a, b) => a.Start.CompareTo(b.Start)));
        if (first < 0)
            first = ~first;
        _startToken = Math.Max(0, Math.Min(first, _tokens.Count - 1) - 16);
        _doneTokens = 0;
        RunSlice(passId);
    }

    /// <summary>Colours tokens for about <see cref="SliceBudget"/>, then yields to input and layout.</summary>
    private void RunSlice(int passId)
    {
        if (passId != _passId || PlatformView is not { } box)
            return;

        var doc = box.Document;
        var count = _tokens.Count;
        var range = doc.GetRange(0, 0);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        doc.BatchDisplayUpdates();
        try
        {
            while (_doneTokens < count && System.Diagnostics.Stopwatch.GetElapsedTime(started) < SliceBudget)
            {
                // A chunk of consecutive tokens i..j-1, not wrapping past the end.
                var i = (_startToken + _doneTokens) % count;
                var j = Math.Min(Math.Min(i + TokensPerChunk, count), i + (count - _doneTokens));

                // Base colour for the whole stretch first (gaps may hold stale token colours after an edit).
                var spanStart = i == 0 ? 0 : _tokens[i - 1].Start + _tokens[i - 1].Length;
                var spanEnd = j == count ? _docLength : _tokens[j - 1].Start + _tokens[j - 1].Length;
                range.SetRange(spanStart, spanEnd);
                range.CharacterFormat.ForegroundColor = _baseColor;

                for (var t = i; t < j; t++)
                {
                    var token = _tokens[t];
                    var color = _palette[(int)token.Kind];
                    range.SetRange(token.Start, token.Start + token.Length);
                    range.CharacterFormat.ForegroundColor = color;
                    if (_colourProbe is null && color != _baseColor)
                        _colourProbe = (token.Start, color);
                }
                _doneTokens += j - i;
            }
        }
        finally
        {
            doc.ApplyDisplayUpdates();
        }

        if (_doneTokens < count)
            box.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => RunSlice(passId));
    }

    private void ApplyTextColor()
    {
        var brush = new SolidColorBrush(VirtualView.BaseTextColor().ToWindowsColor());
        PlatformView.Foreground = brush;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" })
            PlatformView.Resources[key] = brush;
        Recolour(FirstVisiblePosition(), textIsFresh: false); // also runs on theme changes (TextColor is an AppThemeBinding)
    }

    private void ApplyPlaceholderColor()
    {
        if (VirtualView.PlaceholderColor is not { } color)
            return;
        var brush = new SolidColorBrush(color.ToWindowsColor());
        foreach (var key in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            PlatformView.Resources[key] = brush;
    }

    private void ApplyFont()
    {
        var family = VirtualView.FontFamily;
        if (!string.IsNullOrWhiteSpace(family))
            PlatformView.FontFamily = new FontFamily(PickInstalledFamily(family));
        if (VirtualView.FontSize > 0)
            PlatformView.FontSize = VirtualView.FontSize;
    }

    /// <summary>
    /// RichEdit takes one face name rather than a XAML fallback list ("Cascadia Mono, Consolas"),
    /// so use the first listed family that has a font file installed, else the last one.
    /// </summary>
    private static string PickInstalledFamily(string families)
    {
        var names = families.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (names.Length <= 1)
            return families.Trim();
        string[] dirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"),
        ];
        foreach (var name in names[..^1])
        {
            var pattern = name.Replace(" ", "") + "*.*";
            if (dirs.Any(d => Directory.Exists(d) && Directory.EnumerateFiles(d, pattern).Any()))
                return name;
        }
        return names[^1];
    }

    // ───────────── keyboard, paste, menu ─────────────

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        if (alt)
            return;

        if (ReadOnly)
        {
            OnReadOnlyKeyDown(e, ctrl, shift);
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Z when ctrl:
                if (shift) Redo(); else Undo();
                e.Handled = true;
                break;
            case VirtualKey.Y when ctrl && !shift:
                Redo();
                e.Handled = true;
                break;
            case VirtualKey.Enter when ctrl && !shift:
                VirtualView?.Submit();
                e.Handled = true;
                break;
            case VirtualKey.Enter when shift && !ctrl:
                // RichEdit would insert a vertical-tab line break; keep it a plain newline.
                PlatformView.Document.Selection.TypeText("\r");
                e.Handled = true;
                break;
            case VirtualKey.Tab when !ctrl && !shift:
                PlatformView.Document.Selection.TypeText("  ");
                e.Handled = true;
                break;
        }
    }

    /// <summary>Read-only: let selection, navigation, copy and app shortcuts through; swallow edits.</summary>
    private void OnReadOnlyKeyDown(KeyRoutedEventArgs e, bool ctrl, bool shift)
    {
        if (e.Key == VirtualKey.Tab && !ctrl)
        {
            // Move focus on like a read-only text box would, instead of inserting a tab.
            var root = PlatformView.XamlRoot?.Content;
            if (root is not null)
                FocusManager.TryMoveFocus(shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next,
                    new FindNextElementOptions { SearchRoot = root });
            e.Handled = true;
            return;
        }

        if (ctrl)
        {
            // Ctrl+C / A / Insert / arrows and app shortcuts (Ctrl+Enter, Ctrl+S, …) pass through.
            if (e.Key is VirtualKey.X or VirtualKey.V or VirtualKey.Z or VirtualKey.Y or VirtualKey.Back or VirtualKey.Delete)
                e.Handled = true;
            return;
        }

        var allowed = e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Escape or VirtualKey.Application
            || e.Key is >= VirtualKey.F1 and <= VirtualKey.F24;
        if (!allowed)
            e.Handled = true;
    }

    private async void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        // Always paste plain text: rich content would bring its own fonts and sizes.
        e.Handled = true;
        await PastePlainTextAsync();
    }

    private async Task PastePlainTextAsync()
    {
        if (ReadOnly || PlatformView is not { } box)
            return;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
                return;
            var text = await content.GetTextAsync();
            var selection = box.Document.Selection;
            selection.SetText(TextSetOptions.None, Normalize(text).Replace('\n', '\r'));
            selection.Collapse(false);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    private MenuFlyout BuildContextMenu()
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        var undo = Item("Undo", Undo);
        var redo = Item("Redo", Redo);
        var editSeparator = new MenuFlyoutSeparator();
        menu.Items.Add(editSeparator);
        var cut = Item("Cut", () => { if (!ReadOnly) PlatformView.Document.Selection.Cut(); });
        Item("Copy", () => PlatformView.Document.Selection.Copy());
        var paste = Item("Paste", () => _ = PastePlainTextAsync());
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Select all", () => PlatformView.Document.Selection.SetRange(0, int.MaxValue));

        menu.Opening += (_, _) =>
        {
            var editable = !ReadOnly;
            // A read-only view only offers Copy and Select all.
            foreach (var item in new MenuFlyoutItemBase[] { undo, redo, editSeparator, cut, paste })
                item.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            undo.IsEnabled = _undo.Count > 0;
            redo.IsEnabled = _redo.Count > 0;
        };
        return menu;
    }

    // ───────────── undo / redo ─────────────

    private void RecordUndo(string before, string after)
    {
        _redo.Clear();
        var now = DateTime.UtcNow;
        var delta = after.Length - before.Length;

        // Group a run of single-character typing (or deleting) into one step; start a new
        // step after a pause, at whitespace / punctuation, on paste, or when direction changes.
        var continuesRun = _undo.Count > 0
            && now - _lastEditAt < TimeSpan.FromSeconds(1)
            && Math.Abs(delta) == 1
            && Math.Sign(delta) == Math.Sign(_lastEditDelta)
            && !(delta == 1 && TypedBoundary(before, after));

        if (!continuesRun)
        {
            _undo.Add(before);
            if (_undo.Count > MaxUndoSteps)
                _undo.RemoveAt(0);
        }
        _lastEditAt = now;
        _lastEditDelta = delta;
    }

    private static bool TypedBoundary(string before, string after)
    {
        var i = CommonPrefix(before, after);
        return i < after.Length && !char.IsLetterOrDigit(after[i]);
    }

    private void Undo() => Restore(_undo, _redo);

    private void Redo() => Restore(_redo, _undo);

    private void Restore(List<string> from, List<string> to)
    {
        if (from.Count == 0 || PlatformView is null || VirtualView is null || ReadOnly)
            return;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(_text);

        var caret = ChangedEnd(_text, target);
        _text = target;
        WriteRaw(target);
        _lastEditAt = default;
        ((ITextInput)VirtualView).Text = target;
        PlatformView.Document.Selection.SetRange(caret, caret);
        Recolour(caret, textIsFresh: true);
    }

    /// <summary>Position just after the region where <paramref name="target"/> differs from <paramref name="current"/>.</summary>
    private static int ChangedEnd(string current, string target)
    {
        var prefix = CommonPrefix(current, target);
        var suffix = 0;
        while (suffix < current.Length - prefix && suffix < target.Length - prefix
               && current[current.Length - 1 - suffix] == target[target.Length - 1 - suffix])
            suffix++;
        return target.Length - suffix;
    }

    private static int CommonPrefix(string a, string b)
    {
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
            i++;
        return i;
    }
}
