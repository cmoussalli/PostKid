using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Http;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.App.ViewModels;

public sealed partial class ResponseViewModel(DialogService dialogs) : ObservableObject
{
    /// <summary>Very large bodies make the text control sluggish; show a prefix and offer to save the rest.</summary>
    private const int MaxDisplayChars = 1_500_000;

    private ResponseResult? _result;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasResponse { get; set; }

    [ObservableProperty] public partial bool HasError { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial Color StatusColor { get; set; } = Colors.Gray;
    [ObservableProperty] public partial string TimeText { get; set; } = "";
    [ObservableProperty] public partial string SizeText { get; set; } = "";
    [ObservableProperty] public partial string BodyText { get; set; } = "";
    [ObservableProperty] public partial string ContentTypeLabel { get; set; } = "";
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string Section { get; set; } = "Body";
    [ObservableProperty] public partial string ResolvedRequestLine { get; set; } = "";
    [ObservableProperty] public partial bool CanPrettify { get; set; }

    /// <summary>Drives body colouring; Text means "colour it if it looks like JSON".</summary>
    [ObservableProperty] public partial RawLanguage BodyLanguage { get; set; } = RawLanguage.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrettyLabel))]
    public partial bool IsPretty { get; set; } = true;

    [ObservableProperty] public partial IReadOnlyList<KeyValueEntry> Headers { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<KeyValueEntry> RequestHeaders { get; set; } = [];
    [ObservableProperty] public partial string HeadersBadge { get; set; } = "";

    public bool IsEmpty => !HasResponse;
    public string PrettyLabel => IsPretty ? "Pretty" : "Raw";

    public void Clear()
    {
        _result = null;
        HasResponse = false;
        HasError = false;
        Error = null;
        BodyText = "";
        Headers = [];
        RequestHeaders = [];
        HeadersBadge = "";
        Notice = null;
    }

    public void Set(ResponseResult result)
    {
        _result = result;
        HasResponse = true;
        HasError = result.Error is not null;
        Error = result.Error;
        TimeText = BodyFormatter.FormatDuration(result.Elapsed);
        SizeText = BodyFormatter.FormatSize(result.SizeBytes);
        Headers = result.Headers;
        HeadersBadge = result.Headers.Count > 0 ? result.Headers.Count.ToString() : "";
        RequestHeaders = result.RequestHeaders;
        ResolvedRequestLine = $"{result.ResolvedMethod} {result.ResolvedUrl}";
        ContentTypeLabel = result.ContentType ?? "";
        CanPrettify = result.IsJson || result.IsXml;
        BodyLanguage = result.IsJson ? RawLanguage.Json
            : result.IsXml ? RawLanguage.Xml
            : result.IsHtml ? RawLanguage.Html
            : RawLanguage.Text;

        if (result.StatusCode is int code)
        {
            StatusText = string.IsNullOrEmpty(result.ReasonPhrase) ? code.ToString() : $"{code} {result.ReasonPhrase}";
            StatusColor = code switch
            {
                < 300 => Color.FromArgb("#16A34A"),
                < 400 => Color.FromArgb("#2563EB"),
                < 500 => Color.FromArgb("#D97706"),
                _ => Color.FromArgb("#DC2626"),
            };
        }
        else
        {
            StatusText = result.Cancelled ? "Cancelled" : "Error";
            StatusColor = result.Cancelled ? Colors.Gray : Color.FromArgb("#DC2626");
        }

        RenderBody();
    }

    partial void OnIsPrettyChanged(bool value) => RenderBody();

    private void RenderBody()
    {
        if (_result is null)
            return;

        var notices = new List<string>();
        if (_result.IsFromHistory)
            notices.Add("Response restored from history.");
        if (_result.Truncated)
            notices.Add("Stored body was truncated (see Settings → History).");

        string text;
        if (_result.Body.Length == 0)
        {
            text = "";
        }
        else if (!_result.LooksLikeText)
        {
            text = "";
            notices.Add($"Binary response ({ContentTypeLabel}, {SizeText}). Use “Save” to write it to a file.");
        }
        else
        {
            text = _result.GetText();
            if (IsPretty)
            {
                text = (_result.IsJson ? BodyFormatter.TryFormatJson(text)
                        : _result.IsXml ? BodyFormatter.TryFormatXml(text)
                        : null) ?? text;
            }
            if (text.Length > MaxDisplayChars)
            {
                text = text[..MaxDisplayChars];
                notices.Add("Large response: showing the first 1.5 million characters. Save it to see everything.");
            }
        }

        BodyText = text;
        Notice = notices.Count > 0 ? string.Join("  ", notices) : null;
    }

    [RelayCommand]
    private void SelectSection(string section) => Section = section;

    [RelayCommand]
    private void TogglePretty() => IsPretty = !IsPretty;

    [RelayCommand]
    private async Task CopyBody()
    {
        if (_result is null)
            return;
        await Clipboard.Default.SetTextAsync(_result.LooksLikeText ? BodyText : "");
    }

    [RelayCommand]
    private async Task SaveBody()
    {
        if (_result is null || _result.Body.Length == 0)
            return;
        var extension = _result.IsJson ? ".json" : _result.IsXml ? ".xml" : _result.IsHtml ? ".html" : _result.LooksLikeText ? ".txt" : ".bin";
        await dialogs.SaveBytesAsync("response" + extension, _result.Body);
    }
}
