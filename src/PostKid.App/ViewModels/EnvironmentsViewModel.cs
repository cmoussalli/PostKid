using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.Core.Interop;
using PostKid.Core.Models;

namespace PostKid.App.ViewModels;

public sealed partial class EnvironmentListItem(EnvironmentModel model, Func<EnvironmentListItem, Task> onSelect) : ObservableObject
{
    [RelayCommand] private Task Select() => onSelect(this);

    public EnvironmentModel Model { get; } = model;
    public bool IsGlobal => Model.IsGlobal;
    public string Subtitle => IsGlobal ? "Available in every request" : $"{Model.Variables.Count(v => !v.IsEmpty)} variables";

    [ObservableProperty] public partial string Name { get; set; } = model.Name;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }

    public void Refresh() => OnPropertyChanged(nameof(Subtitle));
}

public sealed partial class EnvironmentsViewModel(WorkspaceService workspace, DialogService dialogs, NavigationService navigation) : ObservableObject
{
    private bool _loading;

    public ObservableCollection<EnvironmentListItem> Items { get; } = [];
    public KeyValueListViewModel Variables { get; } = new(keyPlaceholder: "Variable", valuePlaceholder: "Value");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanEditName))]
    public partial EnvironmentListItem? Selected { get; set; }

    [ObservableProperty] public partial string EditName { get; set; } = "";
    [ObservableProperty] public partial bool IsDirty { get; set; }

    public bool HasSelection => Selected is not null;
    public bool CanEditName => Selected is { IsGlobal: false };

    public async Task LoadAsync(string? selectId)
    {
        Variables.Changed -= OnVariablesChanged;
        Variables.Changed += OnVariablesChanged;

        var envs = await workspace.Current.GetEnvironmentsAsync();
        Items.Clear();
        foreach (var env in envs)
            Items.Add(new EnvironmentListItem(env, SelectItem) { IsActive = env.Id == workspace.Settings.ActiveEnvironmentId });
        Select(Items.FirstOrDefault(i => i.Model.Id == selectId) ?? Items.FirstOrDefault(i => !i.IsGlobal) ?? Items.FirstOrDefault());
    }

    private void OnVariablesChanged(object? sender, EventArgs e)
    {
        if (!_loading) IsDirty = true;
    }

    partial void OnEditNameChanged(string value)
    {
        if (!_loading) IsDirty = true;
    }

    private async Task SelectItem(EnvironmentListItem item)
    {
        if (item == Selected) return;
        await SaveIfDirtyAsync();
        Select(item);
    }

    private void Select(EnvironmentListItem? item)
    {
        _loading = true;
        try
        {
            if (Selected is not null) Selected.IsSelected = false;
            Selected = item;
            if (item is not null)
            {
                item.IsSelected = true;
                EditName = item.Model.Name;
                Variables.Load(item.Model.Variables);
            }
            IsDirty = false;
        }
        finally
        {
            _loading = false;
        }
    }

    [RelayCommand]
    private async Task Save()
    {
        if (Selected is null) return;
        var model = Selected.Model;
        if (!model.IsGlobal && !string.IsNullOrWhiteSpace(EditName))
            model.Name = EditName.Trim();
        model.Variables = Variables.ToEntries();
        await workspace.Current.SaveEnvironmentAsync(model);
        Selected.Name = model.Name;
        Selected.Refresh();
        IsDirty = false;
        workspace.NotifyDataChanged("environments");
    }

    private async Task SaveIfDirtyAsync()
    {
        if (IsDirty) await Save();
    }

    [RelayCommand]
    private async Task Add()
    {
        await SaveIfDirtyAsync();
        var name = await dialogs.PromptAsync("New environment", "Name", "Development", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        var env = new EnvironmentModel { Name = name.Trim(), SortOrder = Items.Count };
        await workspace.Current.SaveEnvironmentAsync(env);
        var item = new EnvironmentListItem(env, SelectItem);
        Items.Add(item);
        Select(item);
        workspace.NotifyDataChanged("environments");
    }

    [RelayCommand]
    private async Task Duplicate()
    {
        if (Selected is null) return;
        await SaveIfDirtyAsync();
        var src = Selected.Model;
        var env = new EnvironmentModel
        {
            Name = src.Name + " copy",
            SortOrder = Items.Count,
            Variables = src.Variables.Select(v => new KeyValueEntry(v.Key, v.Value, v.Enabled)).ToList(),
        };
        await workspace.Current.SaveEnvironmentAsync(env);
        var item = new EnvironmentListItem(env, SelectItem);
        Items.Add(item);
        Select(item);
        workspace.NotifyDataChanged("environments");
    }

    [RelayCommand]
    private async Task Delete()
    {
        if (Selected is not { IsGlobal: false } item) return;
        if (!await dialogs.ConfirmAsync("Delete environment", $"Delete “{item.Name}”?", "Delete")) return;
        await workspace.Current.DeleteEnvironmentAsync(item.Model.Id);
        if (workspace.Settings.ActiveEnvironmentId == item.Model.Id)
        {
            workspace.Settings.ActiveEnvironmentId = null;
            await workspace.SaveSettingsAsync();
        }
        Items.Remove(item);
        IsDirty = false;
        Select(Items.FirstOrDefault());
        workspace.NotifyDataChanged("environments");
    }

    [RelayCommand]
    private async Task SetActive()
    {
        if (Selected is not { IsGlobal: false } item) return;
        workspace.Settings.ActiveEnvironmentId = item.Model.Id;
        await workspace.SaveSettingsAsync();
        foreach (var i in Items) i.IsActive = i == item;
        workspace.NotifyDataChanged("environments");
    }

    [RelayCommand]
    private async Task Import()
    {
        var path = await dialogs.PickJsonFileAsync("Import a Postman environment");
        if (path is null) return;
        try
        {
            var env = PostmanImporter.ImportEnvironment(await File.ReadAllTextAsync(path));
            env.SortOrder = Items.Count;
            await workspace.Current.SaveEnvironmentAsync(env);
            var item = new EnvironmentListItem(env, SelectItem);
            Items.Add(item);
            Select(item);
            workspace.NotifyDataChanged("environments");
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or IOException)
        {
            await dialogs.AlertAsync("Import failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task Export()
    {
        if (Selected is null) return;
        await SaveIfDirtyAsync();
        var json = PostmanExporter.ExportEnvironment(Selected.Model);
        await dialogs.SaveTextFileAsync(Selected.Name + ".postman_environment.json", json);
    }

    [RelayCommand]
    private async Task Close()
    {
        await SaveIfDirtyAsync();
        await navigation.PopAsync();
    }
}
