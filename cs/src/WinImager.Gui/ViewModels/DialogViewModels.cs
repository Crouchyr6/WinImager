using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using WinImager.Gui.Models;
using WinImager.Gui.Services;

namespace WinImager.Gui.ViewModels;

// ---------- Sprachen ----------

public sealed class LanguageItem : ObservableObject
{
    bool _selected;
    public LanguageItem(string tag, string text) { Tag = tag; Text = text; }
    public string Tag { get; }
    public string Text { get; }
    public bool IsSelected { get => _selected; set { if (Set(ref _selected, value)) Toggled?.Invoke(this); } }
    public Action<LanguageItem>? Toggled { get; set; }
    public void SetSilently(bool v) { _selected = v; OnPropertyChanged(nameof(IsSelected)); }
}

public sealed class FodItem : ObservableObject
{
    bool _checked;
    public FodItem(string name, bool isChecked) { Name = name; _checked = isChecked; }
    public string Name { get; }
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

public sealed record KeyboardChoice(string Text, string Value);

/// <summary>Dialog "Sprachen auswählen": Basissprache, Zusatzsprachen (Mehrfachauswahl per Haken), Tastatur, Zeitzone, Features on Demand.</summary>
public sealed class LanguageDialogViewModel : ObservableObject
{
    readonly IImageToolsService _tools;
    readonly Func<string> _sourcePath, _architecture;
    readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    string _baseTag, _keyboard, _timeZone, _filter = "", _sourceInfo;
    bool _busy;

    public LanguageDialogViewModel(IImageToolsService tools, Func<string> sourcePath, Func<string> architecture,
        string baseTag, IEnumerable<string> additional, string keyboard, string timeZone, IEnumerable<string> fods)
    {
        _tools = tools; _sourcePath = sourcePath; _architecture = architecture;
        _baseTag = baseTag; _keyboard = keyboard; _timeZone = timeZone;
        _sourceInfo = "Es wird eine Auswahl gängiger Sprachen angezeigt. Mit \"Aus ISO/Ordner einlesen\" werden nur Sprachen angeboten, die in Ihrer Languages-and-Optional-Features-Quelle wirklich vorhanden sind.";
        foreach (var a in additional) _selected.Add(a);

        var kbd = new List<KeyboardChoice>();
        foreach (var l in Catalogs.Languages)
            if (!kbd.Any(k => k.Value == l.Keyboard)) kbd.Add(new KeyboardChoice($"{l.Name}   [{l.Keyboard}]", l.Keyboard));
        if (keyboard.Length > 0 && !kbd.Any(k => k.Value == keyboard)) kbd.Insert(0, new KeyboardChoice($"Aktuell eingestellt   [{keyboard}]", keyboard));
        Keyboards = kbd;

        var tz = Catalogs.TimeZones().ToList();
        if (timeZone.Length > 0 && !tz.Any(z => z.Id == timeZone)) tz.Insert(0, new TimeZoneChoice(timeZone, $"Aktuell eingestellt   [{timeZone}]"));
        TimeZones = tz;

        var fodList = fods.ToList();
        foreach (var n in Catalogs.StandardFodNames.Concat(fodList).Distinct()) Fods.Add(new FodItem(n, fodList.Contains(n)));

        LanguagesView = CollectionViewSource.GetDefaultView(Languages);
        LanguagesView.Filter = o => _filter.Length == 0 || ((LanguageItem)o).Text.Contains(_filter, StringComparison.OrdinalIgnoreCase);
        Rebuild(null);
        ScanCommand = new AsyncCommand(ScanAsync, () => !_busy);
    }

    public IReadOnlyList<KeyboardChoice> Keyboards { get; }
    public IReadOnlyList<TimeZoneChoice> TimeZones { get; }
    public ObservableCollection<LanguageItem> BaseChoices { get; } = new();
    public ObservableCollection<LanguageItem> Languages { get; } = new();
    public ICollectionView LanguagesView { get; }
    public ObservableCollection<FodItem> Fods { get; } = new();
    public ICommand ScanCommand { get; }

    public string BaseTag { get => _baseTag; set => Set(ref _baseTag, value ?? ""); }
    public string KeyboardValue { get => _keyboard; set => Set(ref _keyboard, value ?? ""); }
    public string TimeZoneId { get => _timeZone; set => Set(ref _timeZone, value ?? ""); }
    public string Filter { get => _filter; set { if (Set(ref _filter, value ?? "")) LanguagesView.Refresh(); } }
    public string SourceInfo { get => _sourceInfo; private set => Set(ref _sourceInfo, value); }
    public string SelectedSummary => $"{_selected.Count} zusätzliche Sprache(n) gewählt";

    public IReadOnlyList<string> AdditionalResult => _selected.Where(t => !t.Equals(BaseTag, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x, StringComparer.Ordinal).ToList();
    public IReadOnlyList<string> FodResult => Fods.Where(f => f.IsChecked).Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal).ToList();

    void Rebuild(IReadOnlyList<string>? available)
    {
        var keepBase = _baseTag;
        var cat = Catalogs.Languages;
        var tags = new List<string>();
        if (available is { Count: > 0 }) tags.AddRange(available);
        else tags.AddRange(cat.Select(c => c.Tag));
        foreach (var t in _selected.Append(_baseTag)) if (t.Length > 0 && !tags.Contains(t, StringComparer.OrdinalIgnoreCase)) tags.Add(t);
        if (available is { Count: > 0 }) tags.Sort(StringComparer.OrdinalIgnoreCase);

        string TextOf(string t) { var c = cat.FirstOrDefault(x => x.Tag.Equals(t, StringComparison.OrdinalIgnoreCase)); return c?.Text ?? $"{t}   [{t}]"; }

        Languages.Clear(); BaseChoices.Clear();
        foreach (var t in tags)
        {
            var li = new LanguageItem(t, TextOf(t)) { Toggled = i => { if (i.IsSelected) _selected.Add(i.Tag); else _selected.Remove(i.Tag); OnPropertyChanged(nameof(SelectedSummary)); } };
            li.SetSilently(_selected.Contains(t));
            Languages.Add(li);
            BaseChoices.Add(new LanguageItem(t, li.Text));
        }
        _baseTag = keepBase; OnPropertyChanged(nameof(BaseTag));   // ComboBox hat beim Leeren null zurueckgeschrieben
        OnPropertyChanged(nameof(SelectedSummary));
    }

    public string? ErrorMessage { get; private set; }

    async Task ScanAsync()
    {
        _busy = true; ErrorMessage = null;
        try
        {
            var path = _sourcePath();
            if (string.IsNullOrWhiteSpace(path) || !(File.Exists(path) || Directory.Exists(path)))
            { SourceInfo = "Die Languages-and-Optional-Features-Quelle ist nicht gefunden. Bitte zuerst den Pfad auf der Seite Sprachen setzen. Pfad: " + path; return; }
            SourceInfo = "Quelle wird gelesen ...";
            var r = await _tools.ScanLanguageSourceAsync(path, _architecture(), CancellationToken.None);
            if (r.Languages.Count == 0) { SourceInfo = "In der Quelle wurden keine Sprachpakete gefunden (erwartet: Microsoft-Windows-Client-Language-Pack_x64_<sprache>.cab)."; return; }
            Rebuild(r.Languages);
            foreach (var f in r.Fods) if (!Fods.Any(x => x.Name == f)) Fods.Add(new FodItem(f, false));
            SourceInfo = $"Quelle gelesen: {r.Languages.Count} Sprachpakete gefunden. Nur diese werden angeboten.";
        }
        catch (Exception ex) { SourceInfo = "Quelle konnte nicht gelesen werden: " + ex.Message; }
        finally { _busy = false; ((AsyncCommand)ScanCommand).RaiseCanExecuteChanged(); }
    }
}

// ---------- Inventar ----------

public sealed record InventoryRow(string Name, string Text, bool CanSelect);

public sealed class InventoryViewModel : ObservableObject
{
    string _filter = "";
    public InventoryViewModel(ImageInventory inv, Action<IEnumerable<string>> markApps, Action<string, string, IEnumerable<string>> moveToLines)
    {
        Edition = inv.Edition;
        AppRows = inv.Apps.Select(a => new InventoryRow(a.Name, a.Protected ? $"{a.Name}   (geschützt)" : a.Name, !a.Protected)).ToList();
        FeatureRows = inv.Features.Select(f => new InventoryRow(f.Name, $"{f.Name}   [{f.State}]", true)).ToList();
        CapabilityRows = inv.Capabilities.Select(f => new InventoryRow(f.Name, $"{f.Name}   [{f.State}]", true)).ToList();
        AppsView = Make(AppRows); FeaturesView = Make(FeatureRows); CapabilitiesView = Make(CapabilityRows);

        static IEnumerable<string> Names(object? p) => (p as IList ?? new List<object>()).Cast<InventoryRow>().Select(r => r.Name).ToList();
        MarkAppsCommand = new RelayCommand(p => markApps(Names(p)));
        EnableFeaturesCommand = new RelayCommand(p => moveToLines("features.enable", "features.disable", Names(p)));
        DisableFeaturesCommand = new RelayCommand(p => moveToLines("features.disable", "features.enable", Names(p)));
        RemoveCapabilitiesCommand = new RelayCommand(p => moveToLines("capabilities.remove", "capabilities.add", Names(p)));
        AddCapabilitiesCommand = new RelayCommand(p => moveToLines("capabilities.add", "capabilities.remove", Names(p)));
    }

    ICollectionView Make(IReadOnlyList<InventoryRow> rows)
    {
        var v = CollectionViewSource.GetDefaultView(rows);
        v.Filter = o => _filter.Length == 0 || ((InventoryRow)o).Text.Contains(_filter, StringComparison.OrdinalIgnoreCase);
        return v;
    }

    public string Edition { get; }
    public string Title => "Inventar: " + Edition;
    public IReadOnlyList<InventoryRow> AppRows { get; }
    public IReadOnlyList<InventoryRow> FeatureRows { get; }
    public IReadOnlyList<InventoryRow> CapabilityRows { get; }
    public ICollectionView AppsView { get; }
    public ICollectionView FeaturesView { get; }
    public ICollectionView CapabilitiesView { get; }
    public string AppsHeader => $"Apps ({AppRows.Count})";
    public string FeaturesHeader => $"Features ({FeatureRows.Count})";
    public string CapabilitiesHeader => $"Funktionen ({CapabilityRows.Count})";
    public string Filter { get => _filter; set { if (Set(ref _filter, value ?? "")) { AppsView.Refresh(); FeaturesView.Refresh(); CapabilitiesView.Refresh(); } } }
    public ICommand MarkAppsCommand { get; }
    public ICommand EnableFeaturesCommand { get; }
    public ICommand DisableFeaturesCommand { get; }
    public ICommand RemoveCapabilitiesCommand { get; }
    public ICommand AddCapabilitiesCommand { get; }
}
