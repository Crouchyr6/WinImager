using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Models;
using WinImager.Gui.Services;

namespace WinImager.Gui.ViewModels;

/// <summary>Eine Treiberquelle als Kachel (ein-/ausschaltbar, Config drivers.vendors[]).</summary>
public sealed class DriverSourceViewModel : ObservableObject
{
    bool _enabled;
    public DriverSourceViewModel(DriverVendor v) { Vendor = v; }
    public DriverVendor Vendor { get; }
    public string Id => Vendor.Id;
    public string Name => Vendor.Name;
    public string Monogram => Vendor.Monogram;
    public string Description => Vendor.Description;
    public string ToggleName => Vendor.Name + " als Treiberquelle verwenden";
    /// <summary>Der manuelle Import steht immer zur Verfuegung (kein Eintrag in drivers.vendors, den Core akzeptieren wuerde).</summary>
    public bool CanToggle => Id != "Manual";
    public string ToggleText => CanToggle ? "Als Quelle verwenden" : "Immer verfügbar";
    public bool IsEnabled { get => _enabled; set { if (CanToggle && Set(ref _enabled, value)) Changed?.Invoke(); } }
    public Action? Changed { get; set; }
    public void SetSilently(bool v) { _enabled = v; OnPropertyChanged(nameof(IsEnabled)); }
}

/// <summary>Dialog-Daten "Paket importieren" (Datei oder Ordner, beliebiger Hersteller).</summary>
public sealed class ImportPackageViewModel : ObservableObject
{
    string _path = "", _modelId = "", _match = "", _vendor = "Manual";
    bool _isFolder;
    public ImportPackageViewModel(IDialogService dialogs, IReadOnlyList<string> vendorIds)
    {
        Vendors = vendorIds.ToList();
        BrowseCommand = new RelayCommand(() =>
        {
            var p = IsFolder ? dialogs.PickFolder("Bereits entpackten Treiberordner (mit .inf-Dateien) wählen")
                             : dialogs.OpenFile("Treiberpaket (*.cab;*.exe;*.msi;*.zip)|*.cab;*.exe;*.msi;*.zip|Alle Dateien (*.*)|*.*", "Treiberpaket wählen");
            if (!string.IsNullOrEmpty(p)) SourcePath = p;
        });
    }
    public List<string> Vendors { get; }
    public string SourcePath
    {
        get => _path;
        set { if (Set(ref _path, value) && string.IsNullOrWhiteSpace(_modelId)) { ModelId = Sanitize(IsFolder ? System.IO.Path.GetFileName(value.TrimEnd('\\', '/')) : System.IO.Path.GetFileNameWithoutExtension(value)); } }
    }
    public bool IsFolder { get => _isFolder; set { if (Set(ref _isFolder, value)) { OnPropertyChanged(nameof(IsFile)); SourcePath = ""; } } }
    public bool IsFile { get => !_isFolder; set => IsFolder = !value; }
    public string Vendor { get => _vendor; set => Set(ref _vendor, value); }
    public string ModelId { get => _modelId; set { if (Set(ref _modelId, value)) OnPropertyChanged(nameof(Error)); } }
    public string Match { get => _match; set => Set(ref _match, value); }
    public ICommand BrowseCommand { get; }
    public string ModelIdHint => "Ordnername/ID im Treiber-Stammordner (nur Buchstaben, Ziffern, . _ -)";

    public static string Sanitize(string s) => Regex.Replace(s ?? "", "[^A-Za-z0-9._-]", "-");
    public string Error
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SourcePath)) return "Quelle wählen.";
            if (!(IsFolder ? Directory.Exists(SourcePath) : File.Exists(SourcePath))) return "Quelle nicht gefunden.";
            if (string.IsNullOrWhiteSpace(ModelId) || Sanitize(ModelId) != ModelId) return "Modell-ID: nur Buchstaben, Ziffern, '.', '_' und '-'.";
            if (ConfigMapper.SplitLines(Match.Replace(',', '\n')).Length == 0) return "Erkennung (Modellname laut Gerät) angeben.";
            return "";
        }
    }
    public string[] MatchList => ConfigMapper.SplitLines(Match.Replace(',', '\n'));
}

/// <summary>Dialog-Daten der Modellsuche.</summary>
public sealed class ModelSearchViewModel : ObservableObject
{
    readonly IDriverService _svc;
    readonly Func<DriverContext> _ctx;
    DriverVendor? _vendor;
    string _query = "", _status = "";
    bool _busy;
    CancellationTokenSource? _cts;

    public ModelSearchViewModel(IDriverService svc, Func<DriverContext> ctx, IReadOnlyList<DriverVendor> vendors)
    {
        _svc = svc; _ctx = ctx; Vendors = vendors;
        _vendor = vendors.FirstOrDefault();
        SearchCommand = new AsyncCommand(SearchAsync, () => !_busy && _vendor != null);
    }

    public IReadOnlyList<DriverVendor> Vendors { get; }
    public DriverVendor? SelectedVendor { get => _vendor; set { if (Set(ref _vendor, value)) OnPropertyChanged(nameof(QueryHint)); } }
    public string Query { get => _query; set => Set(ref _query, value); }
    public string QueryHint => _vendor?.Id == "Catalog" ? "Hardware-ID, z. B. PCI\\VEN_8086&DEV_51F0" : "Modellname oder System-ID, z. B. \"Latitude 5350\" oder \"0CB5\"";
    public string StatusText { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }
    public ObservableCollection<DriverCatalogEntry> Results { get; } = new();
    public IReadOnlyList<DriverCatalogEntry> Selected { get; set; } = Array.Empty<DriverCatalogEntry>();
    public ICommand SearchCommand { get; }

    public void Cancel() => _cts?.Cancel();

    public async Task SearchAsync()
    {
        if (_vendor == null) return;
        IsBusy = true; StatusText = "Suche läuft ..."; Results.Clear();
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(m => StatusText = m);
            var list = await _svc.SearchModelsAsync(_ctx(), _vendor.Id, Query.Trim(), progress, _cts.Token);
            foreach (var e in list) Results.Add(e);
            StatusText = list.Count == 0 && StatusText == "Suche läuft ..." ? "Keine Treffer." : list.Count > 0 ? $"{list.Count} Treffer." : StatusText;
        }
        catch (OperationCanceledException) { StatusText = "Abgebrochen."; }
        catch (Exception ex) { StatusText = "Fehler: " + ex.Message; }
        finally { IsBusy = false; ((AsyncCommand)SearchCommand).RaiseCanExecuteChanged(); }
    }
}

public sealed class DriversViewModel : ObservableObject
{
    readonly IDriverService _svc;
    readonly IDialogService _dlg;
    readonly GridViewModel _grid;
    readonly Func<DriverContext> _ctx;
    readonly Action<string> _status;
    bool _loading;

    public DriversViewModel(IDriverService svc, IDialogService dlg, GridViewModel grid, Func<DriverContext> ctx, Action<string> status)
    {
        _svc = svc; _dlg = dlg; _grid = grid; _ctx = ctx; _status = status;
        foreach (var v in DriverVendors.All) Sources.Add(new DriverSourceViewModel(v) { Changed = () => { OnPropertyChanged(nameof(EnabledSummary)); if (!_loading) Changed?.Invoke(); } });

        DetectCommand = new AsyncCommand(DetectAsync);
        SearchCommand = new AsyncCommand(SearchAsync);
        ImportCommand = new AsyncCommand(ImportAsync);
        UpdateCommand = new AsyncCommand(UpdateAsync);
        ExportCommand = new AsyncCommand(ExportAsync);
        Actions = new[]
        {
            new ActionViewModel("Dieses Gerät erkennen", "Laptop", DetectCommand, true, "Hersteller und Modell des laufenden Geräts erkennen und das passende Paket laden"),
            new ActionViewModel("Modell suchen...", "MagnifyingGlass", SearchCommand, false, "Katalogsuche bei einem wählbaren Hersteller"),
            new ActionViewModel("Paket importieren...", "Download", ImportCommand, false, "Eigenes Paket (CAB/EXE/MSI/ZIP) oder entpackten Treiberordner importieren - beliebiger Hersteller"),
            new ActionViewModel("Pakete jetzt aktualisieren", "Reload", UpdateCommand, false, "Vorhandene Pakete mit neueren Versionen abgleichen"),
            new ActionViewModel("Treiber dieses Geräts exportieren", "Upload", ExportCommand, false, "Treiber des laufenden Rechners (Drittanbieter) als Paket exportieren"),
        };
    }

    public ObservableCollection<DriverSourceViewModel> Sources { get; } = new();
    public IReadOnlyList<ActionViewModel> Actions { get; }
    public ICommand DetectCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand ExportCommand { get; }
    public event Action? Changed;

    public string EnabledSummary { get { var n = Sources.Count(s => s.IsEnabled && s.CanToggle); var t = Sources.Count(s => s.CanToggle); return n == 0 ? "Keine Katalogquelle aktiv (manueller Import bleibt verfügbar)" : $"{n} von {t} Katalogquellen aktiv; manueller Import immer verfügbar"; } }
    public IReadOnlyList<string> EnabledVendors => Sources.Where(s => s.IsEnabled).Select(s => s.Id).ToList();

    // drivers.vendors[]: Liste der aktiven Quellen (Dell, HP, Lenovo, Microsoft, Catalog). Fehlt der Schluessel, sind alle aktiv (Core-Standard).
    // "Manual" ist immer aktiv und wird nicht gespeichert.
    public void Load(WinImagerConfig cfg)
    {
        _loading = true;
        try
        {
            var list = cfg.Has("drivers.vendors") ? VendorIds(cfg) : new[] { "Dell", "HP", "Lenovo", "Microsoft", "Catalog" };
            foreach (var s in Sources) s.SetSilently(!s.CanToggle || list.Contains(s.Id, StringComparer.OrdinalIgnoreCase));
        }
        finally { _loading = false; OnPropertyChanged(nameof(EnabledSummary)); }
    }

    static string[] VendorIds(WinImagerConfig cfg)
    {
        var res = new List<string>();
        foreach (var n in cfg.Arr("drivers.vendors"))
        {
            if (n is System.Text.Json.Nodes.JsonObject o)
            {
                if (o["enabled"] is { } en && !ConfigMapper.NodeBool(en)) continue;
                var id = ConfigMapper.NodeText(o["vendor"] ?? o["name"] ?? o["id"]);
                if (id.Length > 0) res.Add(id);
            }
            else { var id = ConfigMapper.NodeText(n); if (id.Length > 0) res.Add(id); }
        }
        return res.ToArray();
    }

    public void Store(WinImagerConfig cfg) => cfg.SetStrings("drivers.vendors", Sources.Where(s => s.IsEnabled && s.CanToggle).Select(s => s.Id));

    // ---------- Aufgaben ----------

    void Upsert(IReadOnlyList<DriverModelEntry>? models)
    {
        if (models == null) return;
        foreach (var m in models)
        {
            var row = _grid.Rows.FirstOrDefault(r => string.Equals(r["id"], m.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(r["vendor"], m.Vendor, StringComparison.OrdinalIgnoreCase));
            if (row == null) { row = _grid.NewRow(); _grid.Rows.Add(row); }
            row["vendor"] = m.Vendor; row["id"] = m.Id; row["match"] = string.Join(", ", m.Match); row["path"] = m.Path;
            row["dellSystemId"] = m.SystemId;
            if (m.Scope.Length > 0) row["scope"] = m.Scope;
        }
    }

    void Report(DriverTaskResult? res, string title)
    {
        if (res == null || !res.Ok) { _dlg.Show(res?.Message ?? "Die Aufgabe wurde ohne Ergebnis beendet (siehe Log).", title, MessageKind.Error); _status(title + ": nicht erfolgreich."); return; }
        Upsert(res.Models);
        var names = res.Models is { Count: > 0 } ? "\n\nPakete: " + string.Join(", ", res.Models.Select(m => m.Id)) : "";
        _dlg.Show(res.Message + names, title);
        _status(title + ": fertig.");
    }

    async Task DetectAsync()
    {
        const string title = "Dieses Gerät erkennen";
        var ctx = _ctx();
        Report(await _dlg.RunWithProgressAsync(title, (log, ct) => _svc.DetectThisDeviceAsync(ctx, log, ct)), title);
    }

    async Task SearchAsync()
    {
        var vendors = DriverVendors.All.Where(v => v.SupportsSearch && Sources.Any(s => s.Id == v.Id && s.IsEnabled)).ToList();
        if (vendors.Count == 0) { _dlg.Show("Bitte zuerst mindestens eine Treiberquelle mit Katalogsuche einschalten (Dell, HP, Lenovo, Microsoft Surface oder Update Catalog).", "Modell suchen", MessageKind.Warning); return; }
        var vm = new ModelSearchViewModel(_svc, _ctx, vendors);
        if (!_dlg.ShowModelSearch(vm) || vm.Selected.Count == 0) return;
        var ctx = _ctx(); var sel = vm.Selected;
        Report(await _dlg.RunWithProgressAsync($"{sel.Count} Paket(e) laden", (log, ct) => _svc.ImportCatalogEntriesAsync(ctx, sel, log, ct)), "Pakete laden");
    }

    async Task ImportAsync()
    {
        var vm = new ImportPackageViewModel(_dlg, DriverVendors.Ids);
        if (!_dlg.ShowImportPackage(vm)) return;
        var ctx = _ctx(); var path = vm.SourcePath; var vendor = vm.Vendor; var id = vm.ModelId; var match = vm.MatchList;
        Report(await _dlg.RunWithProgressAsync("Paket importieren", (log, ct) => _svc.ImportLocalAsync(ctx, path, vendor, id, match, log, ct)), "Paket importieren");
    }

    async Task UpdateAsync()
    {
        _grid.CommitEdits?.Invoke();
        var models = _grid.Rows.Where(r => !r.IsBlank("id")).Select(r => new DriverModelEntry(r["vendor"], r["id"], r["match"].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), r["path"], r["dellSystemId"], r["scope"])).ToList();
        var ctx = _ctx();
        Report(await _dlg.RunWithProgressAsync("Pakete aktualisieren", (log, ct) => _svc.UpdatePacksAsync(ctx, models, log, ct)), "Pakete aktualisieren");
    }

    async Task ExportAsync()
    {
        var a = _dlg.Ask("Exportiert die Treiber des LAUFENDEN Rechners (nur Treiber von Drittanbietern) als Paket für dieses Modell.\n\nNur sinnvoll, wenn das Modell in keinem Katalog steht. Fortfahren?", "Treiber exportieren");
        if (a != MessageResult.Yes) return;
        var ctx = _ctx();
        Report(await _dlg.RunWithProgressAsync("Treiber exportieren", (log, ct) => _svc.ExportThisDeviceAsync(ctx, log, ct)), "Treiber exportieren");
    }
}
