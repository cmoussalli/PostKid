using System.Windows.Input;

namespace PostKid.App.Controls;

/// <summary>
/// Underlined tab header ("Params  Headers  Body  Auth"). Selected when <see cref="Key"/> equals
/// <see cref="SelectedKey"/>; tapping executes <see cref="Command"/> with <see cref="Key"/>.
/// </summary>
public sealed class SegmentButton : ContentView
{
    public static readonly BindableProperty TextProperty =
        BindableProperty.Create(nameof(Text), typeof(string), typeof(SegmentButton), "", propertyChanged: (b, _, _) => ((SegmentButton)b).Refresh());

    public static readonly BindableProperty KeyProperty =
        BindableProperty.Create(nameof(Key), typeof(string), typeof(SegmentButton), "", propertyChanged: (b, _, _) => ((SegmentButton)b).Refresh());

    public static readonly BindableProperty SelectedKeyProperty =
        BindableProperty.Create(nameof(SelectedKey), typeof(string), typeof(SegmentButton), "", propertyChanged: (b, _, _) => ((SegmentButton)b).Refresh());

    public static readonly BindableProperty BadgeProperty =
        BindableProperty.Create(nameof(Badge), typeof(string), typeof(SegmentButton), "", propertyChanged: (b, _, _) => ((SegmentButton)b).Refresh());

    public static readonly BindableProperty CommandProperty =
        BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(SegmentButton));

    private readonly Label _label = new() { FontSize = 13, VerticalTextAlignment = TextAlignment.Center };
    private readonly Label _badge = new() { FontSize = 11, VerticalTextAlignment = TextAlignment.Center };
    private readonly BoxView _underline = new() { HeightRequest = 2, VerticalOptions = LayoutOptions.End, CornerRadius = 1 };
    private bool _hover;

    public SegmentButton()
    {
        var row = new HorizontalStackLayout { Spacing = 5, Children = { _label, _badge }, VerticalOptions = LayoutOptions.Center };
        Content = new Grid
        {
            Padding = new Thickness(10, 0),
            HeightRequest = 34,
            Children = { row, _underline },
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Command?.CanExecute(Key) == true)
                Command.Execute(Key);
        };
        GestureRecognizers.Add(tap);

        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => { _hover = true; Refresh(); };
        pointer.PointerExited += (_, _) => { _hover = false; Refresh(); };
        GestureRecognizers.Add(pointer);

        if (Application.Current is not null)
            Application.Current.RequestedThemeChanged += (_, _) => Refresh();
        Refresh();
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Key { get => (string)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public string SelectedKey { get => (string)GetValue(SelectedKeyProperty); set => SetValue(SelectedKeyProperty, value); }
    public string Badge { get => (string)GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    private void Refresh()
    {
        var selected = !string.IsNullOrEmpty(Key) && Key == SelectedKey;
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;

        _label.Text = Text;
        _label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        _label.TextColor = selected || _hover
            ? ThemeHelper.Resource(dark ? "TextDark" : "TextLight")
            : ThemeHelper.Resource(dark ? "TextMutedDark" : "TextMutedLight");

        _badge.Text = Badge;
        _badge.IsVisible = !string.IsNullOrEmpty(Badge);
        _badge.TextColor = ThemeHelper.Resource(dark ? "AccentDark" : "Accent");

        _underline.Color = selected ? ThemeHelper.Resource(dark ? "AccentDark" : "Accent") : Colors.Transparent;
    }
}
