using System.Diagnostics;

namespace WinImager.Core;

/// <summary>Zustand der ADK-Installation: Deployment Tools (dism, oscdimg) und WinPE-Add-on getrennt.</summary>
public sealed record AdkState(bool AdkFound, bool PeAddonFound)
{
    public bool Complete => AdkFound && PeAddonFound;
}

public sealed record AdkInstallResult(AdkState After, IReadOnlyList<string> Attempted, IReadOnlyList<string> Failed);

/// <summary>Installiert fehlende ADK-Teile über winget (Microsoft.WindowsADK, dann Microsoft.ADKPEAddon).
/// Ob es geklappt hat, entscheidet allein die erneute Erkennung, nicht der Exitcode (winget-Pakete des ADK sind zeitweise defekt).</summary>
public static class AdkInstaller
{
    public const string AdkId = "Microsoft.WindowsADK";
    public const string PeAddonId = "Microsoft.ADKPEAddon";
    public const string HelpUrl = "https://learn.microsoft.com/windows-hardware/get-started/adk-install";

    public static AdkState Detect(string adkRoot = "auto", Func<string?>? kitsRootReader = null, Func<string, bool>? fileExists = null)
    {
        var t = DismTool.FindAdk(adkRoot, kitsRootReader, fileExists);
        if (t == null) return new AdkState(false, false);
        var pe = fileExists != null ? fileExists(t.WinPEOCs) : Directory.Exists(t.WinPEOCs);
        return new AdkState(true, pe);
    }

    /// <summary>Fehlende winget-Pakete in der nötigen Reihenfolge (das Add-on setzt das ADK voraus).</summary>
    public static IReadOnlyList<string> MissingPackages(AdkState s)
    {
        var l = new List<string>();
        if (!s.AdkFound) l.Add(AdkId);
        if (!s.PeAddonFound) l.Add(PeAddonId);
        return l;
    }

    public static string[] WingetArguments(string id)
        => new[] { "install", "--id", id, "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements" };

    /// <param name="run">Führt winget mit den Argumenten aus und liefert den Exitcode (Ausgabe über das Fortschrittsobjekt).</param>
    /// <param name="detectAfter">Erkennung nach der Installation.</param>
    public static async Task<AdkInstallResult> InstallAsync(AdkState before,
        Func<string[], IProgress<string>?, CancellationToken, Task<int>> run, Func<AdkState> detectAfter,
        IProgress<string>? log, CancellationToken ct)
    {
        var attempted = new List<string>(); var failed = new List<string>();
        foreach (var id in MissingPackages(before))
        {
            ct.ThrowIfCancellationRequested();
            attempted.Add(id);
            log?.Report($"Installiere {id} (das kann einige Minuten dauern) ...");
            int code;
            try { code = await run(WingetArguments(id), log, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Report($"winget konnte nicht gestartet werden: {ex.Message}");
                failed.Add(id); continue;
            }
            log?.Report($"winget ({id}) beendet mit Exitcode {code}.");
            if (code != 0) failed.Add(id);
        }
        return new AdkInstallResult(detectAfter(), attempted, failed);
    }

    /// <summary>Startet winget und leitet die Ausgabe zeilenweise an das Fortschrittsobjekt.</summary>
    public static async Task<int> RunWingetAsync(string[] args, IProgress<string>? log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("winget wurde nicht gefunden (Windows-Paketmanager fehlt).");
        void Pump(StreamReader r) { _ = Task.Run(async () => { string? l; while ((l = await r.ReadLineAsync().ConfigureAwait(false)) != null) if (l.Trim().Length > 1) log?.Report(l.TrimEnd()); }); }
        Pump(p.StandardOutput); Pump(p.StandardError);
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return p.ExitCode;
    }
}
