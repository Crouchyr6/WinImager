namespace WinImager.Core.Drivers;

/// <summary>
/// Öffentlicher CAB-Entpacker für die Treiber-Provider: Adapter auf <see cref="CabTools"/> (reiner C#-Entpacker, kein expand.exe,
/// daher auch ohne Windows lauffähig und testbar). Das Entpacken läuft im Thread-Pool.
/// </summary>
public sealed class CabToolsExtractor : ICabExtractor
{
    public Task<IReadOnlyList<string>> ExtractAsync(string cabPath, string destinationFolder, string? onlyFileName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cabPath)) throw new ArgumentException("CAB-Pfad fehlt.", nameof(cabPath));
        if (string.IsNullOrWhiteSpace(destinationFolder)) throw new ArgumentException("Zielordner fehlt.", nameof(destinationFolder));
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(cabPath)) throw new FileNotFoundException($"CAB-Datei nicht gefunden: {cabPath}", cabPath);
            Directory.CreateDirectory(destinationFolder);
            try { return CabTools.Expand(cabPath, destinationFolder, onlyFileName ?? ""); }
            catch (NotSupportedException) when (OperatingSystem.IsWindows())
            {
                // LZX/Quantum (z. B. Dell WinPE-Pakete): der eigene Entpacker kann nur MSZIP, Windows bringt expand.exe mit.
                return ExpandWithExpandExe(cabPath, destinationFolder, onlyFileName, ct);
            }
        }, ct);
    }

    static IReadOnlyList<string> ExpandWithExpandExe(string cabPath, string dest, string? onlyFileName, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "expand.exe");
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(cabPath);
        psi.ArgumentList.Add("-F:" + (string.IsNullOrEmpty(onlyFileName) ? "*" : onlyFileName));
        psi.ArgumentList.Add(dest);
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("expand.exe konnte nicht gestartet werden.");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using (ct.Register(() => { try { p.Kill(true); } catch { } })) p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) throw new InvalidDataException($"expand.exe fehlgeschlagen (Exitcode {p.ExitCode}): {(outTask.Result + errTask.Result).Trim()}");
        return Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).ToList();
    }
}
