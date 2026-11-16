using System.Text;
using WinImager.Core;

namespace WinImager.Tests;

/// <summary>Ablauf von UsbWriter.Write mit nachgebauten Programmen (PowerShell, diskpart über das Vorbereitungsskript, DISM, bootsect).
/// Laufwerk I: = eingehängte ISO, E: = USB-Stick, beides Testordner.</summary>
public class UsbWriterFlowTests
{
    const long GB = 1000L * 1000 * 1000;

    sealed class FakeExec : IProcessExec
    {
        public int PrepareExit;
        public string IsoLetter = "I";
        public List<string> Calls = new();
        public Action? OnPrepare;
        public Action<string>? OnDism;
        public ProcResult Run(string file, IEnumerable<string> args, int[]? allowed = null, string? activity = null, bool noLogOutput = false, CancellationToken ct = default)
        {
            allowed ??= new[] { 0 };
            var a = args.ToArray();
            int exit = 0; var output = new List<string>();
            if (file == "powershell.exe")
            {
                var script = Encoding.Unicode.GetString(Convert.FromBase64String(a[Array.IndexOf(a, "-EncodedCommand") + 1]));
                if (script.Contains("$img = Mount-DiskImage")) { Calls.Add("mount"); output.Add("WINIMAGER_DRIVE=" + IsoLetter); }
                else if (script.Contains("Dismount-DiskImage")) Calls.Add("dismount");
                else if (script.Contains("diskpart.exe")) { Calls.Add("prepare"); OnPrepare?.Invoke(); exit = PrepareExit; if (exit == 0) output.Add("WINIMAGER_DRIVE=E"); }
                else Calls.Add("other");
            }
            else if (file.EndsWith("Dism.exe", StringComparison.OrdinalIgnoreCase)) { Calls.Add("dism"); OnDism?.Invoke(string.Join(" ", a)); }
            else if (file.EndsWith("bootsect.exe", StringComparison.OrdinalIgnoreCase)) Calls.Add("bootsect " + string.Join(" ", a));
            if (!allowed.Contains(exit)) throw new InvalidOperationException($"{activity} fehlgeschlagen (Exit {exit})");
            return new ProcResult(exit, output.ToArray());
        }
    }

    sealed class Env : IDisposable
    {
        public readonly string Root = ServicingFixtures.TempDir("usbflow-");
        public string Iso => Path.Combine(Root, "I");
        public string Usb => Path.Combine(Root, "E");
        public string IsoFile => Path.Combine(Root, "win.iso");
        public readonly FakeExec Exec = new();
        public readonly BuildLog Log = new();
        public readonly List<string> Lines = new();
        public Env(bool setup = true, bool bootsect = true, long installBytes = 1000)
        {
            Directory.CreateDirectory(Usb);
            File.WriteAllText(IsoFile, "iso");
            void Put(string rel, string text = "x") { var p = Path.Combine(Iso, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            Put(Path.Combine("efi", "boot", "bootx64.efi"));
            Put(Path.Combine("sources", "boot.wim"));
            if (setup) Put("setup.exe");
            if (bootsect) Put(Path.Combine("boot", "bootsect.exe"));
            var wim = Path.Combine(Iso, "sources", "install.wim");
            using (var fs = File.Create(wim)) fs.SetLength(installBytes);
            Log.LineWritten += (_, m) => Lines.Add(m);
        }
        public UsbWriter Writer() => new(Log, Exec, l => Path.Combine(Root, l.ToUpperInvariant()), requireWindows: false);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }

    static UsbDisk Stick(params UsbVolume[] vols) => new(3, "SanDisk Ultra", 32 * GB, "USB", false, false, false, "USBSTOR\\X", vols);

    [Fact]
    public void SchreibtStickUndHaengtIsoAus()
    {
        using var e = new Env();
        var w = e.Writer();
        w.Write(Stick(), e.IsoFile);
        Assert.Equal(new[] { "mount", "prepare", "bootsect /nt60 E: /force /mbr", "dismount" }, e.Exec.Calls);
        Assert.True(File.Exists(Path.Combine(e.Usb, "setup.exe")));
        Assert.True(File.Exists(Path.Combine(e.Usb, "sources", "install.wim")));
        Assert.True(File.Exists(Path.Combine(e.Usb, "efi", "boot", "bootx64.efi")));
        Assert.True(w.DiskErased);
        Assert.Contains(e.Lines, l => l.Contains("UEFI und BIOS"));
    }

    [Theory]
    [InlineData(5, "geändert")]
    [InlineData(7, "ISO liegt")]
    public void IdentitaetOderIsoAufStickBrichtOhneLoeschenAb(int exit, string text)
    {
        using var e = new Env();
        e.Exec.PrepareExit = exit;
        var w = e.Writer();
        var ex = Assert.Throws<InvalidOperationException>(() => w.Write(Stick(), e.IsoFile));
        Assert.Contains(text, ex.Message);
        Assert.Contains("nichts gelöscht", ex.Message);
        Assert.False(w.DiskErased);
        Assert.Equal("dismount", e.Exec.Calls.Last());
        Assert.Empty(Directory.GetFileSystemEntries(e.Usb));
    }

    [Fact]
    public void DiskpartFehlerMeldetMoeglicherweiseGeloescht()
    {
        using var e = new Env();
        e.Exec.PrepareExit = 6;
        var w = e.Writer();
        var ex = Assert.Throws<InvalidOperationException>(() => w.Write(Stick(), e.IsoFile));
        Assert.Contains("möglicherweise bereits gelöscht", ex.Message);
        Assert.True(w.DiskErased);
        Assert.Equal("dismount", e.Exec.Calls.Last());
    }

    [Fact]
    public void GrosseInstallWimWirdGeteilt()
    {
        using var e = new Env(installBytes: UsbWriter.Fat32MaxFileBytes + 1);   // sparse
        string? dismArgs = null;
        e.Exec.OnDism = a => { dismArgs = a; File.WriteAllText(Path.Combine(e.Usb, "sources", "install.swm"), "swm"); };
        e.Writer().Write(Stick(), e.IsoFile);
        Assert.Contains("dism", e.Exec.Calls);
        Assert.Contains("/Split-Image", dismArgs);
        Assert.Contains("install.swm", dismArgs);
        Assert.Contains("/FileSize:3800", dismArgs);
        Assert.False(File.Exists(Path.Combine(e.Usb, "sources", "install.wim")));
    }

    [Fact]
    public void AbbruchVorDemLoeschenAendertNichts()
    {
        using var e = new Env();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var w = e.Writer();
        Assert.ThrowsAny<OperationCanceledException>(() => w.Write(Stick(), e.IsoFile, cts.Token));
        Assert.DoesNotContain("prepare", e.Exec.Calls);
        Assert.False(w.DiskErased);
        Assert.Equal("dismount", e.Exec.Calls.Last());
    }

    [Fact]
    public void AbbruchWaehrendDiskpartWirdErstDanachAusgewertet()
    {
        using var e = new Env();
        using var cts = new CancellationTokenSource();
        e.Exec.OnPrepare = cts.Cancel;   // Abbruch-Knopf während diskpart
        var w = e.Writer();
        Assert.ThrowsAny<OperationCanceledException>(() => w.Write(Stick(), e.IsoFile, cts.Token));
        Assert.Contains("prepare", e.Exec.Calls);   // diskpart lief zu Ende
        Assert.True(w.DiskErased);
        Assert.Equal("dismount", e.Exec.Calls.Last());
    }

    [Fact]
    public void UnvollstaendigerStickWirdGemeldet()
    {
        using var e = new Env(setup: false);
        var ex = Assert.Throws<InvalidOperationException>(() => e.Writer().Write(Stick(), e.IsoFile));
        Assert.Contains("unvollständig", ex.Message);
        Assert.Contains("setup.exe", ex.Message);
    }

    [Fact]
    public void OhneBootsectNurUefi()
    {
        using var e = new Env(bootsect: false);
        e.Writer().Write(Stick(), e.IsoFile);
        Assert.DoesNotContain(e.Exec.Calls, c => c.StartsWith("bootsect"));
        Assert.Contains(e.Lines, l => l.Contains("startfähig (UEFI)"));
    }

    [Fact]
    public void IsoAufDemZielStickWirdVorDemEinhaengenAbgelehnt()
    {
        using var e = new Env();
        var disk = Stick(new UsbVolume("D", "STICK", 32 * GB, 20 * GB));
        Assert.True(UsbWriter.IsoOnDisk(disk, @"D:\Images\win.iso"));
        Assert.True(UsbWriter.IsoOnDisk(disk, @"d:\win.iso"));
        Assert.False(UsbWriter.IsoOnDisk(disk, @"C:\win.iso"));
        Assert.False(UsbWriter.IsoOnDisk(disk, @"\\server\share\win.iso"));
        var ex = Assert.Throws<InvalidOperationException>(() => e.Writer().Write(disk, @"D:\Images\win.iso"));
        Assert.Contains("ISO liegt", ex.Message);
        Assert.Empty(e.Exec.Calls);
    }

    [Fact]
    public void ZusatzbestaetigungBeiGrossenOderBelegtenDatentraegern()
    {
        Assert.False(Stick().NeedsExtraConfirm);
        Assert.False(Stick(new UsbVolume("E", "", 32 * GB, 31_600_000_000)).NeedsExtraConfirm);   // ~0,4 GB belegt
        Assert.True(Stick(new UsbVolume("E", "FOTOS", 32 * GB, 2 * GB)).NeedsExtraConfirm);
        Assert.True((Stick() with { SizeBytes = 250 * GB }).NeedsExtraConfirm);
        Assert.Equal("E: \"FOTOS\" 30 GB belegt", Stick(new UsbVolume("E", "FOTOS", 32 * GB, 2 * GB)).ContentText);
        Assert.Equal("keine Partitionen erkannt", Stick().ContentText);
    }

    [Fact]
    public void DatentraegerlisteMitVolumes()
    {
        var json = "WINIMAGER_DISKS=[{\"Number\":2,\"FriendlyName\":\"Stick \\u0026 Co\",\"Size\":32000000000,\"BusType\":\"USB\",\"IsBoot\":false,\"IsSystem\":false,\"IsOffline\":false,\"UniqueId\":\"U\"," +
                   "\"Volumes\":[{\"Letter\":\"E\",\"Label\":\"DATEN\",\"Size\":31000000000,\"Free\":1000000000},{\"Letter\":\"\\u0000\",\"Label\":\"\",\"Size\":100000000,\"Free\":0}]}]";
        var d = Assert.Single(UsbWriter.ParseDiskList(new[] { json }));
        Assert.Equal("Stick & Co", d.FriendlyName);
        Assert.Equal(2, d.VolumeList.Count);
        Assert.Equal("E", d.VolumeList[0].Letter);
        Assert.Equal("", d.VolumeList[1].Letter);   // ohne Laufwerksbuchstabe ([char]0)
        Assert.True(d.NeedsExtraConfirm);
    }
}
