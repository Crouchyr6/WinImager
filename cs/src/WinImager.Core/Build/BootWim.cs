using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Eine WinPE-Komponente (CAB) mit Anzeigename.</summary>
public sealed record WinPEOcItem(string Path, string Label);
public sealed record WinPEOcPlan(IReadOnlyList<WinPEOcItem> Plan, IReadOnlyList<string> Missing);

/// <summary>boot.wim (Index 2 = Windows Setup): WinPE-Komponenten, Speichertreiber, Wrapper, winpeshl.ini (Port von src/lib/BootWim.ps1).</summary>
public sealed class BootWim
{
    public static readonly string[] OcOrder = { "WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell", "WinPE-StorageWMI" };
    public const string WinpeshlContent = "[LaunchApps]\r\nwpeinit.exe\r\n%SYSTEMDRIVE%\\WinImager\\Start-WinImager.cmd\r\n";

    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly IServicing _servicing;

    public BootWim(BuildLog log, DismTool dism, IServicing servicing) { _log = log; _dism = dism; _servicing = servicing; }

    /// <summary>Laufzeitkonfiguration fuer den Wrapper (kommt in die boot.wim). Enthaelt KEINE Geheimnisse.</summary>
    public static JsonObject NewRuntimeConfig(WinImagerConfig config)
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
        return new JsonObject
        {
            ["languages"] = new JsonObject { ["base"] = Clone("languages.base"), ["inputLocale"] = Clone("languages.inputLocale"), ["timeZone"] = Clone("languages.timeZone") },
            ["oobe"] = Clone("oobe"),
            ["account"] = new JsonObject { ["name"] = Clone("account.name"), ["passwordSource"] = Clone("account.passwordSource"), ["autoLogonCount"] = Clone("account.autoLogonCount") },
            ["productKey"] = Clone("productKey"),
            ["disk"] = Clone("disk"),
            ["safety"] = Clone("safety"),
            ["drivers"] = new JsonObject { ["onNoMatch"] = Clone("drivers.onNoMatch"), ["models"] = models },
            ["domainJoin"] = Phase2.GetDomainJoinRuntime(config),   // nur Domaene/OU/Namensschema; Join-Konto und Kennwort werden erst in der WinPE abgefragt
        };
    }

    /// <summary>Liefert (Datei, Label) in Installationsreihenfolge inkl. Sprachvariante.</summary>
    public static WinPEOcPlan GetOcPlan(string ocRoot, string language)
    {
        var l = language.ToLowerInvariant();
        var plan = new List<WinPEOcItem>(); var missing = new List<string>();
        foreach (var oc in OcOrder)
        {
            var baseCab = Path.Combine(ocRoot, oc + ".cab");
            var loc = Path.Combine(ocRoot, l, $"{oc}_{l}.cab");
            if (File.Exists(baseCab)) plan.Add(new WinPEOcItem(baseCab, oc)); else missing.Add(baseCab);
            if (File.Exists(loc)) plan.Add(new WinPEOcItem(loc, $"{oc} ({l})")); else missing.Add(loc);
        }
        return new WinPEOcPlan(plan, missing);
    }

    /// <param name="winpePackPath">automatisch beschafftes Dell-WinPE-Paket (hat Vorrang vor drivers.winpeStoragePack)</param>
    public void Update(string bootWim, string mountDir, WinImagerConfig config, AdkTools tools, string root, IReadOnlyList<UpdateItem>? lcuItems = null, string winpePackPath = "")
    {
        lcuItems ??= Array.Empty<UpdateItem>();
        _dism.MountWim(bootWim, 2, mountDir);
        var commit = false;
        try
        {
            // a) WinPE-Komponenten (zuerst, damit das Update sie mit patcht) fuer PowerShell/Storage-Cmdlets
            var oc = GetOcPlan(tools.WinPEOCs, config.Str("languages.base"));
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
            var tel = Path.Combine(mountDir, "WinImager");
            Directory.CreateDirectory(Path.Combine(tel, "lib"));
            foreach (var f in new[] { "Start-WinImagerSetup.ps1", "Start-WinImager.cmd" }) File.Copy(Path.Combine(root, "src", "winpe", f), Path.Combine(tel, f), true);
            foreach (var f in new[] { "Unattend.ps1", "WinPE.ps1" }) File.Copy(Path.Combine(root, "src", "lib", f), Path.Combine(tel, "lib", f), true);
            File.Copy(Path.Combine(root, "src", "templates", "unattend.template.xml"), Path.Combine(tel, "unattend.template.xml"), true);
            BuildUtil.WriteJson(Path.Combine(tel, "runtime.json"), NewRuntimeConfig(config));

            // e) winpeshl.ini: Original sichern (Diagnose), dann Wrapper statt setup.exe starten
            var ini = Path.Combine(mountDir, "Windows", "System32", "winpeshl.ini");
            if (File.Exists(ini))
            {
                File.Copy(ini, Path.Combine(tel, "winpeshl.ini.orig"), true);
                _log.Info("Original-winpeshl.ini: " + string.Join(" | ", File.ReadAllLines(ini)));
            }
            else _log.Warn("Keine winpeshl.ini in boot.wim Index 2 gefunden - lege neue an. [prüfen] Startverhalten im Hyper-V-Test bestätigen.");
            Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
            File.WriteAllText(ini, WinpeshlContent, System.Text.Encoding.ASCII);
            commit = true;
        }
        finally { _dism.DismountWim(mountDir, commit); }
    }
}
