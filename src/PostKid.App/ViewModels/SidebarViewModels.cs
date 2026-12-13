using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.App.ViewModels;

public enum NodeKind { Collection, Folder, Request }

/// <summary>A row in the collections tree. The tree is rendered as a flat list of visible rows.</summary>
public sealed partial class TreeNodeViewModel : ObservableObject
{
    private readonly MainViewModel _host;

    public TreeNodeViewModel(MainViewModel host, NodeKind kind, string id, string collectionId, string name, int depth, TreeNodeViewModel? parent)
    {
        _host = host;
        Kind = kind;
        Id = id;
        CollectionId = collectionId;
        Name = name;
        Depth = depth;
        Parent = parent;
    }

    public NodeKind Kind { get; }
    public string Id { get; }
    public string CollectionId { get; }
    public int Depth { get; }
    public TreeNodeViewModel? Parent { get; }
    public List<TreeNodeViewModel> Children { get; } = [];

    /// <summary>Request method, for request nodes.</summary>
    public string Method { get; init; } = "";
    public string Url { get; init; } = "";

    private readonly bool _linked;
    /// <summary>The node's collection was imported from an OpenAPI document and can be updated from it.</summary>
    public bool IsLinked { get => Parent?.IsLinked ?? _linked; init => _linked = value; }

    [ObservableProperty] public partial string Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpanderGlyph), nameof(FolderGlyph))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState))]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState), nameof(ShowAddButton))]
    public partial bool IsHovered { get; set; }

    public bool ShowAddButton => IsContainer && IsHovered;

    /// <summary>Drives the row background (bound, not trigger based: triggers leak across recycled rows).</summary>
    public string RowState => IsActive ? "active" : IsHovered ? "hover" : "";

    public void RefreshVisual() => OnPropertyChanged(nameof(RowState));

    public bool IsCollection => Kind == NodeKind.Collection;
    public bool IsFolder => Kind == NodeKind.Folder;
    public bool IsRequest => Kind == NodeKind.Request;
    public bool IsContainer => Kind != NodeKind.Request;
    public bool HasNoChildren => IsContainer && Children.Count == 0;

    public Thickness Indent => new(8 + Depth * 14, 0, 4, 0);
    public string ExpanderGlyph => IsContainer ? (IsExpanded ? "▾" : "▸") : "";
    public string FolderGlyph => IsCollection ? (IsLinked ? "◈" : "◆") : IsExpanded ? "▿" : "▹";
    public string MethodShort => Method switch
    {
        "DELETE" => "DEL",
        "OPTIONS" => "OPT",
        "PATCH" => "PATCH",
        _ => Method,
    };

    public string Path
    {
        get
        {
            var parts = new List<string>();
            for (var n = this; n is not null; n = n.Parent)
                parts.Insert(0, n.Name);
            return string.Join(" / ", parts);
        }
    }

    [RelayCommand] private void SetHover(string? value) => IsHovered = value == "True";
    [RelayCommand] private Task Activate() => _host.ActivateNodeAsync(this);
    [RelayCommand] private Task AddRequest() => _host.AddRequestAsync(this);
    [RelayCommand] private Task AddFolder() => _host.AddFolderAsync(this);
    [RelayCommand] private Task Rename() => _host.RenameNodeAsync(this);
    [RelayCommand] private Task Duplicate() => _host.DuplicateNodeAsync(this);
    [RelayCommand] private Task Delete() => _host.DeleteNodeAsync(this);
    [RelayCommand] private Task EditCollection() => _host.EditCollectionAsync(this);
    [RelayCommand] private Task Export() => _host.ExportCollectionAsync(this);
    [RelayCommand(CanExecute = nameof(IsLinked))] private Task SyncSource() => _host.SyncCollectionAsync(CollectionId);
    [RelayCommand] private Task MoveUp() => _host.MoveNodeAsync(this, -1);
    [RelayCommand] private Task MoveDown() => _host.MoveNodeAsync(this, +1);
}

public sealed partial class HistoryItemViewModel(MainViewModel host, HistoryEntry entry) : ObservableObject
{
    public long Id => entry.Id;
    public string Method => entry.Method;
    public string Url => entry.Url;
    public string ShortUrl => entry.Url.Replace("https://", "").Replace("http://", "");
    public DateTimeOffset ExecutedAt => entry.ExecutedAt;
    public string TimeLabel => entry.ExecutedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string StatusLabel => entry.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "ERR";
    public Color StatusColor => entry.StatusCode switch
    {
        null => Color.FromArgb("#DC2626"),
        < 300 => Color.FromArgb("#16A34A"),
        < 400 => Color.FromArgb("#2563EB"),
        < 500 => Color.FromArgb("#D97706"),
        _ => Color.FromArgb("#DC2626"),
    };
    public string Details => $"{BodyFormatter.FormatDuration(TimeSpan.FromMilliseconds(entry.DurationMs))} · {BodyFormatter.FormatSize(entry.SizeBytes)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowState))]
    public partial bool IsHovered { get; set; }

    public string RowState => IsHovered ? "hover" : "";

    [RelayCommand] private void SetHover(string? value) => IsHovered = value == "True";
    [RelayCommand] private Task Open() => host.OpenHistoryAsync(this);
    [RelayCommand] private Task Delete() => host.DeleteHistoryAsync(this);
}

public sealed class HistoryGroup(string title, IEnumerable<HistoryItemViewModel> items) : List<HistoryItemViewModel>(items)
{
    public string Title { get; } = title;
}

public sealed record EnvironmentOption(string? Id, string Name)
{
    public override string ToString() => Name;
}
