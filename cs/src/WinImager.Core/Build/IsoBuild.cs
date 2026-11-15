using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Medium fertigstellen (Port von IsoBuild.ps1): ei.cfg, Marker, WIM splitten, ISO mit oscdimg, Manifest.</summary>
public sealed class IsoBuilder
{
    /// <summary>FAT32-Dateigrenze: 4 GiB - 1 Byte.</summary>
    public const long Fat32MaxFileBytes = 4294967295;

    readonly BuildLog _log;
    readonly ProcessRunner _runner;
    readonly DismTool _dism;

    public IsoBuilder(BuildLog log, ProcessRunner runner, DismTool dism) { _log = log; _runner = runner; _dism = dism; }

    // ---------- rein, testbar ----------

    /// <summary>Retail = Setup fragt nicht nach OEM-Key; der generische Key kommt per Unattend.</summary>
    public static string NewEiCfgContent(string keyMode)
    {
        var channel = keyMode switch
        {
            "none" => "OEM",
            "generic-pro" => "Retail",
            _ => throw new ArgumentException($"Ungültiger productKey.mode '{keyMode}' (erlaubt: none, generic-pro).", nameof(keyMode))
        };
        return $"[EditionID]\r\nProfessional\r\n[Channel]\r\n{channel}\r\n[VL]\r\n0\r\n";
    }

    public static bool GetWimSplitDecision(long wimSizeBytes, string mode) => mode switch
    {
        "always" => true,
        "never" => false,
        "auto" => wimSizeBytes > Fat32MaxFileBytes,
        _ => throw new ArgumentException($"Ungültiger iso.splitWim '{mode}' (erlaubt: auto, always, never).", nameof(mode))
    };

    /// <summary>Kommandozeile fuer oscdimg: UDF, BIOS+UEFI-bootfaehig, ohne "Press any key"-Abfrage.</summary>
    public static string[] GetOscdimgArguments(AdkTools tools, string mediaDir, string isoPath, string label)
    {
        var boot = $"-bootdata:2#p0,e,b\"{tools.Etfsboot}\"#pEF,e,b\"{tools.EfisysNP}\"";
        return new[] { "-m", "-o", "-u2", "-udfver102", "-l" + label, boot, ProcessRunner.Quote(mediaDir), ProcessRunner.Quote(isoPath) };
    }

    /// <summary>Dateien &gt; 4 GiB (FAT32-Stick-Grenze) im Medium.</summary>
    public static IReadOnlyList<FileInfo> FindOversizedFiles(string mediaDir)
        => new DirectoryInfo(mediaDir).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Length > Fat32MaxFileBytes).ToList();

    /// <summary>Build-Logordner (Name = Zeitstempel): die neuesten <paramref name="keep"/> bleiben.</summary>
    public static void RemoveOldBuildLogs(string logRoot, int keep = 10)
    {
        if (!Directory.Exists(logRoot)) return;
        var dirs = new DirectoryInfo(logRoot).GetDirectories().OrderByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase).Skip(keep);
        foreach (var d in dirs) { try { d.Delete(true); } catch { /* bewusst ignoriert wie -ErrorAction SilentlyContinue */ } }
    }

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Manifest neben der ISO: Versionen, KB-Liste, Hashes. Keine Geheimnisse, keine Agent-Inhalte.</summary>
    public static void WriteBuildManifest(string path, JsonNode data)
        => File.WriteAllText(path, data.ToJsonString(Pretty), new UTF8Encoding(false));

    // ---------- Medium ----------

    /// <summary>ei.cfg, Marker; entfernt eine eventuell vorhandene autounattend.xml (Sicherheit).</summary>
    public void WriteMediaFiles(string mediaDir, WinImagerConfig config)
    {
        Directory.CreateDirectory(Path.Combine(mediaDir, "sources"));
        File.WriteAllText(Path.Combine(mediaDir, "sources", "ei.cfg"), NewEiCfgContent(config.Str("productKey.mode", "generic-pro")), Encoding.ASCII);
        var tel = Path.Combine(mediaDir, "WinImager");
        Directory.CreateDirectory(tel);
        File.WriteAllText(Path.Combine(tel, "media.marker"), "WinImager Windows 11 Pro media " + DateTime.Now.ToString("s"), Encoding.ASCII);
        foreach (var n in new[] { "autounattend.xml", "Autounattend.xml" })
        {
            var p = Path.Combine(mediaDir, n);
            if (File.Exists(p)) { File.Delete(p); _log.Warn("autounattend.xml aus dem Medium entfernt (Sicherheitsabfrage läuft über den Wrapper)."); }
        }
    }

    /// <summary>Teilt install.wim in install*.swm (DISM /Split-Image) und loescht die WIM. Liefert die Zahl der SWM-Dateien.</summary>
    public int SplitInstallWim(string mediaDir, int sizeMb)
    {
        var wim = Path.Combine(mediaDir, "sources", "install.wim");
        var swm = Path.Combine(mediaDir, "sources", "install.swm");
        _dism.Invoke(new[] { "/Split-Image", ProcessRunner.Option("/ImageFile", wim), ProcessRunner.Option("/SWMFile", swm), $"/FileSize:{sizeMb}" }, "Split-Image");
        File.Delete(wim);
        return new DirectoryInfo(Path.Combine(mediaDir, "sources")).GetFiles("install*.swm").Length;
    }

    /// <summary>Erzeugt die ISO mit oscdimg und liefert die Datei.</summary>
    public FileInfo NewIso(AdkTools tools, string mediaDir, string isoPath, string label)
    {
        foreach (var f in new[] { tools.Oscdimg, tools.Etfsboot, tools.EfisysNP })
            if (!File.Exists(f)) throw new InvalidOperationException($"ADK-Datei fehlt: {f}");
        var dir = Path.GetDirectoryName(Path.GetFullPath(isoPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(isoPath)) File.Delete(isoPath);
        _runner.Run(tools.Oscdimg, GetOscdimgArguments(tools, mediaDir, isoPath, label), activity: "oscdimg");
        if (!File.Exists(isoPath)) throw new InvalidOperationException("ISO wurde nicht erzeugt.");
        return new FileInfo(isoPath);
    }
}
