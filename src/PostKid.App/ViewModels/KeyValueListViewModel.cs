using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PostKid.Core.Models;

namespace PostKid.App.ViewModels;

public sealed partial class KeyValueRowViewModel : ObservableObject
{
    private readonly KeyValueListViewModel _owner;

    public KeyValueRowViewModel(KeyValueListViewModel owner, KeyValueEntry? entry = null)
    {
        _owner = owner;
        if (entry is not null)
        {
            Key = entry.Key;
            Value = entry.Value;
            Enabled = entry.Enabled;
            IsFile = entry.IsFile;
            Description = entry.Description;
        }
    }

    [ObservableProperty]
    public partial string Key { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    public partial string Value { get; set; } = "";

    [ObservableProperty]
    public partial bool Enabled { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsText), nameof(FileName), nameof(TypeGlyph))]
    public partial bool IsFile { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial bool IsPlaceholder { get; set; }

    public bool AllowFiles => _owner.AllowFiles;
    public bool IsText => !IsFile;
    public string FileName => IsFile ? (string.IsNullOrEmpty(Value) ? "Choose a fileâ€¦" : Path.GetFileName(Value)) : "";
    public string TypeGlyph => IsFile ? "File" : "Text";
    public string KeyPlaceholder => _owner.KeyPlaceholder;
    public string ValuePlaceholder => _owner.ValuePlaceholder;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Key) && string.IsNullOrEmpty(Value);

    [RelayCommand]
    private void Remove() => _owner.Remove(this);

    [RelayCommand]
    private void ToggleType()
    {
        IsFile = !IsFile;
        Value = "";
    }

    [RelayCommand]
    private async Task PickFile()
    {
        var result = await FilePicker.Default.PickAsync();
        if (result is not null)
        {
            IsFile = true;
            Value = result.FullPath;
        }
    }

    public KeyValueEntry ToEntry() => new()
    {
        Key = Key,
        Value = Value,
        Enabled = Enabled,
        IsFile = IsFile,
        Description = Description,
    };

    internal void Apply(KeyValueEntry e)
    {
        if (Key != e.Key) Key = e.Key;
        if (Value != e.Value) Value = e.Value;
        if (Enabled != e.Enabled) Enabled = e.Enabled;
        if (IsFile != e.IsFile) IsFile = e.IsFile;
        Description = e.Description;
    }
}

/// <summary>
/// An editable key/value table (params, headers, variables...). It always keeps one empty
/// trailing row, so typing into it creates a new entry â€“ the familiar API-client grid.
/// </summary>
public sealed partial class KeyValueListViewModel : ObservableObject
{
    private bool _suppress;

    public KeyValueListViewModel(bool allowFiles = false, string keyPlaceholder = "Key", string valuePlaceholder = "Value")
    {
        AllowFiles = allowFiles;
        KeyPlaceholder = keyPlaceholder;
        ValuePlaceholder = valuePlaceholder;
        EnsureTrailingRow();
    }

    public ObservableCollection<KeyValueRowViewModel> Rows { get; } = [];
    public bool AllowFiles { get; }
    public string KeyPlaceholder { get; }
    public string ValuePlaceholder { get; }

    /// <summary>Raised when the user edits anything (not during <see cref="Load"/> / <see cref="Sync"/>).</summary>
    public event EventHandler? Changed;

    /// <summary>Number of enabled, non-empty rows (shown as a badge on section tabs).</summary>
    public int ActiveCount => Rows.Count(r => r.Enabled && !r.IsEmpty);

    public string CountBadge => ActiveCount > 0 ? ActiveCount.ToString() : "";

    public void Load(IEnumerable<KeyValueEntry> entries)
    {
        _suppress = true;
        try
        {
            foreach (var row in Rows)
                row.PropertyChanged -= OnRowChanged;
            Rows.Clear();
            foreach (var e in entries.Where(e => !e.IsEmpty))
                Add(new KeyValueRowViewModel(this, e));
            EnsureTrailingRow();
        }
        finally
        {
            _suppress = false;
        }
        RaiseCounts();
    }

    /// <summary>Updates rows in place (keeps focus/caret in the UI) to match <paramref name="entries"/>.</summary>
    public void Sync(IReadOnlyList<KeyValueEntry> entries)
    {
        _suppress = true;
        try
        {
            var data = Rows.Where(r => !r.IsPlaceholder).ToList();
            for (var i = 0; i < entries.Count; i++)
            {
                if (i < data.Count)
                    data[i].Apply(entries[i]);
                else
                    Rows.Insert(Math.Max(0, Rows.Count - 1), Hook(new KeyValueRowViewModel(this, entries[i])));
            }
            for (var i = data.Count - 1; i >= entries.Count; i--)
            {
                data[i].PropertyChanged -= OnRowChanged;
                Rows.Remove(data[i]);
            }
            EnsureTrailingRow();
        }
        finally
        {
            _suppress = false;
        }
        RaiseCounts();
    }

    public List<KeyValueEntry> ToEntries() => Rows.Where(r => !r.IsEmpty).Select(r => r.ToEntry()).ToList();

    public void Remove(KeyValueRowViewModel row)
    {
        if (row.IsPlaceholder)
            return;
        row.PropertyChanged -= OnRowChanged;
        Rows.Remove(row);
        EnsureTrailingRow();
        NotifyChanged();
    }

    private void Add(KeyValueRowViewModel row) => Rows.Add(Hook(row));

    private KeyValueRowViewModel Hook(KeyValueRowViewModel row)
    {
        row.PropertyChanged += OnRowChanged;
        return row;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(KeyValueRowViewModel.IsPlaceholder) or nameof(KeyValueRowViewModel.FileName)
            or nameof(KeyValueRowViewModel.IsText) or nameof(KeyValueRowViewModel.TypeGlyph))
            return;

        if (sender is KeyValueRowViewModel { IsPlaceholder: true } row && !row.IsEmpty)
            row.IsPlaceholder = false;

        EnsureTrailingRow();
        if (!_suppress)
            NotifyChanged();
    }

    private void EnsureTrailingRow()
    {
        if (Rows.Count == 0 || !Rows[^1].IsEmpty)
        {
            var wasSuppressed = _suppress;
            _suppress = true;
            Add(new KeyValueRowViewModel(this) { IsPlaceholder = true });
            _suppress = wasSuppressed;
        }
        else
        {
            Rows[^1].IsPlaceholder = true;
        }
    }

    private void NotifyChanged()
    {
        RaiseCounts();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CountBadge));
    }
}
