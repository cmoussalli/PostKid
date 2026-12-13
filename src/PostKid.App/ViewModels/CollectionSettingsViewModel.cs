using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Models;

namespace PostKid.App.ViewModels;

public sealed partial class CollectionSettingsViewModel(WorkspaceService workspace, NavigationService navigation) : ObservableObject
{
    private Collection? _collection;

    public KeyValueListViewModel Variables { get; } = new(keyPlaceholder: "Variable");
    public AuthEditorViewModel Auth { get; } = new(allowInherit: false);

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string Section { get; set; } = "Overview";
    [ObservableProperty] public partial bool HasSource { get; set; }
    [ObservableProperty] public partial string SourceUrl { get; set; } = "";
    [ObservableProperty] public partial string SourceInfo { get; set; } = "";

    public async Task LoadAsync(string collectionId)
    {
        _collection = await workspace.Current.GetCollectionAsync(collectionId);
        if (_collection is null) return;
        Name = _collection.Name;
        Description = _collection.Description ?? "";
        if (_collection.Source is { } source)
        {
            HasSource = true;
            SourceUrl = source.Url;
            var parts = new List<string> { "OpenAPI" };
            if (!string.IsNullOrEmpty(source.SpecVersion))
                parts.Add("version " + source.SpecVersion);
            if (source.LastSyncedAt is { } synced)
                parts.Add("last updated " + synced.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture));
            SourceInfo = string.Join(" · ", parts);
        }
        Variables.Load(_collection.Variables);
        Auth.Load(_collection.Auth);
    }

    [RelayCommand]
    private void SelectSection(string section) => Section = section;

    [RelayCommand]
    private async Task Save()
    {
        if (_collection is null) return;
        _collection.Name = string.IsNullOrWhiteSpace(Name) ? _collection.Name : Name.Trim();
        _collection.Description = string.IsNullOrWhiteSpace(Description) ? null : Description;
        _collection.Variables = Variables.ToEntries();
        _collection.Auth = Auth.ToConfig();
        if (_collection.Source is { } source && !string.IsNullOrWhiteSpace(SourceUrl))
            source.Url = RequestRunner.NormalizeLocation(SourceUrl);
        await workspace.Current.SaveCollectionAsync(_collection);
        workspace.NotifyDataChanged("collections");
        await navigation.PopAsync();
    }

    [RelayCommand]
    private Task Cancel() => navigation.PopAsync();
}
