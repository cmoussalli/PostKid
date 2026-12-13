using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.App.Services;
using PostKid.App.Views;
using PostKid.Core;
using PostKid.Core.Interop;
using PostKid.Core.Models;

namespace PostKid.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IRequestTabHost
{
    private const string SessionTabsKey = "session.tabs";
    private const string SessionActiveKey = "session.active";

    private readonly WorkspaceService _workspace;
    private readonly RequestRunner _runner;
    private readonly DialogService _dialogs;
    private readonly NavigationService _navigation;

    private List<TreeNodeViewModel> _roots = [];
    private bool _initialized;
    private bool _loadingEnvironments;
    private bool _restoringSession;
    private CancellationTokenSource? _statusCts;
    private CancellationTokenSource? _historySearchCts;

    public MainViewModel(WorkspaceService workspace, RequestRunner runner, DialogService dialogs, NavigationService navigation, WelcomeViewModel welcome, UpdateViewModel updates)
    {
        Welcome = welcome;
        Updates = updates;
        _workspace = workspace;
        _runner = runner;
        _dialogs = dialogs;
        _navigation = navigation;

        _workspace.WorkspaceChanged += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await OnWorkspaceSwitchedAsync());
        _workspace.SettingsChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() => ThemeHelper.Apply(_workspace.Settings.Theme));
        _workspace.DataChanged += (_, what) => MainThread.BeginInvokeOnMainThread(async () =>
        {
            switch (what)
            {
                case "environments": await LoadEnvironmentsAsync(); break;
                case "history": await LoadHistoryAsync(); break;
                case "external": // changed by the postkid CLI / MCP server
                    await LoadTreeAsync();
                    await LoadEnvironmentsAsync();
                    await LoadHistoryAsync();
                    break;
                default: await LoadTreeAsync(); break;
            }
        });
        _workspace.ConfirmSwitchAsync = ConfirmDiscardAllAsync;
        _runner.HistoryAdded += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await LoadHistoryAsync());

        // Row backgrounds are computed by a converter, so re-evaluate them when the theme flips.
        if (Application.Current is { } app)
            app.RequestedThemeChanged += (_, _) =>
            {
                foreach (var n in AllNodes()) n.RefreshVisual();
                _ = LoadHistoryAsync();
            };
    }

    /// <summary>The welcome / "connect an AI assistant" dialog.</summary>
    public WelcomeViewModel Welcome { get; }

    /// <summary>"A new version is available" toast and the update check.</summary>
    public UpdateViewModel Updates { get; }

    public ObservableCollection<TreeNodeViewModel> VisibleNodes { get; } = [];
    public ObservableCollection<HistoryGroup> HistoryGroups { get; } = [];
    public ObservableCollection<RequestTabViewModel> Tabs { get; } = [];
    public ObservableCollection<EnvironmentOption> Environments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabs), nameof(HasNoTabs))]
    public partial RequestTabViewModel? SelectedTab { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCollectionsSection), nameof(IsHistorySection))]
    public partial string SidebarSection { get; set; } = "Collections";

    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string HistorySearchText { get; set; } = "";
    [ObservableProperty] public partial EnvironmentOption? SelectedEnvironment { get; set; }
    [ObservableProperty] public partial string WorkspaceName { get; set; } = "";
    [ObservableProperty] public partial string WorkspacePath { get; set; } = "";
    [ObservableProperty] public partial string? StatusMessage { get; set; }
    [ObservableProperty] public partial bool HasCollections { get; set; }
    [ObservableProperty] public partial bool HasHistory { get; set; }

    public bool HasTabs => SelectedTab is not null;
    public bool HasNoTabs => SelectedTab is null;
    public bool IsCollectionsSection => SidebarSection == "Collections";
    public bool IsHistorySection => SidebarSection == "History";
    public bool HasNoCollections => !HasCollections;
    public bool HasNoHistory => !HasHistory;

    partial void OnHasCollectionsChanged(bool value) => OnPropertyChanged(nameof(HasNoCollections));
    partial void OnHasHistoryChanged(bool value) => OnPropertyChanged(nameof(HasNoHistory));

    // ═════════════════════════════ Lifecycle ═════════════════════════════

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;
        _initialized = true;

        ThemeHelper.Apply(_workspace.Settings.Theme);
        await ReloadAllAsync();
        await RestoreSessionAsync();

        if (_workspace.StartupWarning is { } warning)
            await _dialogs.AlertAsync("Workspace", warning);

        if (Welcome.ShouldShowOnStartup)
            Welcome.Open();

        _ = Updates.CheckOnStartupAsync();
    }

    private async Task ReloadAllAsync()
    {
        WorkspaceName = Path.GetFileNameWithoutExtension(_workspace.FilePath);
        WorkspacePath = _workspace.FilePath;
        await LoadTreeAsync();
        await LoadHistoryAsync();
        await LoadEnvironmentsAsync();
    }

    private async Task OnWorkspaceSwitchedAsync()
    {
        foreach (var tab in Tabs)
            tab.IsSelected = false;
        Tabs.Clear();
        SelectedTab = null;
        _roots = [];
        ThemeHelper.Apply(_workspace.Settings.Theme);
        await ReloadAllAsync();
        await RestoreSessionAsync();
        ShowStatus($"Opened workspace {_workspace.FileName}");
    }

    private async Task<bool> ConfirmDiscardAllAsync()
    {
        var dirty = Tabs.Count(t => t.IsDirty && (t.IsSaved || !string.IsNullOrWhiteSpace(t.Url)));
        if (dirty == 0)
            return true;
        return await _dialogs.ConfirmAsync("Unsaved changes",
            $"{dirty} open request(s) have unsaved changes that will be lost. Continue?", "Discard", "Cancel");
    }

    // ═════════════════════════════ Session ═════════════════════════════

    private async Task RestoreSessionAsync()
    {
        _restoringSession = true;
        try
        {
            var json = await _workspace.Current.GetSettingAsync(SessionTabsKey);
            var ids = string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize(json, CoreJson.Default.ListString) ?? [];
            foreach (var id in ids)
                await OpenItemAsync(id, select: false);
            var active = await _workspace.Current.GetSettingAsync(SessionActiveKey);
            SelectTab(Tabs.FirstOrDefault(t => t.ItemId == active) ?? Tabs.FirstOrDefault());
        }
        catch (JsonException) { }
        finally
        {
            _restoringSession = false;
        }
    }

    private async Task SaveSessionAsync()
    {
        if (_restoringSession)
            return;
        var ids = Tabs.Where(t => t.ItemId is not null).Select(t => t.ItemId!).ToList();
        await _workspace.Current.SetSettingAsync(SessionTabsKey, JsonSerializer.Serialize(ids, CoreJson.Default.ListString));
        await _workspace.Current.SetSettingAsync(SessionActiveKey, SelectedTab?.ItemId ?? "");
    }

    // ═════════════════════════════ Status bar ═════════════════════════════

    public void ShowStatus(string message)
    {
        _statusCts?.Cancel();
        var cts = _statusCts = new CancellationTokenSource();
        StatusMessage = message;
        _ = Task.Delay(4000, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                MainThread.BeginInvokeOnMainThread(() => StatusMessage = null);
        }, TaskScheduler.Default);
    }

    // ═════════════════════════════ Tree ═════════════════════════════

    private IEnumerable<TreeNodeViewModel> AllNodes()
    {
        var stack = new Stack<TreeNodeViewModel>(_roots);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            foreach (var c in n.Children)
                stack.Push(c);
        }
    }

    public async Task LoadTreeAsync()
    {
        var expanded = AllNodes().Where(n => n.IsExpanded).Select(n => n.Id).ToHashSet();
        var firstLoad = _roots.Count == 0;
        var collections = await _workspace.Current.GetCollectionsAsync();
        var items = await _workspace.Current.GetItemsAsync();
        var byParent = items.ToLookup(i => (i.CollectionId, i.ParentId));

        void AddChildren(TreeNodeViewModel parent, string collectionId, string? parentId, int depth)
        {
            foreach (var item in byParent[(collectionId, parentId)].OrderBy(i => i.SortOrder).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                var node = new TreeNodeViewModel(this, item.Kind == ItemKind.Folder ? NodeKind.Folder : NodeKind.Request,
                    item.Id, collectionId, item.Name, depth, parent)
                {
                    Method = item.Request?.Method ?? "",
                    Url = item.Request?.Url ?? "",
                    IsExpanded = expanded.Contains(item.Id),
                };
                parent.Children.Add(node);
                if (item.Kind == ItemKind.Folder)
                    AddChildren(node, collectionId, item.Id, depth + 1);
            }
        }

        _roots = collections.Select(c =>
        {
            var node = new TreeNodeViewModel(this, NodeKind.Collection, c.Id, c.Id, c.Name, 0, null)
            {
                IsLinked = c.Source is not null,
                IsExpanded = expanded.Contains(c.Id) || (firstLoad && collections.Count == 1),
            };
            AddChildren(node, c.Id, null, 1);
            return node;
        }).ToList();

        HasCollections = _roots.Count > 0;
        UpdateActiveNode();
        RebuildVisible();
    }

    private void RebuildVisible()
    {
        var list = new List<TreeNodeViewModel>();
        var query = SearchText?.Trim();

        void AddVisible(TreeNodeViewModel n, bool force)
        {
            list.Add(n);
            if (n.IsContainer && (n.IsExpanded || force))
                foreach (var c in n.Children)
                    AddVisible(c, force);
        }

        bool Matches(TreeNodeViewModel n) => n.Name.Contains(query!, StringComparison.OrdinalIgnoreCase)
            || (n.IsRequest && n.Url.Contains(query!, StringComparison.OrdinalIgnoreCase));

        bool AddMatches(TreeNodeViewModel n)
        {
            if (Matches(n))
            {
                AddVisible(n, force: true);
                return true;
            }
            var mark = list.Count;
            list.Add(n);
            var any = false;
            foreach (var c in n.Children)
                any |= AddMatches(c);
            if (!any)
                list.RemoveRange(mark, list.Count - mark);
            return any;
        }

        foreach (var root in _roots)
        {
            if (string.IsNullOrEmpty(query))
                AddVisible(root, force: false);
            else
                AddMatches(root);
        }

        VisibleNodes.Clear();
        foreach (var n in list)
            VisibleNodes.Add(n);
    }

    partial void OnSearchTextChanged(string value) => RebuildVisible();

    private void ToggleExpanded(TreeNodeViewModel node)
    {
        node.IsExpanded = !node.IsExpanded;
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            RebuildVisible();
            return;
        }

        var index = VisibleNodes.IndexOf(node);
        if (index < 0)
            return;
        if (node.IsExpanded)
        {
            var insert = index + 1;
            void Insert(TreeNodeViewModel n)
            {
                VisibleNodes.Insert(insert++, n);
                if (n.IsContainer && n.IsExpanded)
                    foreach (var c in n.Children)
                        Insert(c);
            }
            foreach (var c in node.Children)
                Insert(c);
        }
        else
        {
            while (index + 1 < VisibleNodes.Count && VisibleNodes[index + 1].Depth > node.Depth)
                VisibleNodes.RemoveAt(index + 1);
        }
    }

    private void Expand(string id)
    {
        var node = AllNodes().FirstOrDefault(n => n.Id == id);
        for (var n = node; n is not null; n = n.Parent)
            n.IsExpanded = true;
        RebuildVisible();
    }

    private void UpdateActiveNode()
    {
        var activeId = SelectedTab?.ItemId;
        foreach (var n in AllNodes())
            n.IsActive = n.IsRequest && n.Id == activeId;
    }

    public async Task ActivateNodeAsync(TreeNodeViewModel node)
    {
        if (node.IsContainer)
            ToggleExpanded(node);
        else
            await OpenItemAsync(node.Id, select: true);
    }

    [RelayCommand]
    private async Task NewCollection()
    {
        var name = await _dialogs.PromptAsync("New collection", "Name", "New collection", "Create");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var collections = await _workspace.Current.GetCollectionsAsync();
        var collection = new Collection { Name = name.Trim(), SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1 };
        await _workspace.Current.SaveCollectionAsync(collection);
        await LoadTreeAsync();
        Expand(collection.Id);
        SidebarSection = "Collections";
    }

    public async Task AddRequestAsync(TreeNodeViewModel container)
    {
        if (!container.IsContainer)
            container = container.Parent!;
        var parentId = container.IsFolder ? container.Id : null;
        var item = new CollectionItem
        {
            CollectionId = container.CollectionId,
            ParentId = parentId,
            Kind = ItemKind.Request,
            Name = "New request",
            SortOrder = await _workspace.Current.NextSortOrderAsync(container.CollectionId, parentId),
            Request = new RequestDefinition(),
        };
        await _workspace.Current.SaveItemAsync(item);
        await LoadTreeAsync();
        Expand(item.Id);
        await OpenItemAsync(item.Id, select: true);
    }

    public async Task AddFolderAsync(TreeNodeViewModel container)
    {
        if (!container.IsContainer)
            container = container.Parent!;
        var name = await _dialogs.PromptAsync("New folder", "Name", "New folder", "Create");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var parentId = container.IsFolder ? container.Id : null;
        var item = new CollectionItem
        {
            CollectionId = container.CollectionId,
            ParentId = parentId,
            Kind = ItemKind.Folder,
            Name = name.Trim(),
            SortOrder = await _workspace.Current.NextSortOrderAsync(container.CollectionId, parentId),
        };
        await _workspace.Current.SaveItemAsync(item);
        await LoadTreeAsync();
        Expand(item.Id);
    }

    public async Task RenameNodeAsync(TreeNodeViewModel node)
    {
        var name = await _dialogs.PromptAsync("Rename", "New name", node.Name, "Rename");
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == node.Name)
            return;
        name = name.Trim();

        if (node.IsCollection)
        {
            var c = await _workspace.Current.GetCollectionAsync(node.Id);
            if (c is null) return;
            c.Name = name;
            await _workspace.Current.SaveCollectionAsync(c);
        }
        else
        {
            var item = await _workspace.Current.GetItemAsync(node.Id);
            if (item is null) return;
            item.Name = name;
            await _workspace.Current.SaveItemAsync(item);
            foreach (var tab in Tabs.Where(t => t.ItemId == node.Id))
                tab.SetNameSilently(name);
        }
        await LoadTreeAsync();
    }

    public async Task DuplicateNodeAsync(TreeNodeViewModel node)
    {
        var ws = _workspace.Current;
        if (node.IsCollection)
        {
            var source = await ws.GetCollectionAsync(node.Id);
            if (source is null) return;
            var items = await ws.GetItemsAsync(node.Id);
            var copy = new Collection
            {
                Name = source.Name + " copy",
                Description = source.Description,
                Variables = source.Variables.Select(v => new KeyValueEntry(v.Key, v.Value, v.Enabled)).ToList(),
                Auth = source.Auth,
                SortOrder = source.SortOrder + 1,
            };
            await ws.SaveCollectionTreeAsync(copy, CloneSubtree(items, null, copy.Id, null));
            await LoadTreeAsync();
            Expand(copy.Id);
        }
        else
        {
            var source = await ws.GetItemAsync(node.Id);
            if (source is null) return;
            var items = await ws.GetItemsAsync(node.CollectionId);
            var root = new CollectionItem
            {
                CollectionId = source.CollectionId,
                ParentId = source.ParentId,
                Kind = source.Kind,
                Name = source.Name + " copy",
                SortOrder = source.SortOrder + 1,
                Request = source.Request?.Clone(),
            };
            var clones = new List<CollectionItem> { root };
            if (source.Kind == ItemKind.Folder)
                clones.AddRange(CloneSubtree(items, source.Id, source.CollectionId, root.Id));
            var collection = await ws.GetCollectionAsync(source.CollectionId);
            await ws.SaveCollectionTreeAsync(collection!, clones);
            await LoadTreeAsync();
            Expand(root.Id);
        }
        ShowStatus($"Duplicated “{node.Name}”.");
    }

    private static List<CollectionItem> CloneSubtree(List<CollectionItem> all, string? sourceParentId, string targetCollectionId, string? targetParentId)
    {
        var result = new List<CollectionItem>();
        foreach (var item in all.Where(i => i.ParentId == sourceParentId))
        {
            var clone = new CollectionItem
            {
                CollectionId = targetCollectionId,
                ParentId = targetParentId,
                Kind = item.Kind,
                Name = item.Name,
                SortOrder = item.SortOrder,
                Request = item.Request?.Clone(),
            };
            result.Add(clone);
            if (item.Kind == ItemKind.Folder)
                result.AddRange(CloneSubtree(all, item.Id, targetCollectionId, clone.Id));
        }
        return result;
    }

    public async Task DeleteNodeAsync(TreeNodeViewModel node)
    {
        var what = node.Kind switch
        {
            NodeKind.Collection => "collection",
            NodeKind.Folder => "folder",
            _ => "request",
        };
        var extra = node.IsContainer && node.Children.Count > 0 ? " and everything inside it" : "";
        if (!await _dialogs.ConfirmAsync($"Delete {what}", $"Delete “{node.Name}”{extra}? This cannot be undone.", "Delete"))
            return;

        var removedIds = new HashSet<string>();
        void Collect(TreeNodeViewModel n)
        {
            removedIds.Add(n.Id);
            foreach (var c in n.Children) Collect(c);
        }
        Collect(node);

        if (node.IsCollection)
            await _workspace.Current.DeleteCollectionAsync(node.Id);
        else
            await _workspace.Current.DeleteItemAsync(node.Id);

        foreach (var tab in Tabs.Where(t => t.ItemId is not null && removedIds.Contains(t.ItemId)))
        {
            tab.Detach();
            if (node.IsCollection)
                tab.CollectionId = null;
        }
        await LoadTreeAsync();
        await SaveSessionAsync();
    }

    public async Task MoveNodeAsync(TreeNodeViewModel node, int delta)
    {
        var siblings = node.Parent?.Children ?? _roots;
        var index = siblings.IndexOf(node);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= siblings.Count)
            return;
        var ordered = siblings.ToList();
        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);

        var ws = _workspace.Current;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (node.IsCollection)
            {
                var c = await ws.GetCollectionAsync(ordered[i].Id);
                if (c is not null && c.SortOrder != i) { c.SortOrder = i; await ws.SaveCollectionAsync(c); }
            }
            else
            {
                var item = await ws.GetItemAsync(ordered[i].Id);
                if (item is not null && item.SortOrder != i) { item.SortOrder = i; await ws.SaveItemAsync(item); }
            }
        }
        await LoadTreeAsync();
    }

    public async Task EditCollectionAsync(TreeNodeViewModel node)
    {
        var collectionId = node.CollectionId;
        await _navigation.PushAsync<CollectionSettingsPage>(page => page.ViewModel.LoadAsync(collectionId));
    }

    public async Task ExportCollectionAsync(TreeNodeViewModel node)
    {
        var collection = await _workspace.Current.GetCollectionAsync(node.CollectionId);
        if (collection is null) return;
        var items = await _workspace.Current.GetItemsAsync(collection.Id);
        var json = PostmanExporter.ExportCollection(collection, items);
        var path = await _dialogs.SaveTextFileAsync(SafeFileName(collection.Name) + ".postman_collection.json", json);
        if (path is not null)
            ShowStatus($"Exported to {path}");
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "collection" : clean;
    }

    [RelayCommand]
    private async Task Import()
    {
        var path = await _dialogs.PickJsonFileAsync("Import a Postman collection or environment");
        if (path is null)
            return;
        try
        {
            var json = await File.ReadAllTextAsync(path);
            if (PostmanImporter.LooksLikeEnvironment(json))
            {
                var env = PostmanImporter.ImportEnvironment(json);
                await _workspace.Current.SaveEnvironmentAsync(env);
                await LoadEnvironmentsAsync();
                ShowStatus($"Imported environment “{env.Name}” ({env.Variables.Count} variables).");
                return;
            }

            var imported = PostmanImporter.ImportCollection(json);
            var collections = await _workspace.Current.GetCollectionsAsync();
            imported.Collection.SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1;
            await _workspace.Current.SaveCollectionTreeAsync(imported.Collection, imported.Items);
            await LoadTreeAsync();
            Expand(imported.Collection.Id);
            SidebarSection = "Collections";
            var count = imported.Items.Count(i => i.Kind == ItemKind.Request);
            ShowStatus($"Imported “{imported.Collection.Name}” ({count} requests).");
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IOException or InvalidOperationException)
        {
            await _dialogs.AlertAsync("Import failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportMenu()
    {
        const string postman = "Postman collection / environment file…";
        const string openApi = "OpenAPI / Swagger JSON from a URL…";
        switch (await _dialogs.ChooseAsync("Import", postman, openApi))
        {
            case postman: await Import(); break;
            case openApi: await ImportOpenApi(); break;
        }
    }

    // ═════════════════════════════ OpenAPI ═════════════════════════════

    private static bool IsFetchError(Exception ex) =>
        ex is FormatException or JsonException or IOException or HttpRequestException or InvalidOperationException
            or UnauthorizedAccessException or UriFormatException;

    [RelayCommand]
    private async Task ImportOpenApi()
    {
        var input = await _dialogs.PromptAsync("Import OpenAPI",
            "URL of an OpenAPI 3.x or Swagger 2.0 JSON document.\nThe collection stays linked to it, so you can update it later.",
            "", "Import", "https://api.example.com/openapi.json", maxLength: 2048);
        if (string.IsNullOrWhiteSpace(input))
            return;
        var location = RequestRunner.NormalizeLocation(input);

        var collections = await _workspace.Current.GetCollectionsAsync();
        if (collections.FirstOrDefault(c => string.Equals(c.Source?.Url, location, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            const string update = "Update the existing collection";
            const string copy = "Import a new copy";
            var choice = await _dialogs.ChooseAsync($"“{existing.Name}” was already imported from this URL", update, copy);
            if (choice is null)
                return;
            if (choice == update)
            {
                await SyncCollectionAsync(existing.Id);
                return;
            }
        }

        try
        {
            ShowStatus($"Downloading {location}…");
            var text = await _runner.FetchTextAsync(location);
            var imported = await Task.Run(() => OpenApiImporter.Import(text, location));
            imported.Collection.SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1;
            await _workspace.Current.SaveCollectionTreeAsync(imported.Collection, imported.Items);
            await LoadTreeAsync();
            Expand(imported.Collection.Id);
            SidebarSection = "Collections";
            var count = imported.Items.Count(i => i.Kind == ItemKind.Request);
            ShowStatus($"Imported “{imported.Collection.Name}” ({count} requests). Right-click it → Update from OpenAPI to re-sync later.");
        }
        catch (Exception ex) when (IsFetchError(ex))
        {
            StatusMessage = null;
            await _dialogs.AlertAsync("OpenAPI import failed", ex.Message);
        }
    }

    /// <summary>Re-downloads the collection's OpenAPI document and merges the changes, keeping local edits.</summary>
    public async Task SyncCollectionAsync(string collectionId)
    {
        var ws = _workspace.Current;
        var collection = await ws.GetCollectionAsync(collectionId);
        if (collection is null)
            return;
        if (collection.Source is not { Kind: CollectionSource.OpenApiKind } source || string.IsNullOrWhiteSpace(source.Url))
        {
            await _dialogs.AlertAsync("Update from OpenAPI", $"“{collection.Name}” was not imported from an OpenAPI document, so there is nothing to update it from.");
            return;
        }

        ImportedCollection incoming;
        try
        {
            ShowStatus($"Checking {source.Url}…");
            var text = await _runner.FetchTextAsync(source.Url);
            incoming = await Task.Run(() => OpenApiImporter.Import(text, source.Url));
        }
        catch (Exception ex) when (IsFetchError(ex))
        {
            StatusMessage = null;
            await _dialogs.AlertAsync("Update from OpenAPI failed", ex.Message);
            return;
        }

        var items = await ws.GetItemsAsync(collectionId);
        var result = CollectionSync.Merge(collection, items, incoming, deleteRemoved: true);
        if (!result.HasChanges)
        {
            await ws.ApplyCollectionChangesAsync(result.Collection, result.Upserts, result.Deletes); // records the sync time
            ShowStatus($"“{collection.Name}” is already up to date.");
            return;
        }

        if (!await _dialogs.ConfirmAsync($"Update “{collection.Name}”", DescribeSync(result, source.SpecVersion), "Update"))
        {
            StatusMessage = null;
            return;
        }
        if (result.Removed.Count > 0 && !await _dialogs.ConfirmAsync("Removed endpoints",
                $"{Plural(result.Removed.Count, "endpoint")} no longer exist in the definition:\n{Sample(result.Removed)}\n\n"
                + "Delete them from the collection? If you keep them they stay as regular requests that are no longer updated.",
                "Delete", "Keep"))
        {
            result = CollectionSync.Merge(collection, items, incoming, deleteRemoved: false);
        }

        await ws.ApplyCollectionChangesAsync(result.Collection, result.Upserts, result.Deletes);

        // Refresh open tabs: reload clean ones, unlink deleted ones, leave unsaved edits alone.
        var deletedIds = result.Deletes.ToHashSet();
        var skipped = 0;
        foreach (var tab in Tabs.ToList())
        {
            if (tab.ItemId is not { } itemId)
                continue;
            if (deletedIds.Contains(itemId))
            {
                tab.Detach();
            }
            else if (result.ChangedItemIds.Contains(itemId))
            {
                if (tab.IsDirty)
                {
                    skipped++;
                    continue;
                }
                if (await ws.GetItemAsync(itemId) is { Request: not null } item)
                {
                    tab.Load(item.Request, item.Name);
                    tab.MarkSaved(item.Id, item.CollectionId);
                }
            }
        }

        await LoadTreeAsync();
        await SaveSessionAsync();
        var status = $"Updated “{collection.Name}”: {result.Added.Count} new, {result.Updated.Count} changed, {result.Removed.Count} removed.";
        if (skipped > 0)
            status += $" {Plural(skipped, "open tab")} with unsaved changes not reloaded.";
        ShowStatus(status);
    }

    private static string DescribeSync(SyncResult result, string? previousVersion)
    {
        var sb = new System.Text.StringBuilder();
        var version = result.Collection.Source?.SpecVersion;
        if (!string.IsNullOrEmpty(version) && version != previousVersion)
            sb.AppendLine($"Version {previousVersion ?? "?"} → {version}").AppendLine();
        if (result.Added.Count > 0)
            sb.AppendLine($"New: {Plural(result.Added.Count, "endpoint")}").AppendLine(Sample(result.Added));
        if (result.Updated.Count > 0)
            sb.AppendLine($"Changed: {Plural(result.Updated.Count, "endpoint")}").AppendLine(Sample(result.Updated));
        if (result.Removed.Count > 0)
            sb.AppendLine($"Removed from the definition: {Plural(result.Removed.Count, "endpoint")}").AppendLine(Sample(result.Removed));
        if (result.Kept.Count > 0)
            sb.AppendLine($"Removed from the definition but edited locally (kept, no longer linked): {Plural(result.Kept.Count, "endpoint")}").AppendLine(Sample(result.Kept));
        if (result.CollectionChanged)
            sb.AppendLine("Collection variables, auth or description change.");
        if (result.Conflicts > 0)
            sb.AppendLine().AppendLine($"Your local edits win in {Plural(result.Conflicts, "place")} where the definition also changed.");
        sb.AppendLine().Append("Fields you have not edited follow the definition; your edits are kept.");
        return sb.ToString();
    }

    private static string Sample(List<string> keys, int max = 6) =>
        string.Join('\n', keys.Take(max).Select(k => "  • " + k)) + (keys.Count > max ? $"\n  … and {keys.Count - max} more" : "");

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    // ═════════════════════════════ Tabs ═════════════════════════════

    private RequestTabViewModel CreateTab() => new(_runner, this, _dialogs);

    [RelayCommand]
    private void NewRequest()
    {
        var tab = CreateTab();
        tab.Load(new RequestDefinition(), "Untitled request");
        Tabs.Add(tab);
        SelectTab(tab);
    }

    public async Task OpenItemAsync(string itemId, bool select)
    {
        var existing = Tabs.FirstOrDefault(t => t.ItemId == itemId);
        if (existing is not null)
        {
            if (select) SelectTab(existing);
            return;
        }

        var item = await _workspace.Current.GetItemAsync(itemId);
        if (item?.Request is null)
            return;
        var tab = CreateTab();
        tab.Load(item.Request, item.Name);
        tab.MarkSaved(item.Id, item.CollectionId);
        Tabs.Add(tab);
        if (select)
            SelectTab(tab);
        await SaveSessionAsync();
    }

    [RelayCommand]
    private void SelectTab(RequestTabViewModel? tab)
    {
        if (SelectedTab is not null)
            SelectedTab.IsSelected = false;
        SelectedTab = tab;
        if (tab is not null)
            tab.IsSelected = true;
        UpdateActiveNode();
        _ = SaveSessionAsync();
    }

    public void ActivateTab(RequestTabViewModel tab) => SelectTab(tab);

    public Task CloseTabAsync(RequestTabViewModel tab) => CloseTab(tab);

    [RelayCommand]
    private async Task CloseTab(RequestTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null)
            return;
        if (tab.IsDirty && (tab.IsSaved || !string.IsNullOrWhiteSpace(tab.Url)))
        {
            var choice = await _dialogs.ChooseAsync($"“{tab.Name}” has unsaved changes", "Save", "Discard");
            if (choice is null)
                return;
            if (choice == "Save")
            {
                await SaveTabAsync(tab);
                if (tab.IsDirty) return; // save was cancelled
            }
        }

        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (SelectedTab == tab)
            SelectTab(Tabs.Count == 0 ? null : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)]);
        await SaveSessionAsync();
    }

    [RelayCommand]
    private async Task SendCurrent()
    {
        if (SelectedTab is { } tab)
            await tab.SendCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task SaveCurrent()
    {
        if (SelectedTab is { } tab)
            await SaveTabAsync(tab);
    }

    [RelayCommand]
    private void NextTab()
    {
        if (Tabs.Count < 2 || SelectedTab is null) return;
        SelectTab(Tabs[(Tabs.IndexOf(SelectedTab) + 1) % Tabs.Count]);
    }

    public async Task SaveTabAsync(RequestTabViewModel tab)
    {
        var ws = _workspace.Current;
        if (tab.ItemId is not null)
        {
            var item = await ws.GetItemAsync(tab.ItemId);
            if (item is not null)
            {
                item.Name = string.IsNullOrWhiteSpace(tab.Name) ? "Untitled request" : tab.Name.Trim();
                item.Request = tab.ToDefinition();
                await ws.SaveItemAsync(item);
                tab.MarkSaved(item.Id, item.CollectionId);
                await LoadTreeAsync();
                ShowStatus($"Saved “{item.Name}”.");
                return;
            }
            tab.Detach();
        }

        // Save as: pick (or create) a collection, then a name.
        var collections = await ws.GetCollectionsAsync();
        Collection? target;
        const string newCollection = "＋ New collection…";
        if (collections.Count == 0)
        {
            var colName = await _dialogs.PromptAsync("Save request", "Create a collection to hold it:", "My collection", "Create");
            if (string.IsNullOrWhiteSpace(colName)) return;
            target = new Collection { Name = colName.Trim() };
            await ws.SaveCollectionAsync(target);
        }
        else
        {
            var labels = collections.Select((c, i) => collections.Count(x => x.Name == c.Name) > 1 ? $"{c.Name} ({i + 1})" : c.Name).ToList();
            var choice = await _dialogs.ChooseAsync("Save to collection", [.. labels, newCollection]);
            if (choice is null) return;
            if (choice == newCollection)
            {
                var colName = await _dialogs.PromptAsync("New collection", "Name", "My collection", "Create");
                if (string.IsNullOrWhiteSpace(colName)) return;
                target = new Collection { Name = colName.Trim(), SortOrder = collections.Max(c => c.SortOrder) + 1 };
                await ws.SaveCollectionAsync(target);
            }
            else
            {
                target = collections[labels.IndexOf(choice)];
            }
        }

        var suggested = tab.Name == "Untitled request" && !string.IsNullOrWhiteSpace(tab.Url) ? tab.Url : tab.Name;
        var name = await _dialogs.PromptAsync("Save request", "Request name", suggested, "Save");
        if (string.IsNullOrWhiteSpace(name)) return;

        var newItem = new CollectionItem
        {
            CollectionId = target.Id,
            Kind = ItemKind.Request,
            Name = name.Trim(),
            SortOrder = await ws.NextSortOrderAsync(target.Id, null),
            Request = tab.ToDefinition(),
        };
        await ws.SaveItemAsync(newItem);
        tab.SetNameSilently(newItem.Name);
        tab.MarkSaved(newItem.Id, target.Id);
        await LoadTreeAsync();
        Expand(newItem.Id);
        UpdateActiveNode();
        await SaveSessionAsync();
        ShowStatus($"Saved to “{target.Name}”.");
    }

    // ═════════════════════════════ History ═════════════════════════════

    public async Task LoadHistoryAsync()
    {
        var entries = await _workspace.Current.GetHistoryAsync(300, HistorySearchText);
        var today = DateTime.Today;
        var groups = entries
            .Select(e => new HistoryItemViewModel(this, e))
            .GroupBy(i => i.ExecutedAt.ToLocalTime().Date)
            .Select(g => new HistoryGroup(
                g.Key == today ? "Today" : g.Key == today.AddDays(-1) ? "Yesterday" : g.Key.ToString("ddd, d MMM yyyy", CultureInfo.CurrentCulture),
                g));

        HistoryGroups.Clear();
        foreach (var g in groups)
            HistoryGroups.Add(g);
        HasHistory = HistoryGroups.Count > 0;
    }

    partial void OnHistorySearchTextChanged(string value)
    {
        _historySearchCts?.Cancel();
        var cts = _historySearchCts = new CancellationTokenSource();
        _ = Task.Delay(250, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                MainThread.BeginInvokeOnMainThread(async () => await LoadHistoryAsync());
        }, TaskScheduler.Default);
    }

    public async Task OpenHistoryAsync(HistoryItemViewModel item)
    {
        var existing = Tabs.FirstOrDefault(t => t.HistoryId == item.Id.ToString(CultureInfo.InvariantCulture));
        if (existing is not null)
        {
            SelectTab(existing);
            return;
        }
        var entry = await _workspace.Current.GetHistoryEntryAsync(item.Id);
        if (entry is null)
            return;
        var tab = CreateTab();
        tab.Load(entry.Request, string.IsNullOrWhiteSpace(entry.Request.Url) ? "History request" : entry.Request.Url);
        tab.CollectionId = entry.CollectionId;
        tab.HistoryId = item.Id.ToString(CultureInfo.InvariantCulture);
        tab.Response.Set(Core.Http.ResponseResult.FromHistory(entry));
        Tabs.Add(tab);
        SelectTab(tab);
    }

    public async Task DeleteHistoryAsync(HistoryItemViewModel item)
    {
        await _workspace.Current.DeleteHistoryEntryAsync(item.Id);
        await LoadHistoryAsync();
    }

    [RelayCommand]
    private async Task ClearHistory()
    {
        if (!await _dialogs.ConfirmAsync("Clear history", "Delete every entry in the request history?", "Clear"))
            return;
        await _workspace.Current.ClearHistoryAsync();
        await LoadHistoryAsync();
    }

    [RelayCommand]
    private void SelectSidebar(string section) => SidebarSection = section;

    // ═════════════════════════════ Environments ═════════════════════════════

    public async Task LoadEnvironmentsAsync()
    {
        _loadingEnvironments = true;
        try
        {
            var envs = await _workspace.Current.GetEnvironmentsAsync(includeGlobals: false);
            Environments.Clear();
            Environments.Add(new EnvironmentOption(null, "No environment"));
            foreach (var e in envs)
                Environments.Add(new EnvironmentOption(e.Id, e.Name));
            var activeId = _workspace.Settings.ActiveEnvironmentId;
            SelectedEnvironment = Environments.FirstOrDefault(e => e.Id == activeId) ?? Environments[0];
        }
        finally
        {
            _loadingEnvironments = false;
        }
    }

    partial void OnSelectedEnvironmentChanged(EnvironmentOption? value)
    {
        if (_loadingEnvironments || value is null)
            return;
        if (_workspace.Settings.ActiveEnvironmentId == value.Id)
            return;
        _workspace.Settings.ActiveEnvironmentId = value.Id;
        _ = _workspace.SaveSettingsAsync();
    }

    [RelayCommand]
    private Task OpenEnvironments() =>
        _navigation.PushAsync<EnvironmentsPage>(page => page.ViewModel.LoadAsync(_workspace.Settings.ActiveEnvironmentId));

    [RelayCommand]
    private Task OpenSettings() => _navigation.PushAsync<SettingsPage>(page => page.ViewModel.LoadAsync());

    // ═════════════════════════════ Help ═════════════════════════════

    [RelayCommand]
    private void ShowWelcome() => Welcome.Open();

    [RelayCommand]
    private async Task HelpMenu()
    {
        const string connect = "Connect Claude or Codex (F1)";
        const string shortcuts = "Keyboard shortcuts";
        const string updates = "Check for updates…";
        const string about = "About PostKid";
        switch (await _dialogs.ChooseAsync("Help", connect, shortcuts, updates, about))
        {
            case connect: ShowWelcome(); break;
            case shortcuts: await ShowShortcuts(); break;
            case updates: await Updates.CheckNowCommand.ExecuteAsync(null); break;
            case about: await ShowAbout(); break;
        }
    }

    [RelayCommand]
    private Task ShowShortcuts() => _dialogs.AlertAsync("Keyboard shortcuts",
        """
        Ctrl+Enter          Send
        Ctrl+S              Save
        Ctrl+N              New request
        Ctrl+Shift+N        New collection
        Ctrl+W              Close tab
        Ctrl+Tab            Next tab
        Ctrl+1 / Ctrl+2     Collections / History
        Ctrl+E              Environments
        Ctrl+O              Open workspace
        Ctrl+I              Import Postman file
        Ctrl+Shift+I        Import OpenAPI from a URL
        F1                  Connect Claude or Codex
        """);

    [RelayCommand]
    private Task ShowAbout() => _dialogs.AlertAsync("About PostKid",
        $"PostKid {UpdateViewModel.CurrentVersion}\nA local-first API client: everything lives in one file you choose.\n\nWorkspace: {_workspace.FilePath}");

    // ═════════════════════════════ Workspace file ═════════════════════════════

    [RelayCommand]
    private async Task WorkspaceMenu()
    {
        const string open = "Open workspace…";
        const string create = "New workspace…";
        const string reveal = "Show file in folder";
        const string settings = "Workspace settings…";
        var recent = _workspace.RecentWorkspaces
            .Where(p => !string.Equals(p, _workspace.FilePath, StringComparison.OrdinalIgnoreCase))
            .Take(5)
            .Select(p => "Recent: " + p)
            .ToArray();

        var choice = await _dialogs.ChooseAsync(_workspace.FilePath, [open, create, .. recent, reveal, settings]);
        switch (choice)
        {
            case open: await OpenWorkspace(); break;
            case create: await NewWorkspace(); break;
            case reveal: DialogService.RevealInFileManager(_workspace.FilePath); break;
            case settings: await OpenSettings(); break;
            case { } r when r.StartsWith("Recent: ", StringComparison.Ordinal):
                await SwitchToAsync(r["Recent: ".Length..]);
                break;
        }
    }

    [RelayCommand]
    private async Task OpenWorkspace()
    {
        var path = await _dialogs.PickWorkspaceFileAsync();
        if (path is not null)
            await SwitchToAsync(path);
    }

    [RelayCommand]
    private async Task NewWorkspace()
    {
        var path = await _dialogs.PickWorkspaceSaveLocationAsync("workspace" + Core.Storage.Workspace.FileExtension);
        if (path is not null)
            await SwitchToAsync(path);
    }

    public async Task SwitchToAsync(string path)
    {
        if (string.Equals(path, _workspace.FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        if (!await ConfirmDiscardAllAsync())
            return;
        try
        {
            await _workspace.OpenAsync(path);
        }
        catch (Exception ex)
        {
            _workspace.RemoveRecent(path);
            await _dialogs.AlertAsync("Could not open workspace", $"{path}\n\n{ex.Message}");
        }
    }
}
