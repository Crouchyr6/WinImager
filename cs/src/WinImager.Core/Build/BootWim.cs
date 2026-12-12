using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Eine WinPE-Komponente (CAB) mit Anzeigename.</summary>
public sealed record WinPEOcItem(string Path, string Label);
public sealed record WinPEOcPlan(IReadOnlyList<WinPEOcItem> Plan, IReadOnlyList<string> Missing);

/// <summary>boot.wim (Index 2 = Windows Setup): WinPE-Komponenten, Speichertreiber, Wrapper, winpeshl.ini.</summary>
public sealed class BootWim
{
    public static readonly string[] OcOrder = { "WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell", "WinPE-StorageWMI" };
    public const string WinpeshlContent = "[LaunchApps]\r\nwpeinit.exe\r\n%SYSTEMDRIVE%\\WinImager\\Start-WinImager.cmd\r\n";

    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly IServicing _servicing;

    public BootWim(BuildLog log, DismTool dism, IServicing servicing) { _log = log; _dism = dism; _servicing = servicing; }

    /// <summary>Laufzeitkonfiguration fuer den Wrapper (kommt in die boot.wim). Enthaelt KEINE Geheimnisse.
    /// image: exportierte Edition (EditionID fuer den passenden Installationsschluessel; null = ueber den konfigurierten Namen, sonst Pro).
    /// setupUiLanguage: Sprache der Setup-Oberflaeche, die in der boot.wim vorhanden ist (null = Basissprache).
    /// Der Installationsschluessel ist ein oeffentlich dokumentierter generischer bzw. KMS-Clientschluessel, kein Geheimnis.</summary>
    public static JsonObject NewRuntimeConfig(WinImagerConfig config, WimImageInfo? image = null, string? setupUiLanguage = null)
    {
        JsonNode? Clone(string path) => Jx.Node(config.Root, path)?.DeepClone();
        var models = new JsonArray();
        foreach (var m in config.Arr("drivers.models"))
        {
            models.Add(new JsonObject
            {
                ["id"] = Jx.Str(Jx.Get(m, "id")),
                ["match"] = new JsonArray(Jx.Each(Jx.Get(m, "match")).Select(x => (JsonNode?)JsonValue.Create(Jx.Str(x))).ToArray()),
            });
        }
        var mode = WindowsEditions.NormalizeKeyMode(config.Str("productKey.mode", WindowsEditions.ModeGeneric));
        var editionId = WindowsEditions.ResolveEditionId(image, config.Str("source.edition"));
        var editionName = image?.Name is { Length: > 0 } n ? n : config.Str("source.edition");
        return new JsonObject
        {
            ["languages"] = new JsonObject
            {
                ["base"] = Clone("languages.base"), ["inputLocale"] = Clone("languages.inputLocale"), ["timeZone"] = Clone("languages.timeZone"),
                ["setupUi"] = string.IsNullOrWhiteSpace(setupUiLanguage) ? Clone("languages.base") : setupUiLanguage,
            },
            ["edition"] = new JsonObject { ["id"] = editionId, ["name"] = editionName },
            ["oobe"] = Clone("oobe"),
            ["account"] = new JsonObject { ["name"] = Clone("account.name"), ["passwordSource"] = Clone("account.passwordSource"), ["autoLogonCount"] = Clone("account.autoLogonCount") },
            ["productKey"] = new JsonObject { ["mode"] = mode, ["key"] = WindowsEditions.ResolveKey(editionId, mode) },
            ["disk"] = Clone("disk"),
            ["safety"] = Clone("safety"),
            ["drivers"] = new JsonObject { ["onNoMatch"] = Clone("drivers.onNoMatch"), ["models"] = models },
            ["domainJoin"] = Phase2.GetDomainJoinRuntime(config),   // nur Domaene/OU/Namensschema; Join-Konto und Kennwort werden erst in der WinPE abgefragt
        };
    }

    /// <summary>Liefert (Datei, Label) in Installationsreihenfolge inkl. Sprachvariante.</summary>
    public static WinPEOcPlan GetOcPlan(string ocRoot, string language) => GetOcPlan(ocRoot, new[] { language });

    /// <summary>Wie oben, mit der Sprachvariante jeder Komponente fuer jede Sprache der boot.wim (Microsoft: zu jeder Komponente
    /// die Sprachpakete aller Sprachen des Images; eine Sprachvariante ohne die Sprache im Image ist nicht installierbar).</summary>
    public static WinPEOcPlan GetOcPlan(string ocRoot, IReadOnlyList<string> languages)
    {
        var langs = languages.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList();
        var plan = new List<WinPEOcItem>(); var missing = new List<string>();
        foreach (var oc in OcOrder)
        {
            var baseCab = Path.Combine(ocRoot, oc + ".cab");
            if (File.Exists(baseCab)) plan.Add(new WinPEOcItem(baseCab, oc)); else missing.Add(baseCab);
            foreach (var l in langs)
            {
                var loc = Path.Combine(ocRoot, l, $"{oc}_{l}.cab");
                if (File.Exists(loc)) plan.Add(new WinPEOcItem(loc, $"{oc} ({l})")); else missing.Add(loc);
            }
        }
        return new WinPEOcPlan(plan, missing);
    }

    /// <summary>Sprache der Setup-Oberflaeche: die Basissprache, wenn die boot.wim sie enthaelt, sonst die erste (Standard-)Sprache der boot.wim.
    /// Unbekannte Sprachen der boot.wim (leere Liste): Basissprache wie bisher. Liefert zusaetzlich, ob ausgewichen wurde.</summary>
    public static (string Language, bool Fallback) ChooseSetupUiLanguage(string baseLanguage, IReadOnlyList<string> bootLanguages)
    {
        if (bootLanguages.Count == 0 || bootLanguages.Any(l => string.Equals(l, baseLanguage, StringComparison.OrdinalIgnoreCase))) return (baseLanguage, false);
        return (bootLanguages[0], true);
    }

    /// <summary>Sprachen der boot.wim (Index 2, Windows Setup) laut DISM; leer, wenn nicht ermittelbar.</summary>
    IReadOnlyList<string> GetBootLanguages(string bootWim)
    {
        try
        {
            var r = _dism.Invoke(new[] { "/Get-WimInfo", ProcessRunner.Option("/WimFile", bootWim), "/Index:2" }, "Get-WimInfo boot.wim", noLogOutput: true);
            return DismTool.ParseWimInfo(r.Output).FirstOrDefault()?.Languages ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Sprachen der boot.wim nicht ermittelbar: {ex.Message}"); return Array.Empty<string>(); }
    }

    /// <summary>Datei im Medium, die oscdimg bei der Option iso.secureBoot2023 als UEFI-Startabbild nutzt.</summary>
    public static string Efisys2023Path(string mediaDir) => Path.Combine(mediaDir, "efi", "microsoft", "boot", "efisys_ex.bin");

    /// <summary>Werkzeuge für oscdimg passend zum Medium: Liegt efisys_ex.bin im Medium (Option iso.secureBoot2023 oder bereits
    /// umgestellte Quell-ISO), wird dieses Startabbild genutzt, sonst das 2011er aus dem ADK. Gilt für Produktiv- und Test-ISO.</summary>
    public static AdkTools ToolsForMedia(AdkTools tools, string mediaDir)
        => File.Exists(Efisys2023Path(mediaDir)) ? tools with { EfisysNP = Efisys2023Path(mediaDir) } : tools;

    /// <summary>Kopierplan (Quelle in der eingehängten boot.wim, Ziel im Medium) für Startdateien mit Zertifikat "Windows UEFI CA 2023".
    /// Entspricht Microsofts Make2023BootableMedia.ps1 (KB5053484); nimmt efisys_noprompt_EX.bin, falls vorhanden (kein "Press any key").
    /// Wirft, wenn die boot.wim die Dateien nicht enthält (Quell-ISO zu alt, Update 2024-04 oder neuer nötig).</summary>
    public static IReadOnlyList<(string Source, string Target)> Plan2023BootFiles(string bootMountDir, string mediaDir)
    {
        var boot = Path.Combine(bootMountDir, "Windows", "Boot");
        var efiEx = Path.Combine(boot, "EFI_EX");
        var fontsEx = Path.Combine(boot, "FONTS_EX");
        var dvdEx = Path.Combine(boot, "DVD_EX", "EFI", "en-US");
        var bootmgfw = Path.Combine(efiEx, "bootmgfw_EX.efi");
        var efisys = new[] { "efisys_noprompt_EX.bin", "efisys_EX.bin" }.Select(n => Path.Combine(dvdEx, n)).FirstOrDefault(File.Exists);
        if (!File.Exists(bootmgfw) || efisys == null || !Directory.Exists(fontsEx))
            throw new InvalidOperationException("Die boot.wim enthält keine Startdateien mit Zertifikat 2023 (EFI_EX, FONTS_EX, DVD_EX). " +
                "Neuere Quell-ISO verwenden (Update 2024-04 oder neuer) oder die Option iso.secureBoot2023 ausschalten.");

        var arch = File.Exists(Path.Combine(mediaDir, "efi", "boot", "bootaa64.efi")) ? "bootaa64.efi" : "bootx64.efi";
        var plan = new List<(string, string)> { (bootmgfw, Path.Combine(mediaDir, "efi", "boot", arch)) };
        var bootmgr = Path.Combine(efiEx, "bootmgr_EX.efi");
        if (File.Exists(bootmgr)) plan.Add((bootmgr, Path.Combine(mediaDir, "bootmgr.efi")));
        plan.Add((efisys, Efisys2023Path(mediaDir)));
        foreach (var f in Directory.GetFiles(fontsEx).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            plan.Add((f, Path.Combine(mediaDir, "efi", "microsoft", "boot", "fonts", Path.GetFileName(f).Replace("_EX", "", StringComparison.OrdinalIgnoreCase))));
        var stl = Path.Combine(boot, "EFI", "boot.stl");
        if (File.Exists(stl)) plan.Add((stl, Path.Combine(mediaDir, "efi", "microsoft", "boot", "boot.stl")));
        return plan;
    }

    /// <param name="winpePackPath">automatisch beschafftes Dell-WinPE-Paket (hat Vorrang vor drivers.winpeStoragePack)</param>
    /// <param name="image">exportierte Edition (fuer Installationsschluessel und Anzeige im Wrapper)</param>
    public void Update(string bootWim, string mountDir, WinImagerConfig config, AdkTools tools, string root, IReadOnlyList<UpdateItem>? lcuItems = null, string winpePackPath = "",
        WimImageInfo? image = null)
    {
        lcuItems ??= Array.Empty<UpdateItem>();
        var baseLang = config.Str("languages.base");
        var bootLangs = GetBootLanguages(bootWim);
        var (setupUi, fallback) = ChooseSetupUiLanguage(baseLang, bootLangs);
        if (bootLangs.Count > 0) _log.Info($"Sprachen der boot.wim: {string.Join(", ", bootLangs)}; Setup-Oberfläche: {setupUi}.");
        if (fallback) _log.Warn($"Die boot.wim enthält die Basissprache {baseLang} nicht - die Setup-Oberfläche erscheint in {setupUi}. Windows selbst wird in {baseLang} installiert.");
        var runtime = NewRuntimeConfig(config, image, setupUi);   // vor dem Mount: ein unpassender Schluesselmodus bricht ohne Mount ab
        _dism.MountWim(bootWim, 2, mountDir);
        var commit = false;
        try
        {
            // a) WinPE-Komponenten (zuerst, damit das Update sie mit patcht) fuer PowerShell/Storage-Cmdlets
            var oc = GetOcPlan(tools.WinPEOCs, bootLangs.Count > 0 ? bootLangs : new[] { baseLang });
            if (oc.Missing.Count > 0) throw new InvalidOperationException("WinPE-Komponenten fehlen im ADK-Add-on: " + string.Join("; ", oc.Missing));
            foreach (var p in oc.Plan) _dism.AddPackage(mountDir, p.Path, p.Label);

            // b) Kumulatives Update NACH den Komponenten (best effort - DISM arbeitet transaktional, Fehler sind hier nur Warnungen)
            if (config.Bool("updates.applyToBootWim") && lcuItems.Count > 0)
            {
                try { _servicing.InstallUpdates(mountDir, lcuItems, false, new[] { "LCU" }); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Update der boot.wim nicht möglich (wird übersprungen): {ex.Message}"); }
            }
            // c) Speichertreiber (RAID/VMD) fuer WinPE
            var configured = config.Str("drivers.winpeStoragePack");
            if (winpePackPath.Length > 0 || configured.Length > 0)
            {
                var dp = winpePackPath.Length > 0 ? winpePackPath : ConfigStore.ResolvePath(configured, root);
                if (!File.Exists(dp) && !Directory.Exists(dp)) throw new DirectoryNotFoundException($"WinPE-Treiberpaket fehlt: {dp}");
                _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Add-Driver", ProcessRunner.Option("/Driver", dp), "/Recurse" }, "Add-Driver (WinPE)");
            }
            else _log.Warn("Kein WinPE-Speichertreiberpaket konfiguriert: Geräte im RAID/VMD-Modus zeigen die Platte ggf. nicht an.");

            // d) Wrapper-Dateien
            var wi = Path.Combine(mountDir, "WinImager");
            Directory.CreateDirectory(Path.Combine(wi, "lib"));
            foreach (var f in new[] { "Start-WinImagerSetup.ps1", "Start-WinImager.cmd" }) File.Copy(Path.Combine(root, "src", "winpe", f), Path.Combine(wi, f), true);
            foreach (var f in new[] { "Unattend.ps1", "WinPE.ps1" }) File.Copy(Path.Combine(root, "src", "lib", f), Path.Combine(wi, "lib", f), true);
            File.Copy(Path.Combine(root, "src", "templates", "unattend.template.xml"), Path.Combine(wi, "unattend.template.xml"), true);
            BuildUtil.WriteJson(Path.Combine(wi, "runtime.json"), runtime);

            // e) winpeshl.ini: Original sichern (Diagnose), dann Wrapper statt setup.exe starten
            var ini = Path.Combine(mountDir, "Windows", "System32", "winpeshl.ini");
            if (File.Exists(ini))
            {
                File.Copy(ini, Path.Combine(wi, "winpeshl.ini.orig"), true);
                _log.Info("Original-winpeshl.ini: " + string.Join(" | ", File.ReadAllLines(ini)));
            }
            else _log.Warn("Keine winpeshl.ini in boot.wim Index 2 gefunden - lege neue an. [prüfen] Startverhalten im Hyper-V-Test bestätigen.");
            Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
            File.WriteAllText(ini, WinpeshlContent, System.Text.Encoding.ASCII);

            // f) Optional: Startdateien mit Zertifikat "Windows UEFI CA 2023" ins Medium (wie Microsofts Make2023BootableMedia.ps1)
            if (config.Bool("iso.secureBoot2023"))
            {
                var mediaDir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(bootWim)))!;
                var plan = Plan2023BootFiles(mountDir, mediaDir);
                foreach (var (src, dst) in plan)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(src, dst, true);
                }
                _log.Info($"Startdateien mit Zertifikat Windows UEFI CA 2023 ins Medium übernommen ({plan.Count} Dateien). Geräte ohne dieses Zertifikat in der Firmware starten das Medium mit aktivem Secure Boot nicht.");
            }
            commit = true;
        }
        finally { _dism.DismountWim(mountDir, commit); }
    }
}
