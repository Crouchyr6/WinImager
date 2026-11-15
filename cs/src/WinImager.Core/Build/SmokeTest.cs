using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Core;

// Automatischer Smoke-Test nach dem Build: Test-ISO in Hyper-V (Gen 2) booten, Installation abwarten,
// postsetup.status.json und die Image-Einstellungen auswerten. Ergebnis: Bestanden / Durchgefallen / Nicht ausgefuehrt.
// Die Produktiv-ISO erzeugt das Passwort zufaellig; fuer die automatische Anmeldung per PowerShell Direct braucht der Test ein bekanntes
// Passwort. Deshalb wird (falls noetig) eine TEST-ISO abgeleitet, die sich NUR in Wrapper-Einstellungen unterscheidet
// (Bestaetigung per Wort, Passwort-Eingabe, Domaenen-Join aus); install.wim, Treiber, Updates und Programme sind dieselben Dateien.

/// <summary>Gesamturteile des Smoke-Tests (Text wie in der PowerShell-Fassung, steht so im Ergebnis-JSON).</summary>
public static class SmokeVerdicts
{
    public const string Passed = "Bestanden";
    public const string Failed = "Durchgefallen";
    public const string NotRun = "Nicht ausgeführt";
}

/// <summary>Eine Pruefung (Result = PASS/FAIL).</summary>
public sealed record SmokeCheck(string? Check, string? Result, string? Detail = "");

public sealed record HyperVHostStatus(bool Available, IReadOnlyList<string> Reasons);
public sealed record HyperVTestRequest(string ScriptPath, string IsoPath, string ResultPath, int MemoryGB, int DiskGB, int CpuCount, int InstallTimeoutMin,
    string SwitchName = "", int ExpectedBuild = 0, bool KeepVm = false);
public sealed record HyperVRunResult(int ExitCode, string[] Output);

/// <summary>Hyper-V-Zugriff hinter einem Interface (Aufrufe laufen ueber einen PowerShell-Prozess), damit der Smoke-Test ohne Hyper-V testbar ist.</summary>
public interface IHyperV
{
    /// <summary>Kann auf diesem Rechner ein Hyper-V-Test laufen? Gruende im Klartext.</summary>
    HyperVHostStatus CheckHost();
    /// <summary>Fuehrt den Hyper-V-Test aus; die Pruefungen liefert die Datei <see cref="HyperVTestRequest.ResultPath"/>. Exit 0 oder 1 sind regulaer.</summary>
    HyperVRunResult RunTest(HyperVTestRequest request, CancellationToken ct = default);
}

/// <summary>Echte Hyper-V-Anbindung: powershell.exe mit tests\Test-HyperV.ps1 bzw. einer kurzen Pruefung von Modul und Dienst.</summary>
public sealed class PowerShellHyperV : IHyperV
{
    readonly ProcessRunner _runner;
    readonly IHostEnvironment _host;
    public PowerShellHyperV(ProcessRunner runner, IHostEnvironment host) { _runner = runner; _host = host; }

    const string CheckScript =
        "$ErrorActionPreference = 'SilentlyContinue'\n" +
        "if (-not (Get-Command New-VM -ErrorAction SilentlyContinue)) { 'WINIMAGER_REASON=module' }\n" +
        "else { $s = Get-Service -Name vmms -ErrorAction SilentlyContinue; if (-not $s -or $s.Status -ne 'Running') { 'WINIMAGER_REASON=service' } }\n";

    public HyperVHostStatus CheckHost()
    {
        var why = new List<string>();
        if (!OperatingSystem.IsWindows()) why.Add("kein Windows-Host");
        else
        {
            try
            {
                var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(CheckScript));
                var r = _runner.Run("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", enc }, activity: "Hyper-V prüfen", noLogOutput: true);
                if (r.Output.Any(l => l.Trim() == "WINIMAGER_REASON=module")) why.Add("Hyper-V-PowerShell-Modul nicht verfügbar (Hyper-V-Rolle und Verwaltungstools installieren)");
                else if (r.Output.Any(l => l.Trim() == "WINIMAGER_REASON=service")) why.Add("Hyper-V-Dienst (vmms) läuft nicht");
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { why.Add("Hyper-V-Prüfung fehlgeschlagen: " + ex.Message); }
            if (!_host.IsAdministrator()) why.Add("keine Administratorrechte");
        }
        return new HyperVHostStatus(why.Count == 0, why);
    }

    public static string[] BuildArguments(HyperVTestRequest q)
    {
        var a = new List<string>
        {
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ProcessRunner.Quote(q.ScriptPath),
            "-IsoPath", ProcessRunner.Quote(q.IsoPath), "-ResultPath", ProcessRunner.Quote(q.ResultPath),
            "-MemoryGB", q.MemoryGB.ToString(CultureInfo.InvariantCulture), "-DiskGB", q.DiskGB.ToString(CultureInfo.InvariantCulture),
            "-CpuCount", q.CpuCount.ToString(CultureInfo.InvariantCulture), "-InstallTimeoutMin", q.InstallTimeoutMin.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrEmpty(q.SwitchName)) { a.Add("-SwitchName"); a.Add(ProcessRunner.Quote(q.SwitchName)); }
        if (q.ExpectedBuild > 0) { a.Add("-ExpectedBuild"); a.Add(q.ExpectedBuild.ToString(CultureInfo.InvariantCulture)); }
        if (q.KeepVm) a.Add("-KeepVm");
        return a.ToArray();
    }

    public HyperVRunResult RunTest(HyperVTestRequest request, CancellationToken ct = default)
    {
        var r = _runner.Run("powershell.exe", BuildArguments(request), new[] { 0, 1 }, "Hyper-V-Smoke-Test", ct: ct);
        return new HyperVRunResult(r.ExitCode, r.Output);
    }
}

/// <summary>Medienbaum spiegeln: Hardlinks (kein zusaetzlicher Platz). Hinter einem Interface, damit die Plattform austauschbar bleibt.</summary>
public interface IHardLinker { bool TryCreate(string linkPath, string existingFile); }

public sealed class HardLinker : IHardLinker
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    static extern bool CreateHardLinkWin(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
    [DllImport("libc", SetLastError = true, EntryPoint = "link")]
    static extern int LinkUnix(string oldpath, string newpath);

    public bool TryCreate(string linkPath, string existingFile)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return CreateHardLinkWin(linkPath, existingFile, IntPtr.Zero);
            return LinkUnix(existingFile, linkPath) == 0;
        }
        catch { return false; }
    }
}

/// <summary>Ist-Zustand aus der VM fuer <see cref="SmokeTester.GetSettingsChecks"/>.</summary>
public sealed record SmokeRegistryValue(string Key, string Name, bool Exists, object? Value);
public sealed record SmokeActualState(IReadOnlyList<SmokeRegistryValue> Registry, string ActiveSchemeGuid, IReadOnlyList<string> StartMenuFiles, bool WinReEnabled);

/// <summary>Ergebnis des Smoke-Tests (Felder wie smoketest-Abschnitt im PowerShell-Build).</summary>
public sealed class SmokeResult
{
    public string Verdict { get; set; } = SmokeVerdicts.NotRun;
    public string Reason { get; set; } = "";
    public bool TestIsoDerived { get; set; }
    public List<SmokeCheck> Checks { get; set; } = new();
    public int Seconds { get; set; }
}

public sealed class SmokeTester
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly IsoBuilder _iso;
    readonly IHyperV _hyperV;
    readonly IHardLinker _linker;

    public SmokeTester(BuildLog log, DismTool dism, IsoBuilder iso, IHyperV hyperV, IHardLinker? linker = null)
    {
        _log = log; _dism = dism; _iso = iso; _hyperV = hyperV; _linker = linker ?? new HardLinker();
    }

    // ---------- rein, testbar ----------

    /// <summary>Pruefungsergebnisse -> Gesamturteil: nur wenn alle PASS sind und mindestens eine existiert.</summary>
    public static string GetVerdict(IEnumerable<SmokeCheck?>? checks)
    {
        var c = (checks ?? Array.Empty<SmokeCheck?>()).Where(x => x != null).ToList();
        if (c.Count == 0) return SmokeVerdicts.NotRun;
        return c.Any(x => x!.Result != "PASS") ? SmokeVerdicts.Failed : SmokeVerdicts.Passed;
    }

    /// <summary>Exitcode des Builds: 0 = ok, 3 = Smoke-Test durchgefallen oder (bei required) nicht ausgefuehrt.</summary>
    public static int GetExitCode(string? verdict, bool required)
    {
        if (verdict == SmokeVerdicts.Failed) return 3;
        if (string.IsNullOrEmpty(verdict) || verdict == SmokeVerdicts.NotRun) return required ? 3 : 0;
        return 0;
    }

    /// <summary>Ist die Produktiv-ISO direkt testbar (bekanntes Testpasswort moeglich)?</summary>
    public static bool IsEligible(WinImagerConfig config)
        => config.Str("safety.confirmationMode") == "type-word" && config.Str("account.passwordSource") == "prompt-at-install"
           && Phase2.GetDomainJoinRuntime(config)["enabled"]?.GetValue<bool>() != true;

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static JsonObject Sub(JsonObject o, string name)
    {
        if (o[name] is not JsonObject s) { s = new JsonObject(); o[name] = s; }
        return s;
    }

    /// <summary>runtime.json der boot.wim fuer die Test-ISO: nur Bestaetigung, Passwortquelle und Domaenen-Join (aus: der Test hat keine Domaene
    /// und der Wrapper wuerde auf Eingaben warten) werden geaendert.</summary>
    public static string ToSmokeRuntimeJson(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        Sub(o, "safety")["confirmationMode"] = "type-word";
        Sub(o, "account")["passwordSource"] = "prompt-at-install";
        if (o["domainJoin"] is JsonObject dj) dj["enabled"] = false;
        return o.ToJsonString(Pretty);
    }

    /// <summary>Manifest der Test-ISO: wie das Produktiv-Manifest, aber mit den Test-Einstellungen und Hinweis.</summary>
    public static string ToSmokeManifest(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        var w = Sub(o, "wrapper");
        w["confirmationMode"] = "type-word";
        w["passwordSource"] = "prompt-at-install";
        if (w.ContainsKey("domainJoin")) w["domainJoin"] = false;
        o["smokeTestIso"] = true;
        return o.ToJsonString(Pretty);
    }

    static string S(JsonNode? n) => n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToString();
    static SmokeCheck Chk(string name, bool ok, string detail = "") => new(name, ok ? "PASS" : "FAIL", detail);

    /// <summary>Vergleicht Soll (Manifest settings) mit Ist (aus der VM) und liefert Pruefungen.</summary>
    public static IReadOnlyList<SmokeCheck> GetSettingsChecks(JsonNode expected, SmokeActualState actual)
    {
        var o = new List<SmokeCheck>();
        if (expected["registry"] is JsonArray reg)
        {
            foreach (var e in reg.OfType<JsonObject>())
            {
                var key = S(e["key"]); var name = S(e["name"]);
                var a = actual.Registry.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                var label = $"Einstellung {S(e["source"])}: {System.Text.RegularExpressions.Regex.Replace(key, @"^HKLM:\\SOFTWARE\\", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)}\\{name}";
                if (a == null || !a.Exists) { o.Add(Chk(label, false, "Wert fehlt")); continue; }
                var actualText = Convert.ToString(a.Value, CultureInfo.InvariantCulture) ?? "";
                var expectedText = S(e["value"]);
                bool same = string.Equals(actualText, expectedText, StringComparison.OrdinalIgnoreCase);
                o.Add(Chk(label, same, same ? "" : $"erwartet '{expectedText}', ist '{actualText}'"));
            }
        }
        var guid = S(expected["powerSchemeGuid"]);
        if (guid.Length > 0) o.Add(Chk("Energieschema aktiv", string.Equals(actual.ActiveSchemeGuid, guid, StringComparison.OrdinalIgnoreCase), actual.ActiveSchemeGuid));
        if (expected["startMenuFiles"] is JsonArray sm)
            foreach (var f in sm.Select(S)) o.Add(Chk($"Startmenü-Layout {f} im Default-Profil", actual.StartMenuFiles.Contains(f, StringComparer.OrdinalIgnoreCase), ""));
        if (expected["bitlockerPrepare"] is JsonValue bl && bl.TryGetValue<bool>(out var blv) && blv)
            o.Add(Chk("WinRE aktiv (Voraussetzung für BitLocker)", actual.WinReEnabled, ""));
        return o;
    }

    /// <summary>Wertet postsetup.status.json aus: Programme, Energie-Befehle, Konto-Aufgabe.</summary>
    public static IReadOnlyList<SmokeCheck> GetPostSetupStatusChecks(JsonNode? status, IEnumerable<string?>? manifestSoftware = null, JsonNode? expectedSettings = null)
    {
        var o = new List<SmokeCheck>();
        if (status == null) { o.Add(Chk("postsetup.status.json vorhanden", false, "Datei fehlt oder nicht lesbar")); return o; }
        o.Add(Chk("postsetup.status.json vorhanden (SetupComplete lief)", true, S(status["finished"])));
        foreach (var name in (manifestSoftware ?? Array.Empty<string?>()).Where(n => n != null))
        {
            var st = (status["software"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => string.Equals(S(x["name"]), name, StringComparison.OrdinalIgnoreCase));
            o.Add(Chk($"Programm '{name}' installiert", st != null && S(st["status"]) == "installed", st != null ? $"{S(st["status"])}, Exit {S(st["exitCode"])}" : "kein Statuseintrag"));
        }
        int powerCommands = int.TryParse(S(expectedSettings?["powerCommands"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pc) ? pc : 0;
        if (expectedSettings != null && powerCommands > 0)
        {
            var p = status["power"] as JsonObject;
            int Num(string k) => int.TryParse(S(p?[k]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
            bool ok = p != null && Num("planned") == powerCommands && Num("failed") == 0;
            o.Add(Chk($"Energieeinstellungen angewendet ({powerCommands} Befehl(e))", ok, p != null ? $"ok={S(p["ok"])}, fehlgeschlagen={S(p["failed"])}" : "kein Eintrag im Status"));
        }
        return o;
    }

    // ---------- Test-ISO ----------

    /// <summary>Spiegelt den Medienbaum mit Hardlinks (schnell, kein zusaetzlicher Platz); die Dateien in copyFiles werden echt kopiert.
    /// Faellt ein Hardlink aus (z. B. anderes Laufwerk), wird die Datei kopiert. Liefert die relativen Pfade (Backslash, klein) der Hardlinks.</summary>
    public ISet<string> CopyMediaTreeLinked(string source, string destination, IEnumerable<string>? copyFiles = null)
    {
        var src = Path.GetFullPath(source).TrimEnd('\\', '/');
        Directory.CreateDirectory(destination);
        var copy = new HashSet<string>((copyFiles ?? Array.Empty<string>()).Select(f => f.Replace('/', '\\').ToLowerInvariant()));
        var linked = new HashSet<string>();
        foreach (var d in new DirectoryInfo(src).EnumerateDirectories("*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, d.FullName.Substring(src.Length).TrimStart('\\', '/')));
        foreach (var f in new DirectoryInfo(src).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var rel = f.FullName.Substring(src.Length).TrimStart('\\', '/');
            var dst = Path.Combine(destination, rel);
            var key = rel.Replace('/', '\\').ToLowerInvariant();
            if (copy.Contains(key)) { File.Copy(f.FullName, dst, true); continue; }
            if (_linker.TryCreate(dst, f.FullName)) linked.Add(key);
            else File.Copy(f.FullName, dst, true);
        }
        return linked;
    }

    /// <summary>Leitet aus dem fertigen Medienbaum eine Test-ISO ab (boot.wim wird KOPIERT und nur dort runtime.json geaendert).</summary>
    public string NewTestIso(AdkTools tools, string mediaDir, string workDir, string isoPath, string label)
    {
        var smoke = Path.Combine(workDir, "smoke");
        if (Directory.Exists(smoke)) Directory.Delete(smoke, true);
        var media = Path.Combine(smoke, "media");
        var mount = Path.Combine(smoke, "mount_boot");
        var linked = CopyMediaTreeLinked(mediaDir, media, new[] { @"sources\boot.wim" });
        var boot = Path.Combine(media, "sources", "boot.wim");
        // Sicherheitsnetz: boot.wim muss eine echte Kopie sein - ein Hardlink wuerde beim Mounten die Produktiv-Datei veraendern
        if (linked.Contains(@"sources\boot.wim")) throw new InvalidOperationException("boot.wim der Test-ISO ist ein Hardlink auf die Produktiv-Datei - Abbruch, um die Produktiv-ISO nicht zu verändern.");
        new FileInfo(boot).IsReadOnly = false;
        _dism.MountWim(boot, 2, mount);
        bool commit = false;
        try
        {
            var rt = Path.Combine(mount, "WinImager", "runtime.json");
            if (!File.Exists(rt)) throw new InvalidOperationException("runtime.json fehlt in der boot.wim - Test-ISO kann nicht abgeleitet werden.");
            File.WriteAllText(rt, ToSmokeRuntimeJson(File.ReadAllText(rt)), new UTF8Encoding(false));
            commit = true;
        }
        finally { _dism.DismountWim(mount, commit); }
        _iso.NewIso(BootWim.ToolsForMedia(tools, media), media, isoPath, label);   // gleiches Startabbild wie die Produktiv-ISO
        try { Directory.Delete(media, true); } catch { }
        return isoPath;
    }

    // ---------- Orchestrierung ----------

    /// <summary>Orchestriert den Smoke-Test. Wirft nie (ausser bei Abbruch): Probleme werden zum Urteil "Nicht ausgeführt" bzw. "Durchgefallen".</summary>
    public SmokeResult Run(WinImagerConfig config, string isoPath, string mediaDir, AdkTools? tools, string root, string workDir, int expectedBuild = 0, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var res = new SmokeResult();
        var smokeDir = Path.Combine(workDir, "smoke");
        try
        {
            var h = _hyperV.CheckHost();
            if (!h.Available) { res.Reason = "Hyper-V-Test nicht möglich: " + string.Join("; ", h.Reasons); return res; }
            var testIso = isoPath;
            if (!IsEligible(config))
            {
                if (!Directory.Exists(mediaDir)) { res.Reason = "Medienbaum nicht mehr vorhanden (Test-ISO kann nicht abgeleitet werden; Build mit -KeepWork oder erneut bauen)."; return res; }
                _log.Info("Smoke-Test: leite Test-ISO ab (nur Wrapper-Einstellungen: Bestätigung per Wort, Passwort-Eingabe, Domänen-Join aus).");
                Directory.CreateDirectory(smokeDir);
                if (tools == null) throw new InvalidOperationException("ADK-Werkzeuge nicht initialisiert (Test-ISO kann nicht erzeugt werden).");
                testIso = NewTestIso(tools, mediaDir, workDir, Path.Combine(smokeDir, "WinImager_SMOKETEST.iso"), "WINIMAGER_SMOKE");
                var mfSrc = Path.ChangeExtension(isoPath, ".manifest.json");
                File.WriteAllText(Path.ChangeExtension(testIso, ".manifest.json"), ToSmokeManifest(File.ReadAllText(mfSrc)), new UTF8Encoding(false));
                res.TestIsoDerived = true;
            }
            var resultPath = Path.Combine(workDir, "smoketest.result.json");
            if (File.Exists(resultPath)) File.Delete(resultPath);
            var req = new HyperVTestRequest(Path.Combine(root, "tests", "Test-HyperV.ps1"), testIso, resultPath,
                config.Int("smokeTest.memoryGB"), config.Int("smokeTest.diskGB"), config.Int("smokeTest.cpuCount"), config.Int("smokeTest.installTimeoutMin"),
                config.Str("smokeTest.switchName"), expectedBuild, config.Bool("smokeTest.keepVm"));
            _log.Info("Smoke-Test: starte Hyper-V-Test (Dauer typisch 20-60 min) ...");
            var r = _hyperV.RunTest(req, ct);
            string Tail() => _log.Protect(string.Join(" / ", r.Output.Where(l => l.Trim().Length > 0).TakeLast(3)));
            if (!File.Exists(resultPath)) { res.Reason = $"Der Hyper-V-Test lieferte kein Ergebnis (Exit {r.ExitCode}): {Tail()}"; return res; }
            var checks = ReadChecks(File.ReadAllText(resultPath));
            res.Checks = checks;
            res.Verdict = GetVerdict(checks);
            if (checks.Count == 0) res.Reason = "Der Hyper-V-Test hat keine Prüfungen geliefert (vor dem ersten Check abgebrochen): " + Tail();
            else if (r.ExitCode != 0 && res.Verdict == SmokeVerdicts.Passed)
            {
                // Exit 1 ohne ein einziges FAIL = Skript ist abgebrochen, bevor es urteilen konnte -> nie "Bestanden"
                res.Verdict = SmokeVerdicts.Failed;
                res.Reason = $"Der Hyper-V-Test endete mit Fehler (Exit {r.ExitCode}) ohne fehlgeschlagene Prüfung - Lauf unvollständig.";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            res.Verdict = SmokeVerdicts.NotRun;
            res.Reason = "Fehler im Smoke-Test: " + _log.Protect(ex.Message);
        }
        finally
        {
            if (Directory.Exists(smokeDir))
            {
                try { Directory.Delete(smokeDir, true); } catch { }
                if (Directory.Exists(smokeDir)) _log.Warn($"Test-ISO konnte nicht gelöscht werden (Test-VM noch aktiv?): {smokeDir} - bitte manuell entfernen; sie ist KEIN Produktiv-Medium.");
            }
            res.Seconds = (int)sw.Elapsed.TotalSeconds;
        }
        return res;
    }

    /// <summary>Ergebnisdatei des Hyper-V-Tests (JSON-Array, ein einzelnes Objekt wird toleriert; Feldnamen ohne Beachtung der Schreibweise).</summary>
    public static List<SmokeCheck> ReadChecks(string json)
    {
        var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var node = JsonNode.Parse(json);
        if (node is JsonObject single) return new List<SmokeCheck> { single.Deserialize<SmokeCheck>(opt)! };
        if (node is JsonArray arr) return arr.Where(n => n != null).Select(n => n.Deserialize<SmokeCheck>(opt)!).ToList();
        return new List<SmokeCheck>();
    }

    /// <summary>JSON fuer den smoketest-Abschnitt des Build-Ergebnisses.</summary>
    public static JsonObject ToJson(SmokeResult r) => new()
    {
        ["verdict"] = r.Verdict, ["reason"] = r.Reason, ["testIsoDerived"] = r.TestIsoDerived, ["seconds"] = r.Seconds,
        ["checks"] = new JsonArray(r.Checks.Select(c => (JsonNode?)new JsonObject { ["check"] = c.Check, ["result"] = c.Result, ["detail"] = c.Detail }).ToArray())
    };
}
