using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Payload ins Windows-Image: SetupComplete.cmd, Programme (nur kopiert, nie gelesen), Aufraeumskript, WinRE-Update
/// (Port von src/lib/Payload.ps1).</summary>
public sealed class Payload
{
    public static readonly string[] ScriptFiles = { "SetupComplete.cmd", "Invoke-WinImagerPostSetup.ps1", "Cleanup-TempAccount.ps1" };

    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly IServicing _servicing;

    public Payload(BuildLog log, DismTool dism, IServicing servicing) { _log = log; _dism = dism; _servicing = servicing; }

    /// <summary>payload.json im Image: Dateinamen und Optionen, KEINE Inhalte oder Zugangsdaten.</summary>
    public static JsonObject NewPayloadConfig(WinImagerConfig config)
    {
        var software = new JsonArray();
        foreach (var e in SoftwareList.NewPayload(config.Arr("software.items"))) software.Add(e.ToJson());
        var commands = new JsonArray();
        foreach (var args in ImageSettings.GetPowerCommandPlan(config))
            commands.Add(new JsonObject { ["args"] = new JsonArray(args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()) });
        return new JsonObject
        {
            ["version"] = 3,
            ["software"] = software,
            ["settings"] = ImageSettings.GetSummary(config),
            ["power"] = new JsonObject { ["commands"] = commands },
            ["account"] = new JsonObject
            {
                ["name"] = config.Str("account.name"),
                ["cleanup"] = new JsonObject { ["mode"] = config.Str("account.cleanup.mode"), ["action"] = config.Str("account.cleanup.action") },
            },
        };
    }

    /// <summary>Kopiert SetupComplete, Skripte und die Programme (Installer + Zusatzdateien unveraendert, nie gelesen) ins Image.
    /// Liefert die SHA-256-Werte der Installer (nur fuer das Build-Manifest; Konfigdateien werden NICHT gehasht/ausgegeben).</summary>
    public Dictionary<string, string> InstallIntoImage(string mountDir, WinImagerConfig config, string root)
    {
        var scripts = Path.Combine(mountDir, "Windows", "Setup", "Scripts");
        Directory.CreateDirectory(scripts);
        foreach (var f in ScriptFiles) File.Copy(Path.Combine(root, "src", "payload", f), Path.Combine(scripts, f), true);
        BuildUtil.WriteJson(Path.Combine(scripts, "payload.json"), NewPayloadConfig(config));

        var hashes = new Dictionary<string, string>();
        var enabled = config.Arr("software.items").Where(i => Jx.Truthy(Jx.Get(i, "enabled"))).ToList();
        if (enabled.Count == 0) _log.Warn("Keine Programme zur Vorinstallation konfiguriert.");
        int idx = 0;
        foreach (var it in enabled)
        {
            var name = Jx.Str(Jx.Get(it, "name"));
            var folder = Path.Combine(scripts, "Software", SoftwareList.ToFolderName(idx, name));
            Directory.CreateDirectory(folder);
            var inst = ConfigStore.ResolvePath(Jx.Str(Jx.Get(it, "installer")), root);
            if (!File.Exists(inst) && !Directory.Exists(inst)) throw new FileNotFoundException($"Installer fehlt für '{name}': {ServicingUtil.Leaf(inst)}");
            File.Copy(inst, Path.Combine(folder, Path.GetFileName(inst)), true);
            hashes[name] = BuildUtil.Sha256(inst);
            var files = Jx.Each(Jx.Get(it, "files"));
            foreach (var f in files)
            {
                var src = ConfigStore.ResolvePath(Jx.Str(f), root);
                if (!File.Exists(src) && !Directory.Exists(src)) throw new FileNotFoundException($"Zusatzdatei fehlt für '{name}': {ServicingUtil.Leaf(src)}");
                File.Copy(src, Path.Combine(folder, Path.GetFileName(src)), true);
            }
            // nur Namen, Groesse und gekuerzter Installer-Hash ins Log - keine Inhalte
            _log.Info($"Programm im Image: {name} ({ServicingUtil.Leaf(inst)}, {new FileInfo(inst).Length:N0} Byte, SHA-256 {hashes[name][..12]}..., {files.Count} Zusatzdatei(en))");
            idx++;
        }
        return hashes;
    }

    /// <summary>Optional: WinRE im gemounteten Image mit Safe-OS-Dynamic-Update aktualisieren.</summary>
    public void UpdateWinRe(string mountDir, string reMountDir, IReadOnlyList<UpdateItem> safeOsItems)
    {
        var re = Path.Combine(mountDir, "Windows", "System32", "Recovery", "winre.wim");
        if (!File.Exists(re)) { _log.Warn("winre.wim nicht im Image - WinRE-Update übersprungen."); return; }
        if (safeOsItems.Count == 0) { _log.Warn("Kein Safe-OS-Dynamic-Update vorhanden - WinRE bleibt unverändert."); return; }
        _dism.MountWim(re, 1, reMountDir);
        var commit = false;
        try
        {
            _servicing.InstallUpdates(reMountDir, safeOsItems, true, new[] { "SafeOS" });
            commit = true;
        }
        finally { _dism.DismountWim(reMountDir, commit); }
        // Komprimieren (verkleinert die winre.wim nach dem Update)
        var tmp = re + ".new";
        _dism.Invoke(new[] { "/Export-Image", ProcessRunner.Option("/SourceImageFile", re), "/SourceIndex:1", ProcessRunner.Option("/DestinationImageFile", tmp), "/Compress:max" }, "Export winre.wim");
        File.Move(tmp, re, true);
    }
}
