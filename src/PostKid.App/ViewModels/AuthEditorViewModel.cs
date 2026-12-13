using CommunityToolkit.Mvvm.ComponentModel;
using PostKid.Core.Models;

namespace PostKid.App.ViewModels;

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class AuthEditorViewModel : ObservableObject
{
    private bool _loading;

    public AuthEditorViewModel(bool allowInherit)
    {
        var options = new List<Option<AuthType>>();
        if (allowInherit)
            options.Add(new(AuthType.Inherit, "Inherit from collection"));
        options.Add(new(AuthType.None, "No auth"));
        options.Add(new(AuthType.Bearer, "Bearer token"));
        options.Add(new(AuthType.Basic, "Basic auth"));
        options.Add(new(AuthType.ApiKey, "API key"));
        TypeOptions = options;
        SelectedType = options[0];
        SelectedLocation = LocationOptions[0];
    }

    public IReadOnlyList<Option<AuthType>> TypeOptions { get; }

    public IReadOnlyList<Option<ApiKeyLocation>> LocationOptions { get; } =
        [new(ApiKeyLocation.Header, "Header"), new(ApiKeyLocation.Query, "Query params")];

    public event EventHandler? Changed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBearer), nameof(IsBasic), nameof(IsApiKey), nameof(IsInherit), nameof(IsNone), nameof(Summary))]
    public partial Option<AuthType> SelectedType { get; set; }

    [ObservableProperty] public partial string BearerToken { get; set; } = "";
    [ObservableProperty] public partial string Username { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string ApiKeyName { get; set; } = "X-API-Key";
    [ObservableProperty] public partial string ApiKeyValue { get; set; } = "";
    [ObservableProperty] public partial Option<ApiKeyLocation> SelectedLocation { get; set; }

    public AuthType Type => SelectedType?.Value ?? AuthType.None;
    public bool IsBearer => Type == AuthType.Bearer;
    public bool IsBasic => Type == AuthType.Basic;
    public bool IsApiKey => Type == AuthType.ApiKey;
    public bool IsInherit => Type == AuthType.Inherit;
    public bool IsNone => Type == AuthType.None;

    public string Summary => Type switch
    {
        AuthType.Inherit => "This request uses the authorization configured on its collection.",
        AuthType.None => "This request does not use any authorization.",
        _ => "",
    };

    public void Load(AuthConfig config)
    {
        _loading = true;
        try
        {
            SelectedType = TypeOptions.FirstOrDefault(o => o.Value == config.Type) ?? TypeOptions[0];
            BearerToken = config.BearerToken;
            Username = config.Username;
            Password = config.Password;
            ApiKeyName = config.ApiKeyName;
            ApiKeyValue = config.ApiKeyValue;
            SelectedLocation = LocationOptions.First(o => o.Value == config.ApiKeyLocation);
        }
        finally
        {
            _loading = false;
        }
    }

    public AuthConfig ToConfig() => new()
    {
        Type = Type,
        BearerToken = BearerToken,
        Username = Username,
        Password = Password,
        ApiKeyName = ApiKeyName,
        ApiKeyValue = ApiKeyValue,
        ApiKeyLocation = SelectedLocation?.Value ?? ApiKeyLocation.Header,
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is not (nameof(IsBearer) or nameof(IsBasic) or nameof(IsApiKey) or nameof(IsInherit) or nameof(IsNone) or nameof(Summary)))
            Changed?.Invoke(this, EventArgs.Empty);
    }
}
