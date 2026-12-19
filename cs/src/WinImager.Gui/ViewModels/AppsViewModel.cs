using System.Collections.ObjectModel;
using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Models;

namespace WinImager.Gui.ViewModels;

// ---------- Windows-Apps ----------

public sealed class AppItemViewModel : ObservableObject
{
    bool _checked;
    public AppItemViewModel(AppChoice c) { Candidate = c; }
    public AppChoice Candidate { get; }
    public string Label => Candidate.Label;
    public string Pattern => Candidate.Pattern;
    /// <summary>true = App bleibt im Image (wird installiert), false = App wird entfernt. Standard: alle Haken gesetzt.</summary>
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Changed?.Invoke(); } }
    public Action? Changed { get; set; }
    public void SetSilently(bool v) { _checked = v; OnPropertyChanged(nameof(IsChecked)); }
}

public sealed class AppsViewModel : ObservableObject
{
    string _extra = "";
    bool _loading;
    public AppsViewModel(Action inventoryRead, Action? knownList = null)
    {
        foreach (var c in Catalogs.AppCandidates) Items.Add(new AppItemViewModel(c) { Changed = RaiseChanged });
        // Haken = installieren. "Empfohlen": die typischen Fremd-/Spiele-Apps werden abgewaehlt (= entfernt), der Rest bleibt.
        TypicalCommand = new RelayCommand(() => { foreach (var i in Items) i.SetSilently(!Catalogs.RecommendedApps.Contains(i.Pattern)); RaiseChanged(); });
        InstallAllCommand = new RelayCommand(() => { foreach (var i in Items) i.SetSilently(true); Extra = ""; RaiseChanged(); });
        UninstallAllCommand = new RelayCommand(() => { foreach (var i in Items) i.SetSilently(false); RaiseChanged(); });
        InventoryCommand = new RelayCommand(inventoryRead);
        KnownListCommand = new RelayCommand(() => knownList?.Invoke());
    }

    public ObservableCollection<AppItemViewModel> Items { get; } = new();
    public string Extra { get => _extra; set { if (Set(ref _extra, value)) { RaiseChanged(); OnPropertyChanged(nameof(Summary)); } } }
    public ICommand TypicalCommand { get; }
    public ICommand InstallAllCommand { get; }
    public ICommand UninstallAllCommand { get; }
    public ICommand InventoryCommand { get; }
    public ICommand KnownListCommand { get; }
    public string Summary
    {
        get
        {
            int kept = Items.Count(i => i.IsChecked);
            int removed = Items.Count - kept + ConfigMapper.SplitLines(Extra).Length;
            return $"{kept} von {Items.Count} Apps werden installiert, {removed} werden entfernt";
        }
    }
    public event Action? Changed;
    void RaiseChanged() { OnPropertyChanged(nameof(Summary)); if (!_loading) Changed?.Invoke(); }

    public void Load(WinImagerConfig cfg)
    {
        _loading = true;
        try
        {
            var remove = cfg.Strings("apps.remove");
            var known = Items.Select(i => i.Pattern).ToHashSet();
            foreach (var i in Items) i.SetSilently(!remove.Contains(i.Pattern));   // Haken = installieren
            Extra = string.Join(Environment.NewLine, remove.Where(r => !known.Contains(r)));
        }
        finally { _loading = false; OnPropertyChanged(nameof(Summary)); }
    }

    public void Store(WinImagerConfig cfg)
    {
        var all = Items.Where(i => !i.IsChecked).Select(i => i.Pattern).OrderBy(x => x, StringComparer.Ordinal).Concat(ConfigMapper.SplitLines(Extra)).Distinct();
        cfg.SetStrings("apps.remove", all);
    }

    /// <summary>Aus dem Inventar vormerken: bekannte Kandidaten per Haken, sonst in die freie Liste.</summary>
    public void MarkForRemoval(IEnumerable<string> names)
    {
        var extra = ConfigMapper.SplitLines(Extra).ToList();
        foreach (var n in names)
        {
            var item = Items.FirstOrDefault(i => i.Pattern == n);
            if (item != null) item.IsChecked = false;
            else if (!extra.Contains(n)) extra.Add(n);
        }
        Extra = string.Join(Environment.NewLine, extra);
    }
}
