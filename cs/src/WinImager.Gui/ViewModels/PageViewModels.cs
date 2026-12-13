using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Models;

namespace WinImager.Gui.ViewModels;

// ---------- Tabellen ----------

public sealed class GridViewModel : ObservableObject
{
    public GridViewModel(GuiGrid def)
    {
        Definition = def;
        Rows.CollectionChanged += OnRowsChanged;
        AddRowCommand = new RelayCommand(() => { var r = NewRow(); Rows.Add(r); SelectedRow = r; });
        RemoveCommand = new RelayCommand(() => { if (SelectedRow != null) { var i = Rows.IndexOf(SelectedRow); Rows.Remove(SelectedRow); SelectedRow = Rows.Count == 0 ? null : Rows[Math.Min(i, Rows.Count - 1)]; } }, () => SelectedRow != null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => SelectedRow != null && Rows.IndexOf(SelectedRow) > 0);
        MoveDownCommand = new RelayCommand(() => Move(1), () => SelectedRow != null && Rows.IndexOf(SelectedRow) < Rows.Count - 1);
    }

    public GuiGrid Definition { get; }
    public string Title => Definition.Title;
    public string Description => Definition.Description;
    public ObservableCollection<GridRow> Rows { get; } = new();
    public ObservableCollection<ActionViewModel> ExtraActions { get; } = new();

    GridRow? _selected;
    public GridRow? SelectedRow
    {
        get => _selected;
        set { if (Set(ref _selected, value)) { ((RelayCommand)RemoveCommand).RaiseCanExecuteChanged(); ((RelayCommand)MoveUpCommand).RaiseCanExecuteChanged(); ((RelayCommand)MoveDownCommand).RaiseCanExecuteChanged(); } }
    }

    public ICommand AddRowCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public bool CanReorder => Definition.Id is "software" or "updates";

    /// <summary>Wird von der Ansicht gesetzt: schreibt eine gerade bearbeitete Zelle zurueck.</summary>
    public Action? CommitEdits { get; set; }

    public event Action? Changed;
    bool _loading;

    public GridRow NewRow()
    {
        var r = new GridRow();
        foreach (var c in Definition.Columns) { var d = GuiModel.GridDefault(Definition.Id, c.Name); if (d != null) r[c.Name] = d; }
        return r;
    }

    void Move(int delta)
    {
        if (SelectedRow == null) return;
        var i = Rows.IndexOf(SelectedRow); var j = i + delta;
        if (j < 0 || j >= Rows.Count) return;
        var keep = SelectedRow;
        Rows.Move(i, j);
        SelectedRow = keep;
    }

    void OnRowsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (GridRow r in e.NewItems) r.PropertyChanged += OnRowChanged;
        if (e.OldItems != null) foreach (GridRow r in e.OldItems) r.PropertyChanged -= OnRowChanged;
        if (!_loading) Changed?.Invoke();
        ((RelayCommand)MoveUpCommand).RaiseCanExecuteChanged(); ((RelayCommand)MoveDownCommand).RaiseCanExecuteChanged();
    }
    void OnRowChanged(object? s, PropertyChangedEventArgs e) { if (!_loading) Changed?.Invoke(); }

    public void Load(WinImagerConfig cfg)
    {
        _loading = true;
        try { Rows.Clear(); foreach (var r in ConfigMapper.ReadGrid(cfg, Definition)) Rows.Add(r); SelectedRow = null; }
        finally { _loading = false; }
    }

    public void Store(WinImagerConfig cfg)
    {
        CommitEdits?.Invoke();
        ConfigMapper.WriteGrid(cfg, Definition, Rows);
    }
}

// ---------- Abschnitte einer Seite (jeweils mit eigener DataTemplate in Views/Templates.xaml) ----------

/// <summary>Karte mit Feldern; mit Titel (und optionalem Symbol/Beschreibung) entsteht eine Kopfzeile.</summary>
public sealed record FieldsSection(IReadOnlyList<FieldViewModel> Fields, string? Title = null, string? Icon = null, string? Description = null);
public sealed record ActionsSection(IReadOnlyList<ActionViewModel> Actions, string? Title = null, string? Description = null);
/// <summary>Einklappbarer Bereich "Erweiterte Einstellungen" einer Seite.</summary>
public sealed class AdvancedSection : ObservableObject
{
    public AdvancedSection(IReadOnlyList<FieldViewModel> fields) { Fields = fields; }
    public IReadOnlyList<FieldViewModel> Fields { get; }
    public string Title => $"Erweiterte Einstellungen ({Fields.Count})";
    bool _open;
    public bool IsExpanded { get => _open; set { if (Set(ref _open, value)) OnPropertyChanged(nameof(ChevronIcon)); } }
    public string ChevronIcon => _open ? "ChevronDown" : "ChevronRight";
    ICommand? _toggle;
    public ICommand ToggleCommand => _toggle ??= new RelayCommand(() => IsExpanded = !IsExpanded);
}
public sealed record GridSection(GridViewModel Grid);
public sealed record NoticeSection(string Text);
public sealed record AppsSection(AppsViewModel Apps);
public sealed record DriverSourcesSection(DriversViewModel Drivers);
public sealed record DriverActionsSection(DriversViewModel Drivers);
public sealed record ApplySection(ApplyViewModel Apply);

public sealed class PageViewModel : ObservableObject
{
    public PageViewModel(GuiPage def) { Definition = def; }
    public GuiPage Definition { get; }
    public string Id => Definition.Id;
    public string Title => Definition.Title;
    public string Help => Definition.Help;
    public string Icon => Definition.Icon;
    /// <summary>Gruppenname fuer die Pfadangabe ueber dem Titel, z. B. "Quellen" statt "QUELLEN".</summary>
    public string GroupTitle => Group.Length == 0 ? "" : char.ToUpperInvariant(Group[0]) + Group.Substring(1).ToLowerInvariant();
    public string Group => Definition.Group;
    public List<FieldViewModel> Fields { get; } = new();
    public List<object> Sections { get; } = new();
}

public sealed class NavItemViewModel
{
    public NavItemViewModel(PageViewModel page) { Page = page; }
    public PageViewModel Page { get; }
    public string Title => Page.Title;
    public string Icon => Page.Icon;
    public string Group => Page.Group;
}
