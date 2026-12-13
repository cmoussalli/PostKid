using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Http;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.App.ViewModels;

public interface IRequestTabHost
{
    Task SaveTabAsync(RequestTabViewModel tab);
    void ActivateTab(RequestTabViewModel tab);
    Task CloseTabAsync(RequestTabViewModel tab);
    void ShowStatus(string message);
}

/// <summary>One open request: the editable request plus its last response.</summary>
public sealed partial class RequestTabViewModel : ObservableObject
{
    private readonly RequestRunner _runner;
    private readonly IRequestTabHost _host;
    private CancellationTokenSource? _cts;
    private bool _loading;
    private bool _syncingUrl;

    public RequestTabViewModel(RequestRunner runner, IRequestTabHost host, DialogService dialogs)
    {
        _runner = runner;
        _host = host;
        Response = new ResponseViewModel(dialogs);
        SelectedRawLanguage = RawLanguages[0];

        Params.Changed += (_, _) => OnParamsEdited();
        Headers.Changed += (_, _) => { MarkDirty(); OnPropertyChanged(nameof(HeadersBadge)); };
        UrlEncoded.Changed += (_, _) => MarkDirty();
        FormData.Changed += (_, _) => MarkDirty();
        Auth.Changed += (_, _) => MarkDirty();
        IsDirty = false;
    }

    public IReadOnlyList<string> Methods => RequestDefinition.StandardMethods;

    public IReadOnlyList<Option<RawLanguage>> RawLanguages { get; } =
    [
        new(RawLanguage.Json, "JSON"),
        new(RawLanguage.Text, "Text"),
        new(RawLanguage.Xml, "XML"),
        new(RawLanguage.Html, "HTML"),
        new(RawLanguage.JavaScript, "JavaScript"),
    ];

    public KeyValueListViewModel Params { get; } = new(keyPlaceholder: "Parameter");
    public KeyValueListViewModel Headers { get; } = new(keyPlaceholder: "Header");
    public KeyValueListViewModel UrlEncoded { get; } = new();
    public KeyValueListViewModel FormData { get; } = new(allowFiles: true);
    public AuthEditorViewModel Auth { get; } = new(allowInherit: true);
    public ResponseViewModel Response { get; }

    /// <summary>Saved item id; null for a scratch request.</summary>
    public string? ItemId { get; set; }
    public string? CollectionId { get; set; }
    public string? HistoryId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Name { get; set; } = "Untitled request";

    [ObservableProperty]
    public partial string Method { get; set; } = "GET";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Url { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsSending { get; set; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsHovered { get; set; }

    [ObservableProperty] public partial string EditorSection { get; set; } = "Params";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRawBody), nameof(IsUrlEncodedBody), nameof(IsFormDataBody), nameof(IsBinaryBody), nameof(IsNoBody), nameof(BodyBadge))]
    public partial string BodyModeKey { get; set; } = nameof(BodyMode.None);

    [ObservableProperty] public partial Option<RawLanguage> SelectedRawLanguage { get; set; } = null!;
    [ObservableProperty] public partial string RawBody { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BinaryFileLabel))]
    public partial string? BinaryFilePath { get; set; }

    [ObservableProperty] public partial string? Description { get; set; }

    public bool IsIdle => !IsSending;
    public bool IsSaved => ItemId is not null;
    public string Title => Name;
    public bool IsRawBody => BodyModeKey == nameof(BodyMode.Raw);
    public bool IsUrlEncodedBody => BodyModeKey == nameof(BodyMode.UrlEncoded);
    public bool IsFormDataBody => BodyModeKey == nameof(BodyMode.FormData);
    public bool IsBinaryBody => BodyModeKey == nameof(BodyMode.Binary);
    public bool IsNoBody => BodyModeKey == nameof(BodyMode.None);
    public string BinaryFileLabel => string.IsNullOrEmpty(BinaryFilePath) ? "No file selected" : BinaryFilePath;
    public string HeadersBadge => Headers.CountBadge;
    public string BodyBadge => IsNoBody ? "" : "•";

    // ───────────── Load / snapshot ─────────────

    public void Load(RequestDefinition definition, string name)
    {
        _loading = true;
        try
        {
            Name = name;
            Method = string.IsNullOrWhiteSpace(definition.Method) ? "GET" : definition.Method.ToUpperInvariant();
            _syncingUrl = true;
            Url = definition.Url;
            Params.Load(definition.QueryParams.Count > 0
                ? definition.QueryParams
                : UrlHelper.ParseQuery(UrlHelper.Split(definition.Url).Query));
            _syncingUrl = false;
            Headers.Load(definition.Headers);
            BodyModeKey = definition.Body.Mode.ToString();
            SelectedRawLanguage = RawLanguages.First(l => l.Value == definition.Body.RawLanguage);
            RawBody = definition.Body.Raw;
            UrlEncoded.Load(definition.Body.UrlEncoded);
            FormData.Load(definition.Body.FormData);
            BinaryFilePath = definition.Body.BinaryFilePath;
            Auth.Load(definition.Auth);
            Description = definition.Description;
            if (definition.Body.Mode != BodyMode.None && definition.QueryParams.Count == 0)
                EditorSection = "Body";
        }
        finally
        {
            _syncingUrl = false;
            _loading = false;
        }
        IsDirty = false;
        OnPropertyChanged(nameof(HeadersBadge));
    }

    public RequestDefinition ToDefinition() => new()
    {
        Method = Method,
        Url = Url.Trim(),
        QueryParams = Params.ToEntries(),
        Headers = Headers.ToEntries(),
        Body = new RequestBody
        {
            Mode = Enum.TryParse<BodyMode>(BodyModeKey, out var mode) ? mode : BodyMode.None,
            RawLanguage = SelectedRawLanguage?.Value ?? RawLanguage.Json,
            Raw = RawBody,
            UrlEncoded = UrlEncoded.ToEntries(),
            FormData = FormData.ToEntries(),
            BinaryFilePath = BinaryFilePath,
        },
        Auth = Auth.ToConfig(),
        Description = Description,
    };

    public void MarkSaved(string itemId, string collectionId)
    {
        ItemId = itemId;
        CollectionId = collectionId;
        IsDirty = false;
        OnPropertyChanged(nameof(IsSaved));
    }

    public void SetNameSilently(string name)
    {
        var dirty = IsDirty;
        Name = name;
        IsDirty = dirty;
    }

    public void Detach()
    {
        ItemId = null;
        IsDirty = true;
        OnPropertyChanged(nameof(IsSaved));
    }

    private void MarkDirty()
    {
        if (!_loading)
            IsDirty = true;
    }

    // ───────────── URL <-> params sync ─────────────

    partial void OnUrlChanged(string value)
    {
        MarkDirty();
        if (_syncingUrl || _loading)
            return;
        _syncingUrl = true;
        try { Params.Sync(UrlHelper.MergeFromUrl(value, Params.ToEntries())); }
        finally { _syncingUrl = false; }
    }

    private void OnParamsEdited()
    {
        MarkDirty();
        if (_syncingUrl)
            return;
        _syncingUrl = true;
        try { Url = UrlHelper.WithQuery(Url, Params.ToEntries()); }
        finally { _syncingUrl = false; }
    }

    partial void OnMethodChanged(string value) => MarkDirty();
    partial void OnNameChanged(string value) => MarkDirty();
    partial void OnRawBodyChanged(string value) => MarkDirty();
    partial void OnBinaryFilePathChanged(string? value) => MarkDirty();
    partial void OnSelectedRawLanguageChanged(Option<RawLanguage> value) => MarkDirty();

    partial void OnBodyModeKeyChanged(string value) => MarkDirty();

    // ───────────── Commands ─────────────

    [RelayCommand]
    private void Activate() => _host.ActivateTab(this);

    [RelayCommand]
    private Task Close() => _host.CloseTabAsync(this);

    [RelayCommand]
    private void SetHover(string? value) => IsHovered = value == "True";

    [RelayCommand]
    private void SelectEditorSection(string section) => EditorSection = section;

    [RelayCommand]
    private void SelectBodyMode(string mode) => BodyModeKey = mode;

    [RelayCommand]
    private async Task Send()
    {
        if (IsSending)
        {
            Cancel();
            return;
        }

        _cts = new CancellationTokenSource();
        IsSending = true;
        try
        {
            var result = await _runner.RunAsync(ToDefinition(), CollectionId, ItemId, _cts.Token);
            Response.Set(result);
            Response.Section = "Body";
        }
        catch (Exception ex)
        {
            Response.Set(new ResponseResult { Error = ex.Message });
        }
        finally
        {
            IsSending = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private Task Save() => _host.SaveTabAsync(this);

    [RelayCommand]
    private void Beautify()
    {
        var formatted = SelectedRawLanguage?.Value switch
        {
            RawLanguage.Json => BodyFormatter.TryFormatJson(RawBody),
            RawLanguage.Xml or RawLanguage.Html => BodyFormatter.TryFormatXml(RawBody),
            _ => null,
        };
        if (formatted is null)
            _host.ShowStatus("Body could not be formatted – check the syntax.");
        else
            RawBody = formatted;
    }

    [RelayCommand]
    private async Task CopyAsCurl()
    {
        try
        {
            var curl = await _runner.ToCurlAsync(ToDefinition(), CollectionId);
            await Clipboard.Default.SetTextAsync(curl);
            _host.ShowStatus("cURL command copied to the clipboard.");
        }
        catch (RequestBuildException ex)
        {
            _host.ShowStatus(ex.Message);
        }
    }

    [RelayCommand]
    private async Task PickBinaryFile()
    {
        var result = await FilePicker.Default.PickAsync();
        if (result is not null)
            BinaryFilePath = result.FullPath;
    }
}
