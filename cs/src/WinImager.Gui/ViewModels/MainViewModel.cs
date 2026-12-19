using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Models;
using WinImager.Gui.Services;

namespace WinImager.Gui.ViewModels;

/// <summary>Eintrag der Suche: ein Feld (direkt bearbeitbar) oder ein Verweis auf eine Seite.</summary>
public sealed class SearchResultViewModel
{
    public SearchResultViewModel(string title, string pageTitle, FieldViewModel? field, ICommand go) { Title = title; PageTitle = pageTitle; Field = field; GoCommand = go; }
    public string Title { get; }
    public string PageTitle { get; }
    public FieldViewModel? Field { get; }
    public ICommand GoCommand { get; }
    public string GoName => "Zur Seite " + PageTitle;
}

public sealed class SearchViewModel : ObservableObject
{
    string _query = "";
    public string Query { get => _query; set { if (Set(ref _query, value)) { OnPropertyChanged(nameof(Header)); } } }
    public ObservableCollection<SearchResultViewModel> Results { get; } = new();
    public string Header => Results.Count == 0 ? $"Keine Treffer für \"{_query}\"" : $"{Results.Count} Treffer für \"{_query}\"";
    public void Refresh() => OnPropertyChanged(nameof(Header));
}

/// <summary>Hauptmodell: Seiten aus dem Datenmodell, Konfiguration laden/speichern, Suche, Navigation, Status.</summary>
public sealed class MainViewModel : ObservableObject
{
    readonly IConfigService _cfgSvc;
    readonly IImageToolsService _tools;
    readonly IDialogService _dlg;
    readonly ThemeService _theme;
    readonly Dictionary<string, FieldViewModel> _fields = new();
    readonly Dictionary<string, GridViewModel> _grids = new();
    readonly SearchViewModel _search = new();
    WinImagerConfig _baseline;
    bool _loading, _dirty, _navCompact;
    string _configPath, _status = "Bereit. Die Konfiguration enthält keine Zugangsdaten.";
    string _searchText = "";
    NavItemViewModel? _selectedNav;
    object? _current;
    ThemeOption _themeOption;

    public MainViewModel(IConfigService cfgSvc, IDriverService drivers, IImageToolsService tools, IDialogService dlg, ThemeService theme, string? initialPath)
    {
        _cfgSvc = cfgSvc; _tools = tools; _dlg = dlg; _theme = theme;
        _configPath = string.IsNullOrWhiteSpace(initialPath) ? cfgSvc.DefaultPresetPath : Path.GetFullPath(initialPath);
        _baseline = cfgSvc.CreateDefault();
        _themeOption = theme.Options.First(o => o.Key == theme.Preference);
        AsyncCommand.ErrorHandler = ex => _dlg.Show("Unerwarteter Fehler:\n\n" + ex.Message, "WinImager ISO Builder", MessageKind.Error);

        Apply = new ApplyViewModel(dlg, cfgSvc, () => GetValidConfig(), s => Status = s);
        Apply.OfferAdkInstall = () => _ = InstallAdkAsync(true);
        Apply.IsRunningChanged += _ => OnPropertyChanged(nameof(IsBuildRunning));
        Apply.SmokeAfterBuildChanged += v => { if (Field("smokeTest.enabled") is BoolFieldViewModel b) b.Value = v; };
        Apps = new AppsViewModel(() => _ = ReadInventoryAsync(), ShowKnownInventory);
        Apps.Changed += MarkDirty;

        foreach (var g in GuiModel.Grids.Values)
        {
            var gv = new GridViewModel(g);
            gv.Changed += MarkDirty;
            _grids[g.Id] = gv;
        }
        Drivers = new DriversViewModel(drivers, dlg, _grids["drivers"], DriverContextNow, s => Status = s);
        Drivers.Changed += MarkDirty;

        BuildPages();
        if (Field("smokeTest.enabled") is { } smoke) smoke.UserChanged += f => Apply.SetSmokeSilently(f.Text == "true");
        NavView = CollectionViewSource.GetDefaultView(NavItems);
        NavView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItemViewModel.Group)));

        NewCommand = new RelayCommand(NewPreset);
        OpenCommand = new RelayCommand(OpenPreset);
        SaveCommand = new RelayCommand(() => Save(_configPath));
        SaveAsCommand = new RelayCommand(SaveAs);
        ValidateCommand = new RelayCommand(Validate);
        ToggleNavCommand = new RelayCommand(() => NavCompact = !NavCompact);
        ClearSearchCommand = new RelayCommand(() => SearchText = "", () => SearchText.Length > 0);

        LoadConfig(SafeLoad(_configPath), _configPath);
        SelectedNav = NavItems.First();
    }

    // ---------- Oeffentliche Eigenschaften ----------

    public ObservableCollection<PageViewModel> Pages { get; } = new();
    public ObservableCollection<NavItemViewModel> NavItems { get; } = new();
    public ICollectionView NavView { get; }
    public ApplyViewModel Apply { get; }
    public AppsViewModel Apps { get; }
    public DriversViewModel Drivers { get; }
    public IReadOnlyList<ThemeOption> ThemeOptions => _theme.Options;
    public ThemeOption SelectedTheme { get => _themeOption; set { if (value != null && Set(ref _themeOption, value)) _theme.SetPreference(value.Key); } }

    public ICommand NewCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand ValidateCommand { get; }
    public ICommand ToggleNavCommand { get; }
    public ICommand ClearSearchCommand { get; }

    public bool IsBuildRunning => Apply.IsRunning;
    public bool IsAdministrator { get; } = AppPaths.IsAdministrator();
    public string AdminText => IsAdministrator ? "Administrator" : "Kein Administrator";
    public string ConfigPath => _configPath;
    public string PresetName => Path.GetFileName(_configPath);
    public bool IsDirty { get => _dirty; private set { if (Set(ref _dirty, value)) { OnPropertyChanged(nameof(WindowTitle)); OnPropertyChanged(nameof(PresetLabel)); } } }
    public string PresetLabel => PresetName + (IsDirty ? " *" : "");
    /// <summary>Version samt Commit (aus der Pipeline), damit sofort erkennbar ist, welcher Stand laeuft.</summary>
    public static string BuildVersion
    {
        get
        {
            var v = (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(MainViewModel).Assembly)
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?";
            var plus = v.IndexOf('+');
            return plus >= 0 && v.Length >= plus + 8 ? v[..plus] + " (" + v.Substring(plus + 1, 7) + ")" : v;
        }
    }

    public string WindowTitle => "WinImager ISO Builder " + BuildVersion + " - " + PresetLabel;
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool NavCompact { get => _navCompact; set { if (Set(ref _navCompact, value)) { OnPropertyChanged(nameof(NavWidth)); } } }
    public double NavWidth => _navCompact ? 60 : 256;
    public object? Current { get => _current; private set => Set(ref _current, value); }

    public NavItemViewModel? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (value == null) return;
            var changed = Set(ref _selectedNav, value);
            if (_searchText.Length > 0) SearchText = "";            // setzt Current auf die gewaehlte Seite
            else if (changed || Current != value.Page) Current = value.Page;
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            ((RelayCommand)ClearSearchCommand).RaiseCanExecuteChanged();
            if (_searchText.Trim().Length == 0) { Current = _selectedNav?.Page; return; }
            RunSearch();
            Current = _search;
        }
    }

    // ---------- Seiten aus dem Datenmodell ----------

    static void AddFields(PageViewModel page)
    {
        var basic = page.Fields.Where(f => !GuiModel.IsAdvanced(f.Path)).ToList();
        var adv = page.Fields.Where(f => GuiModel.IsAdvanced(f.Path)).ToList();
        var cards = page.Definition.Cards;
        if (cards != null)
        {
            // Felder nach Karten gruppieren; was keiner Karte zugeordnet ist, kommt in eine Karte ohne Kopfzeile am Ende
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cards)
            {
                var inCard = c.Paths.Select(p => basic.FirstOrDefault(f => string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase)))
                                    .Where(f => f != null).Select(f => f!).ToList();
                foreach (var f in inCard) used.Add(f.Path);
                if (inCard.Count > 0) page.Sections.Add(new FieldsSection(inCard, c.Title, c.Icon, c.Description));
            }
            var rest = basic.Where(f => !used.Contains(f.Path)).ToList();
            if (rest.Count > 0) page.Sections.Add(new FieldsSection(rest));
        }
        else if (basic.Count > 0) page.Sections.Add(new FieldsSection(basic));
        if (adv.Count > 0) page.Sections.Add(new AdvancedSection(adv));
    }

    void BuildPages()
    {
        foreach (var def in GuiModel.Pages)
        {
            var page = new PageViewModel(def);
            foreach (var f in def.Fields)
            {
                var fv = FieldFactory.Create(f, def.Title, _dlg);
                fv.UserChanged += _ => MarkDirty();
                page.Fields.Add(fv); _fields[f.Path] = fv;
            }

            var pre = new List<ActionViewModel>();
            switch (def.Id)
            {
                case "source":
                    pre.Add(new ActionViewModel("Nach Programm-Updates suchen", "Update", new AsyncCommand(() => CheckForUpdatesAsync(true)), false, "Prüft auf GitHub, ob eine neuere Version von WinImager vorliegt"));
                    pre.Add(new ActionViewModel("ADK / WinPE-Add-on installieren...", "Download", new AsyncCommand(() => InstallAdkAsync(false)), false, "Prüft, ob das Windows ADK und das WinPE-Add-on vorhanden sind, und installiert Fehlendes über winget"));
                    pre.Add(new ActionViewModel("ISOs jetzt automatisch erkennen", "MagnifyingGlass", new AsyncCommand(() => DetectIsosAsync(false)), true, "Sucht die Windows- und die Sprach-/FoD-ISO in den Suchordnern und trägt die Pfade ein"));
                    break;
                case "languages":
                    pre.Add(new ActionViewModel("Sprachen auswählen...", "Globe", new RelayCommand(ShowLanguageDialog), true, "Basissprache, Zusatzsprachen, Tastatur, Zeitzone und Features per Liste wählen"));
                    break;
                case "iso":
                case "apply":
                    pre.Add(new ActionViewModel("ISO auf USB-Stick schreiben...", "Upload", new AsyncCommand(WriteUsbAsync), def.Id == "apply",
                        "Macht einen USB-Stick mit der fertigen ISO startfähig (UEFI und BIOS). Alle Daten auf dem Stick werden gelöscht."));
                    break;
                case "shell":
                    pre.Add(new ActionViewModel("Standard-Apps von diesem PC exportieren...", "Upload", new AsyncCommand(ExportDefaultAppsAsync), false, "Exportiert die Standard-App-Zuordnungen dieses PCs (DISM) und trägt die Datei ein"));
                    break;
            }
            if (pre.Count > 0) page.Sections.Add(new ActionsSection(pre));

            switch (def.Kind)
            {
                case PageKind.Apps:
                    page.Sections.Add(new AppsSection(Apps));
                    break;
                case PageKind.Apply:
                    page.Sections.Add(new ApplySection(Apply));
                    break;
                case PageKind.Drivers:
                    page.Sections.Add(new DriverSourcesSection(Drivers));
                    page.Sections.Add(new DriverActionsSection(Drivers));
                    AddFields(page);
                    page.Sections.Add(new GridSection(_grids["drivers"]));
                    break;
                default:
                    AddFields(page);
                    if (def.GridId != null)
                    {
                        var gv = _grids[def.GridId];
                        if (def.GridId == "software") AddSoftwareActions(gv);
                        page.Sections.Add(new GridSection(gv));
                    }
                    if (def.Inventory)
                        page.Sections.Add(new ActionsSection(new[] { new ActionViewModel("Inventar aus ISO lesen...", "ListBullet", new AsyncCommand(ReadInventoryAsync), false, "Liest Apps, Features und Funktionen aus der ISO und bietet sie zur Auswahl an"), new ActionViewModel("Aus mitgelieferter Liste wählen...", "ListBullet", new RelayCommand(ShowKnownInventory), false, "Sofort auswählen, ohne die ISO zu lesen") }));
                    break;
            }
            Pages.Add(page);
            NavItems.Add(new NavItemViewModel(page));
        }
    }

    void AddSoftwareActions(GridViewModel gv)
    {
        gv.ExtraActions.Add(new ActionViewModel("Programm hinzufügen...", "Plus", new RelayCommand(() =>
        {
            var f = _dlg.OpenFile("Installer (*.exe;*.msi;*.ps1;*.cmd;*.bat)|*.exe;*.msi;*.ps1;*.cmd;*.bat", "Installer wählen");
            if (f == null) return;
            var type = Catalogs.SoftwareTypeFromPath(f) ?? "exe";
            var r = gv.NewRow();
            r["name"] = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(f), "[^A-Za-z0-9 ._-]", "-");
            r["installer"] = f; r["type"] = type; r["args"] = type == "exe" ? "/S" : "";
            gv.Rows.Add(r); gv.SelectedRow = r;
        })));
        gv.ExtraActions.Add(new ActionViewModel("Zusatzdatei zur Auswahl hinzufügen...", "FilePlus", new RelayCommand(() =>
        {
            if (gv.SelectedRow == null) { _dlg.Show("Bitte zuerst eine Zeile in der Tabelle auswählen.", "Programme", MessageKind.Warning); return; }
            var files = _dlg.OpenFiles("Alle Dateien (*.*)|*.*", "Zusatzdateien wählen");
            if (files == null || files.Length == 0) return;
            var cur = gv.SelectedRow["files"].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            gv.SelectedRow["files"] = string.Join("; ", cur.Concat(files));
        })));
    }

    public FieldViewModel? Field(string path) => _fields.TryGetValue(path, out var f) ? f : null;
    string FieldText(string path) => Field(path)?.Text ?? "";

    DriverContext DriverContextNow()
    {
        var os = FieldText("drivers.dell.osCode"); if (os.Length == 0) os = "Windows11";
        var logRoot = AppPaths.Resolve(FieldText("paths.logDir"));
        var urls = new[] { "dell", "hp", "lenovo", "updateCatalog", "surfacePacks" }
            .ToDictionary(k => k, k => _baseline.Str("drivers.vendorCatalogUrls." + k)).Where(kv => kv.Value.Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        return new DriverContext(AppPaths.Resolve(FieldText("drivers.root")), os, Drivers.EnabledVendors, logRoot, urls, AppPaths.Root);
    }

    // ---------- Konfiguration ----------

    WinImagerConfig SafeLoad(string path)
    {
        try { var c = _cfgSvc.Load(path); if (ConfigValidator.NotAConfigReason(c.Root) is { } why) throw new InvalidDataException(why); return c; }
        catch (Exception ex)
        {
            _dlg.Show($"Die Konfiguration konnte nicht gelesen werden:\n{path}\n\n{ex.Message}\n\nEs werden die Standardwerte verwendet.", "Konfiguration", MessageKind.Error);
            return _cfgSvc.CreateDefault();
        }
    }

    void LoadConfig(WinImagerConfig cfg, string path)
    {
        _loading = true;
        try
        {
            _baseline = cfg; _configPath = path;
            foreach (var f in _fields.Values) f.Load(cfg);
            foreach (var g in _grids.Values) g.Load(cfg);
            Apps.Load(cfg); Drivers.Load(cfg);
            Apply.SetSmokeSilently(FieldText("smokeTest.enabled") == "true");
        }
        finally { _loading = false; }
        IsDirty = false;
        LastPresetStore.Write(AppPaths.StateFile, path);
        OnPropertyChanged(nameof(ConfigPath)); OnPropertyChanged(nameof(PresetName)); OnPropertyChanged(nameof(PresetLabel)); OnPropertyChanged(nameof(WindowTitle));
    }

    void MarkDirty() { if (!_loading) IsDirty = true; }

    public WinImagerConfig BuildConfig()
    {
        var cfg = ConfigMapper.Clone(_baseline);       // nicht editierbare Teile bleiben erhalten
        foreach (var f in _fields.Values) f.Store(cfg);
        foreach (var g in _grids.Values) g.Store(cfg);
        Apps.Store(cfg); Drivers.Store(cfg);
        return cfg;
    }

    /// <summary>Konfiguration aus der Oberflaeche; bei Fehlern Meldung und null.</summary>
    public WinImagerConfig? GetValidConfig(bool showSuccess = false)
    {
        var cfg = BuildConfig();
        var errors = new List<string>();
        errors.AddRange(_fields.Values.OfType<TextFieldViewModel>().Where(f => f.HasError).Select(f => $"{f.Label}: {f.Error}"));
        errors.AddRange(_cfgSvc.Validate(cfg));
        if (errors.Count > 0)
        {
            var shown = errors.Distinct().ToList();
            var more = shown.Count > 12 ? $"\n\n... und {shown.Count - 12} weitere Hinweise. Bitte zuerst die Seite \"Quelle\" ausfüllen (ISO, Edition, Sprach-ISO)." : "";
            _dlg.Show("Bitte korrigieren:\n\n- " + string.Join("\n- ", shown.Take(12)) + more, "Konfiguration ungültig", MessageKind.Warning);
            Status = $"Konfiguration ungültig ({errors.Count} Hinweis(e)).";
            return null;
        }
        if (showSuccess) { _dlg.Show("Die Konfiguration ist gültig.", "Konfiguration prüfen"); Status = "Konfiguration ist gültig."; }
        return cfg;
    }

    void Validate() => GetValidConfig(true);

    bool ConfirmDiscard()
    {
        if (!IsDirty) return true;
        var r = _dlg.Ask($"Das Preset \"{PresetName}\" hat ungespeicherte Änderungen. Jetzt speichern?", "Ungespeicherte Änderungen", MessageButtons.YesNoCancel, MessageKind.Warning);
        if (r == MessageResult.Cancel || r == MessageResult.None) return false;
        if (r == MessageResult.Yes) return Save(_configPath);
        return true;
    }

    void NewPreset()
    {
        if (!ConfirmDiscard()) return;
        LoadConfig(_cfgSvc.CreateDefault(), Path.Combine(_cfgSvc.PresetDirectory, "neu.config.json"));
        IsDirty = true;
        Status = "Neues Preset mit Standardwerten. Mit \"Speichern unter\" ablegen.";
    }

    void OpenPreset()
    {
        if (!ConfirmDiscard()) return;
        var f = _dlg.OpenFile("Konfiguration (*.json)|*.json", "Preset öffnen", Directory.Exists(_cfgSvc.PresetDirectory) ? _cfgSvc.PresetDirectory : null);
        if (f == null) return;
        WinImagerConfig cfg;
        try
        {
            cfg = _cfgSvc.Load(f);
            if (ConfigValidator.NotAConfigReason(cfg.Root) is { } why) throw new InvalidDataException(why);
        }
        catch (Exception ex)
        {
            // Aktuelle Einstellungen bleiben unverändert; der Pfad wird nicht übernommen (sonst würde Speichern die Datei überschreiben).
            _dlg.Show($"Die Datei konnte nicht als Preset geöffnet werden:\n{f}\n\n{ex.Message}", "Preset öffnen", MessageKind.Warning);
            return;
        }
        LoadConfig(cfg, f);
        Status = "Preset geladen: " + f;
    }

    bool Save(string path)
    {
        try
        {
            var cfg = BuildConfig();
            _cfgSvc.Save(cfg, path);
            _baseline = cfg; _configPath = path;
            IsDirty = false;
            LastPresetStore.Write(AppPaths.StateFile, path);
            OnPropertyChanged(nameof(ConfigPath)); OnPropertyChanged(nameof(PresetName)); OnPropertyChanged(nameof(PresetLabel)); OnPropertyChanged(nameof(WindowTitle));
            Status = "Gespeichert: " + path;
            return true;
        }
        catch (Exception ex)
        {
            _dlg.Show("Speichern fehlgeschlagen:\n\n" + ex.Message, "Speichern", MessageKind.Error);
            return false;
        }
    }

    void SaveAs()
    {
        var f = _dlg.SaveFile("Konfiguration (*.json)|*.json", PresetName, Directory.Exists(_cfgSvc.PresetDirectory) ? _cfgSvc.PresetDirectory : null);
        if (f != null) Save(f);
    }

    /// <summary>Fenster schliessen erlaubt? (laufender Build, ungespeicherte Aenderungen)</summary>
    bool _closeConfirmed;
    public bool CanClose()
    {
        if (_closeConfirmed) return true;
        if (Apply.Busy &&
            _dlg.Ask("Ein Build läuft noch. Fenster trotzdem schließen? (Der Build läuft im Hintergrund weiter.)", "Beenden", MessageButtons.YesNo, MessageKind.Warning) != MessageResult.Yes) return false;
        return ConfirmDiscard();
    }

    // ---------- ISO-Erkennung, Inventar, Sprachen, Export ----------

    public async Task DetectIsosAsync(bool silent)
    {
        if (Apply.IsRunning) { if (!silent) _dlg.Show("Es läuft bereits ein Vorgang.", "ISO-Erkennung", MessageKind.Warning); return; }
        try
        {
            _dlg.SetBusy(true);
            var res = await _tools.DetectIsosAsync(BuildConfig(), CancellationToken.None);
            var msgs = new List<string>();
            if (res.WindowsIso != null && Field("source.isoPath") is { } w) { w.Text = res.WindowsIso; }
            if (res.LanguageIso != null && Field("languages.lpFodIsoPath") is { } l) { l.Text = res.LanguageIso; }
            msgs.AddRange(res.Messages);
            var text = string.Join("\n", msgs.Concat(res.Warnings.Select(x => "Hinweis: " + x)));
            if (text.Length == 0) text = "Keine ISOs gefunden.";
            if (silent) Status = "ISO-Erkennung: " + (msgs.Count > 0 ? string.Join(" | ", msgs) : "keine ISOs gefunden");
            else _dlg.Show(text, "ISO-Erkennung", msgs.Count > 0 ? MessageKind.Info : MessageKind.Warning);
            if (msgs.Count > 0) MarkDirty();
        }
        catch (Exception ex)
        {
            var t = "ISO-Erkennung fehlgeschlagen: " + ex.Message;
            if (silent) Status = t; else _dlg.Show(t, "ISO-Erkennung", MessageKind.Error);
        }
        finally { _dlg.SetBusy(false); }
    }

    /// <summary>Beim Start: nur wenn source.autoDetect eingeschaltet ist.</summary>
    public Task DetectAtStartAsync() => _fields.TryGetValue("source.autoDetect", out var f) && f.Text == "true" ? DetectIsosAsync(true) : Task.CompletedTask;

    /// <summary>Fehlendes Windows ADK und WinPE-Add-on über winget installieren (nach Rückfrage); Erfolg zählt nur, wenn die erneute Erkennung beides findet.</summary>
    public async Task InstallAdkAsync(bool offered)
    {
        if (Apply.IsRunning) { _dlg.Show("Es läuft bereits ein Vorgang.", "ADK installieren", MessageKind.Warning); return; }
        var root = FieldText("paths.adkRoot").Trim();
        if (root.Length == 0) root = "auto";
        var before = AdkInstaller.Detect(root);
        if (before.Complete) { _dlg.Show("Windows ADK und WinPE-Add-on sind bereits installiert.", "ADK installieren", MessageKind.Info); return; }
        var missing = string.Join(" und ", new[] { before.AdkFound ? null : "Windows ADK (Deployment Tools)", before.PeAddonFound ? null : "WinPE-Add-on" }.Where(x => x != null));
        var q = $"Es fehlt: {missing}.\n\nJetzt über winget installieren? Das lädt mehrere GB aus dem Internet und kann einige Minuten dauern. Die Installation läuft mit den Rechten dieses Programms (Administrator).";
        if (_dlg.Ask(q, "ADK installieren") != MessageResult.Yes) return;
        try
        {
            var res = await _dlg.RunWithProgressAsync("ADK installieren", (log, ct) =>
                AdkInstaller.InstallAsync(before, AdkInstaller.RunWingetAsync, () => AdkInstaller.Detect(root), log, ct));
            if (res.After.Complete) { _dlg.Show("Windows ADK und WinPE-Add-on sind jetzt installiert. Bitte \"Voraussetzungen prüfen\" erneut ausführen.", "ADK installieren", MessageKind.Info); return; }
            var still = string.Join(" und ", new[] { res.After.AdkFound ? null : "Windows ADK", res.After.PeAddonFound ? null : "WinPE-Add-on" }.Where(x => x != null));
            var open = _dlg.Ask($"Die Installation über winget hat nicht alles geliefert (es fehlt noch: {still}). Die winget-Pakete des ADK sind zeitweise fehlerhaft.\n\nDie offizielle Download-Seite von Microsoft jetzt öffnen und manuell installieren?", "ADK installieren", MessageButtons.YesNo, MessageKind.Warning);
            if (open == MessageResult.Yes) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AdkInstaller.HelpUrl) { UseShellExecute = true }); } catch { } }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _dlg.Show("ADK-Installation fehlgeschlagen:\n\n" + ex.Message, "ADK installieren", MessageKind.Error); }
    }

    /// <summary>Prüft auf GitHub nach einer neueren Version. Beim Start still (Fehler werden ignoriert), per Knopf mit Rückmeldung.</summary>
    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (Apply.IsRunning) { if (manual) _dlg.Show("Während eines Builds wird nicht nach Updates gesucht.", "Updates", MessageKind.Info); return; }
        var current = typeof(MainViewModel).Assembly.GetName().Version ?? new Version(0, 0, 0);
        WinImager.Gui.Models.UpdateOffer? offer;
        using var http = WinImager.Gui.Models.UpdateCheck.CreateClient();
        try { offer = await WinImager.Gui.Models.UpdateCheck.CheckAsync(http, current, CancellationToken.None); }
        catch (Exception ex) { if (manual) _dlg.Show("Die Update-Prüfung ist fehlgeschlagen:\n\n" + ex.Message, "Updates", MessageKind.Warning); return; }
        if (offer == null) { if (manual) _dlg.Show($"Du hast die aktuelle Version ({current.ToString(3)}).", "Updates", MessageKind.Info); return; }

        var installed = WinImager.Core.InstallLayout.IsInstalled(AppContext.BaseDirectory);
        if (!installed || offer.SetupUrl == null)
        {
            if (_dlg.Ask($"Version {offer.Version} ist verfügbar (installiert: {current.ToString(3)}).\n\nRelease-Seite zum Herunterladen öffnen?", "Update verfügbar") == MessageResult.Yes)
                OpenUrl(offer.PageUrl);
            return;
        }
        if (_dlg.Ask($"Version {offer.Version} ist verfügbar (installiert: {current.ToString(3)}).\n\nJetzt herunterladen und installieren? Das Programm wird dafür beendet, deine Presets und Daten unter Dokumente\\WinImager bleiben erhalten.", "Update verfügbar") != MessageResult.Yes) return;
        try
        {
            var setup = await _dlg.RunWithProgressAsync("Update herunterladen", async (log, ct) =>
            {
                log.Report($"Lade WinImager {offer.Version} ...");
                var f = await WinImager.Gui.Models.UpdateCheck.DownloadSetupAsync(http, offer, Path.Combine(Path.GetTempPath(), "WinImager-Update"), ct);
                log.Report("Prüfsumme in Ordnung.");
                return f;
            });
            if (!CanClose()) return;   // ungespeicherte Änderungen: Nutzer entscheidet vorher
            _closeConfirmed = true;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup) { UseShellExecute = true });
            System.Windows.Application.Current.Shutdown();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_dlg.Ask("Das Update konnte nicht installiert werden:\n\n" + ex.Message + "\n\nRelease-Seite öffnen?", "Update", MessageButtons.YesNo, MessageKind.Warning) == MessageResult.Yes)
                OpenUrl(offer.PageUrl);
        }
    }

    static void OpenUrl(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public async Task ReadInventoryAsync()
    {
        if (Apply.IsRunning) { _dlg.Show("Es läuft bereits ein Vorgang. Das Inventar kann erst danach gelesen werden.", "Inventar", MessageKind.Warning); return; }
        var cfg = GetValidConfig();
        if (cfg == null) return;
        try
        {
            var inv = await _dlg.RunWithProgressAsync("Inventar aus ISO lesen", async (log, ct) => { log.Report("Lese Inventar der ISO ..."); return await _tools.ReadInventoryAsync(cfg, ct); });
            var vm = new InventoryViewModel(inv, names => Apps.MarkForRemoval(names), (target, other, names) => AddToLines(target, other, names));
            _dlg.ShowInventory(vm);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _dlg.Show("Das Inventar konnte nicht gelesen werden:\n\n" + ex.Message, "Inventar", MessageKind.Error); }
    }

    /// <summary>Auswahl aus der mitgelieferten Liste (neuester Build), ohne ISO, ADK oder Adminrechte.</summary>
    public void ShowKnownInventory()
    {
        var known = WinImager.Core.KnownInventory.All().FirstOrDefault();
        if (known == null) { _dlg.Show("Es ist keine Liste mitgeliefert. Bitte \"Inventar aus ISO lesen...\" verwenden.", "Inventar", MessageKind.Info); return; }
        known["edition"] = $"{known["edition"]} (Build {known["build"]}, {known["language"]}, mitgeliefert)";
        _dlg.ShowInventory(new InventoryViewModel(WinImager.Gui.Services.ImageToolsService.ToInventory(known), names => Apps.MarkForRemoval(names), (target, other, names) => AddToLines(target, other, names)));
    }

    /// <summary>Namen zu einem "lines"-Feld hinzufuegen (ohne Duplikate) und aus dem Gegenfeld entfernen.</summary>
    void AddToLines(string target, string other, IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.Count == 0 || Field(target) is not { } t) return;
        var cur = ConfigMapper.SplitLines(t.Text).ToList();
        foreach (var n in list) if (!cur.Contains(n)) cur.Add(n);
        t.Text = string.Join(Environment.NewLine, cur);
        if (Field(other) is { } o) o.Text = string.Join(Environment.NewLine, ConfigMapper.SplitLines(o.Text).Where(x => !list.Contains(x)));
        Status = $"{list.Count} Eintrag/Einträge nach {t.Label.Split('(')[0].Trim()} übernommen.";
        MarkDirty();
    }

    void ShowLanguageDialog()
    {
        var vm = new LanguageDialogViewModel(_tools, () => AppPaths.Resolve(FieldText("languages.lpFodIsoPath")),
            () => FieldText("updates.catalog.architecture") == "arm64" ? "arm64" : "amd64",
            FieldText("languages.base").Trim(), ConfigMapper.SplitLines(FieldText("languages.additional")),
            FieldText("languages.inputLocale").Trim(), FieldText("languages.timeZone").Trim(), ConfigMapper.SplitLines(FieldText("languages.fods")));
        if (!_dlg.ShowLanguageDialog(vm)) return;
        Field("languages.base")!.Text = vm.BaseTag;
        Field("languages.additional")!.Text = string.Join(Environment.NewLine, vm.AdditionalResult);
        Field("languages.inputLocale")!.Text = vm.KeyboardValue;
        Field("languages.timeZone")!.Text = vm.TimeZoneId;
        Field("languages.fods")!.Text = string.Join(Environment.NewLine, vm.FodResult);
        Status = "Sprachauswahl übernommen.";
    }

    async Task ExportDefaultAppsAsync()
    {
        var initial = Directory.Exists(Path.Combine(AppPaths.Root, "input")) ? Path.Combine(AppPaths.Root, "input") : AppPaths.Root;
        var f = _dlg.SaveFile("XML-Dateien (*.xml)|*.xml", "DefaultAppAssociations.xml", initial);
        if (f == null) return;
        _dlg.SetBusy(true);
        try
        {
            var (ok, msg) = await _tools.ExportDefaultAppsAsync(f, CancellationToken.None);
            if (!ok) { _dlg.Show(msg, "Standard-Apps", MessageKind.Error); return; }
            Field("settings.defaultApps.associationsFile")!.Text = f;
            _dlg.Show($"Exportiert nach:\n{f}\n\nDie Datei enthält die Zuordnungen DIESES PCs. Vor dem Einsatz prüfen und ggf. kuerzen (Programme, die auf dem Zielsystem fehlen, sollten nicht enthalten sein).", "Standard-Apps");
        }
        finally { _dlg.SetBusy(false); }
    }

    /// <summary>ISO wählen (Vorschlag: neueste im Ausgabeordner), USB-Stick wählen, Sicherheitsabfrage, schreiben.</summary>
    async Task WriteUsbAsync()
    {
        const string title = "ISO auf USB-Stick schreiben";
        if (!OperatingSystem.IsWindows()) { _dlg.Show("USB-Sticks lassen sich nur unter Windows beschreiben.", title, MessageKind.Error); return; }
        if (!IsAdministrator) { _dlg.Show("Zum Beschreiben eines USB-Sticks braucht das Programm Administratorrechte. Bitte als Administrator starten.", title, MessageKind.Error); return; }

        var cfg = BuildConfig();
        var outDir = AppPaths.Resolve(cfg.Str("paths.outputDir", "output"));
        string? iso = null;
        var newest = Directory.Exists(outDir)
            ? new DirectoryInfo(outDir).EnumerateFiles("*.iso").Where(f => !f.Name.Contains("SMOKETEST", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (newest != null)
        {
            var a = _dlg.Ask($"Neueste ISO verwenden?\n\n{newest.Name}\n{newest.LastWriteTime:dd.MM.yyyy HH:mm}, {UsbWriter.FormatSize(newest.Length)}\n\n\"Nein\" = andere ISO auswählen.", title, MessageButtons.YesNoCancel);
            if (a == MessageResult.Cancel || a == MessageResult.None) return;
            if (a == MessageResult.Yes) iso = newest.FullName;
        }
        iso ??= _dlg.OpenFile("ISO-Dateien (*.iso)|*.iso", "ISO für den USB-Stick wählen", Directory.Exists(outDir) ? outDir : null);
        if (iso == null) return;

        var log = new BuildLog();
        try { var logRoot = AppPaths.Resolve(cfg.Str("paths.logDir", "logs")); if (logRoot.Length > 0) log.Initialize(logRoot, LogLevel.Info, "usb"); } catch { /* Log ist optional */ }
        var writer = new UsbWriter(log, new ProcessRunner(log));
        List<UsbDisk> disks;
        try { disks = await _dlg.RunWithProgressAsync("USB-Sticks suchen", (p, ct) => Task.Run(() => { p.Report("Lese Datenträger ..."); return writer.ListDisks(); }, ct)); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _dlg.Show("Datenträger konnten nicht gelesen werden:\n\n" + ex.Message, title, MessageKind.Error); return; }

        var ok = UsbWriter.Eligible(disks);
        if (ok.Count == 0)
        {
            var notes = disks.Where(d => d.BusType.Equals("USB", StringComparison.OrdinalIgnoreCase))
                .Select(d => { UsbWriter.IsEligible(d, out var why); return $"• {d.Display}: {why}"; }).ToList();
            _dlg.Show("Kein passender USB-Stick gefunden (Anschluss USB, mindestens 8 GB)." + (notes.Count > 0 ? "\n\nGefunden, aber nicht verwendbar:\n" + string.Join("\n", notes) : "\n\nStick einstecken und erneut versuchen."), title, MessageKind.Warning);
            return;
        }
        UsbDisk disk;
        if (ok.Count == 1) disk = ok[0];
        else
        {
            var input = _dlg.Input(title, "Mehrere USB-Sticks gefunden. Nummer des Datenträgers eingeben:\n\n" + string.Join("\n", ok.Select(d => $"{d.Display} – enthält: {d.ContentText}")), "");
            if (input == null) return;
            var pick = ok.FirstOrDefault(d => d.Number.ToString() == input.Trim());
            if (pick == null) { _dlg.Show($"Datenträger \"{input}\" ist keiner der angezeigten USB-Sticks. Abgebrochen, nichts geändert.", title, MessageKind.Warning); return; }
            disk = pick;
        }

        if (UsbWriter.IsoOnDisk(disk, iso))
        {
            _dlg.Show($"Die ISO liegt auf genau diesem USB-Stick ({disk.Display}) und würde beim Löschen zerstört.\n\nDie ISO zuerst auf die Festplatte kopieren.", title, MessageKind.Warning);
            return;
        }
        if (_dlg.Ask($"ACHTUNG: Alle Daten auf diesem Datenträger werden gelöscht:\n\n{disk.Display}\nEnthält: {disk.ContentText}\n\nDanach wird darauf geschrieben:\n{Path.GetFileName(iso)}\n\nFortfahren?", title, MessageButtons.YesNo, MessageKind.Warning) != MessageResult.Yes) return;
        if (disk.NeedsExtraConfirm && _dlg.Ask($"Dieser Datenträger ist größer als ein typischer USB-Stick oder enthält Daten:\n\n{disk.Display}\nEnthält: {disk.ContentText}\n\nIst das wirklich der richtige Stick? Eine externe Festplatte würde vollständig gelöscht.", title, MessageButtons.YesNo, MessageKind.Warning) != MessageResult.Yes) return;

        try
        {
            await _dlg.RunWithProgressAsync(title, (p, ct) => Task.Run(() =>
            {
                log.LineWritten += (_, m) => p.Report(m);
                writer.Write(disk, iso, ct);
                return true;
            }, ct));
            Status = $"USB-Stick fertig: {disk.FriendlyName}";
            _dlg.Show($"Fertig. {disk.Display} ist startfähig.\n\nStick über \"Auswerfen\" entfernen. Zum Installieren am Zielgerät vom USB-Stick starten (Boot-Menü, bei Dell meist F12).", title);
        }
        catch (OperationCanceledException)
        {
            _dlg.Show(writer.DiskErased ? "Abgebrochen. Der Stick ist unvollständig und muss neu beschrieben werden." : "Abgebrochen, der Stick wurde nicht verändert.", title, MessageKind.Warning);
        }
        catch (Exception ex) { _dlg.Show("Der USB-Stick konnte nicht beschrieben werden:\n\n" + ex.Message, title, MessageKind.Error); }
    }

    // ---------- Suche ----------

    void RunSearch()
    {
        _search.Query = _searchText.Trim();
        _search.Results.Clear();
        var tokens = _searchText.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        NavItemViewModel Nav(PageViewModel p) => NavItems.First(n => n.Page == p);
        ICommand Go(PageViewModel p, FieldViewModel? f = null) => new RelayCommand(() =>
        {
            SelectedNav = Nav(p);
            if (f != null) foreach (var a in p.Sections.OfType<AdvancedSection>().Where(a => a.Fields.Contains(f))) a.IsExpanded = true;   // Treffer im eingeklappten Bereich sichtbar machen
        });

        foreach (var p in Pages)
        {
            if (_search.Results.Count >= 60) break;
            if (tokens.All(t => (p.Title + " " + p.Help).ToLowerInvariant().Contains(t)) && p.Fields.Count == 0 || tokens.All(t => p.Title.ToLowerInvariant().Contains(t)))
                _search.Results.Add(new SearchResultViewModel("Seite: " + p.Title, p.Title, null, Go(p)));
        }
        foreach (var p in Pages)
            foreach (var f in p.Fields.Where(f => f.Matches(tokens)))
            {
                if (_search.Results.Count >= 60) break;
                _search.Results.Add(new SearchResultViewModel(f.Label, p.Title, f, Go(p, f)));
            }
        var apps = Pages.First(p => p.Id == "apps");
        foreach (var a in Apps.Items.Where(a => tokens.All(t => (a.Label + " " + a.Pattern).ToLowerInvariant().Contains(t))))
            _search.Results.Add(new SearchResultViewModel($"App: {a.Label} ({a.Pattern})", apps.Title, null, Go(apps)));
        var drv = Pages.First(p => p.Id == "drivers");
        foreach (var v in DriverVendors.All.Where(v => tokens.All(t => (v.Name + " " + v.Description).ToLowerInvariant().Contains(t))))
            _search.Results.Add(new SearchResultViewModel("Treiberquelle: " + v.Name, drv.Title, null, Go(drv)));
        _search.Refresh();
    }
}
