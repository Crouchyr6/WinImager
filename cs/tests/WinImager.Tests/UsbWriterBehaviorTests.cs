using WinImager.Core;

namespace WinImager.Tests;

/// <summary>Verhaltenstests für UsbWriter mit realen Ausgaben: die JSON-Zeilen unten stammen aus echten pwsh-7.4-Läufen von
/// UsbWriter.ListScript gegen nachgebaute Get-Disk-Daten (0, 1 und 3 Datenträger, mit Volumes; Stand Arbeitsbaum nach 9093ca9). Die Windows-PowerShell-5.1-Variante
/// (escapt &amp; &lt; &gt; ' als \u00XX) ist von Hand nachgebildet, nicht unter Windows aufgenommen.</summary>
public class UsbWriterBehaviorTests
{
    const long GB = 1000L * 1000 * 1000;
    const long MiB = 1024L * 1024;
    const long GiB = 1024L * MiB;

    static UsbDisk Stick(long size = 32 * GB, string id = "USBSTOR\\X")
        => new(3, "SanDisk Ultra", size, "USB", false, false, false, id);

    // ---------- ParseDiskList mit echter pwsh-Ausgabe ----------

    const string Pwsh0 = "WINIMAGER_DISKS=[]";
    const string Pwsh1 = """WINIMAGER_DISKS=[{"Number":1,"FriendlyName":"Intenso Speed Line","Size":31457280000,"BusType":"USB","IsBoot":false,"IsSystem":false,"IsOffline":false,"UniqueId":"USBSTOR\\DISK&VEN_INTENSO\\0123","Volumes":[]}]""";
    const string Pwsh3 = """WINIMAGER_DISKS=[{"Number":0,"FriendlyName":"Samsung SSD 980","Size":1000204886016,"BusType":"NVMe","IsBoot":true,"IsSystem":true,"IsOffline":false,"UniqueId":"eui.0025","Volumes":[{"Letter":"C","Label":"Windows","Size":999000000000,"Free":500000000000},{"Letter":"","Label":"Recovery","Size":700000000,"Free":100000000}]},{"Number":2,"FriendlyName":" Größe & \"Sticks\" <Ä> \\ ’ ","Size":64023257088,"BusType":"USB","IsBoot":false,"IsSystem":false,"IsOffline":false,"UniqueId":"USBSTOR\\DISK&VEN_A&PROD_B\\1&2","Volumes":[{"Letter":"E","Label":"Fotos & \"Urlaub\" Ü","Size":64000000000,"Free":10000000000}]},{"Number":5,"FriendlyName":"WD Elements","Size":2000398934016,"BusType":"USB","IsBoot":false,"IsSystem":false,"IsOffline":false,"UniqueId":"","Volumes":[]}]""";
    // Windows PowerShell 5.1 escapt HTML-sensible Zeichen und formatiert ohne -Compress-Unterschiede gleich (nachgebildet)
    const string Ps51Escaped = """WINIMAGER_DISKS=[{"Number":2,"FriendlyName":"Gr\u00f6\u00dfe \u0026 \"Sticks\" \u003c\u00c4\u003e it\u0027s","Size":64023257088,"BusType":"USB","IsBoot":false,"IsSystem":false,"IsOffline":false,"UniqueId":"USBSTOR\\DISK\u0026VEN_A"}]""";

    const string Iso = @"C:\ISO\win11.iso";

    [Fact]
    public void KeinDatentraeger_LeereListe()
    {
        Assert.Empty(UsbWriter.ParseDiskList(new[] { Pwsh0 }));
        Assert.Empty(UsbWriter.Eligible(UsbWriter.ParseDiskList(new[] { Pwsh0 })));
    }

    [Fact]
    public void EinDatentraeger_AlsArray_OhneVolumes()
    {
        var d = Assert.Single(UsbWriter.ParseDiskList(new[] { "", Pwsh1, "" }));
        Assert.Equal((1, "Intenso Speed Line", 31457280000L, "USB", "USBSTOR\\DISK&VEN_INTENSO\\0123"), (d.Number, d.FriendlyName, d.SizeBytes, d.BusType, d.UniqueId));
        Assert.False(d.IsBoot || d.IsSystem || d.IsOffline);
        Assert.Empty(d.VolumeList);
        Assert.Equal("keine Partitionen erkannt", d.ContentText);
        Assert.False(d.NeedsExtraConfirm);
        Assert.True(UsbWriter.IsEligible(d, out _));
    }

    [Fact]
    public void DreiDatentraeger_SonderzeichenVolumesUndLeereUniqueId()
    {
        var ds = UsbWriter.ParseDiskList(new[] { "WARNUNG: irgendwas", Pwsh3 });
        Assert.Equal(new[] { 0, 2, 5 }, ds.Select(d => d.Number));
        Assert.Equal("Größe & \"Sticks\" <Ä> \\ ’", ds[1].FriendlyName);   // getrimmt, Rest unverändert
        Assert.Equal("USBSTOR\\DISK&VEN_A&PROD_B\\1&2", ds[1].UniqueId);
        Assert.Equal("", ds[2].UniqueId);                                   // $null -> [string] -> ""
        Assert.Equal(new UsbVolume("E", "Fotos & \"Urlaub\" Ü", 64000000000, 10000000000), Assert.Single(ds[1].VolumeList));
        Assert.Equal("E: \"Fotos & \"Urlaub\" Ü\" 54 GB belegt", ds[1].ContentText);
        Assert.True(ds[1].NeedsExtraConfirm);                                // 54 GB belegt > 1 GB
        Assert.Equal(2, ds[0].VolumeList.Count);
        Assert.Equal("", ds[0].VolumeList[1].Letter);                        // Volume ohne Buchstabe
        Assert.Equal("C: \"Windows\" 499 GB belegt, \"Recovery\" 600 MB belegt", ds[0].ContentText);
        var ok = Assert.Single(UsbWriter.Eligible(ds));
        Assert.Equal(2, ok.Number);
        Assert.False(UsbWriter.IsEligible(ds[0], out var r0)); Assert.Contains("NVMe", r0);
        Assert.False(UsbWriter.IsEligible(ds[2], out var r2)); Assert.Contains("Festplatte", r2);
    }

    [Fact]
    public void Ps51Escaping_UndNullZeichenImBuchstaben()
    {
        var d = Assert.Single(UsbWriter.ParseDiskList(new[] { Ps51Escaped }));
        Assert.Equal("Größe & \"Sticks\" <Ä> it's", d.FriendlyName);
        Assert.Equal("USBSTOR\\DISK&VEN_A", d.UniqueId);
        Assert.Empty(d.VolumeList);   // ohne "Volumes"-Feld
        // [string][char]0 ergibt in PowerShell "\0" - wird beim Einlesen entfernt
        var v = Assert.Single(Assert.Single(UsbWriter.ParseDiskList(new[] {
            """WINIMAGER_DISKS={"Number":4,"Size":16000000000,"BusType":"USB","UniqueId":"U","Volumes":{"Letter":"\u0000","Label":"","Size":100,"Free":50}}""" })).VolumeList);
        Assert.Equal(new UsbVolume("", "", 100, 50), v);
    }

    [Fact]
    public void LetzteMarkerzeileGilt_UndKaputtesJsonWirft()
    {
        Assert.Single(UsbWriter.ParseDiskList(new[] { Pwsh3, "  " + Pwsh1 + "  " }));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => UsbWriter.ParseDiskList(new[] { "WINIMAGER_DISKS=[{\"Number\":1," }));
        Assert.Empty(UsbWriter.ParseDiskList(new[] { "WINIMAGER_DISKS=null" }));
    }

    // ---------- Grenzwerte ----------

    [Fact]
    public void IsEligible_Grenzen()
    {
        Assert.True(UsbWriter.IsEligible(Stick(size: 7_500_000_000), out _));              // genau MinBytes: erlaubt
        Assert.True(UsbWriter.IsEligible(Stick(size: 8 * GB), out _));
        Assert.False(UsbWriter.IsEligible(Stick(size: 7_500_000_000 - 1), out var r1)); Assert.Contains("zu klein", r1);
        Assert.True(UsbWriter.IsEligible(Stick(size: 512 * GiB), out _));                   // genau 512 GiB: erlaubt
        Assert.False(UsbWriter.IsEligible(Stick(size: 512 * GiB + 1), out var r2)); Assert.Contains("zu groß", r2);
        Assert.True(UsbWriter.IsEligible(Stick() with { BusType = "usb" }, out _));          // Groß/Klein egal
        Assert.False(UsbWriter.IsEligible(Stick(id: ""), out var r3)); Assert.Contains("UniqueId", r3);
    }

    [Fact]
    public void ZusatzbestaetigungGrenzen()
    {
        Assert.False(Stick(size: 128 * GB).NeedsExtraConfirm);
        Assert.True(Stick(size: 128 * GB + 1).NeedsExtraConfirm);
        Assert.False((Stick() with { Volumes = new[] { new UsbVolume("E", "", 2 * GB, 1 * GB) } }).NeedsExtraConfirm);       // genau 1 GB belegt
        Assert.True((Stick() with { Volumes = new[] { new UsbVolume("E", "", 2 * GB, 1 * GB - 1) } }).NeedsExtraConfirm);
        Assert.Equal(0, new UsbVolume("E", "", 1, 5).UsedBytes);                                                            // Free > Size
    }

    [Fact]
    public void IsoOnDisk_NurUeberLaufwerksbuchstabe()
    {
        var d = Stick() with { Volumes = new[] { new UsbVolume("E", "X", 1, 1), new UsbVolume("", "Y", 1, 1) } };
        Assert.True(UsbWriter.IsoOnDisk(d, @"E:\win.iso"));
        Assert.True(UsbWriter.IsoOnDisk(d, @"  e:\x\win.iso"));
        Assert.False(UsbWriter.IsoOnDisk(d, @"D:\win.iso"));
        Assert.False(UsbWriter.IsoOnDisk(d, @"\\server\share\win.iso"));
        Assert.False(UsbWriter.IsoOnDisk(Stick(), @"E:\win.iso"));          // ohne Volume-Info keine Erkennung (Skript prüft erneut, Exit 7)
    }

    [Fact]
    public void PartitionBytes_Bei8GBUndAnDerFat32Grenze()
    {
        Assert.Equal(7621 * MiB, UsbWriter.PartitionBytes(8 * GB));                // 7629,39 MiB - 8 MiB, abgerundet
        Assert.Equal(7625 * MiB, UsbWriter.PartitionBytes(8_004_000_000));
        Assert.Equal(7144 * MiB, UsbWriter.PartitionBytes(7_500_000_000));
        Assert.Contains("'create partition primary size=7621'", UsbWriter.BuildPrepareScript(Stick(size: 8 * GB), Iso));
        Assert.Equal(UsbWriter.Fat32PartitionBytes, UsbWriter.PartitionBytes(UsbWriter.Fat32PartitionBytes + 8 * MiB));
        Assert.Equal(UsbWriter.Fat32PartitionBytes - MiB, UsbWriter.PartitionBytes(UsbWriter.Fat32PartitionBytes + 8 * MiB - 1));
        Assert.Equal(UsbWriter.Fat32PartitionBytes, UsbWriter.PartitionBytes(512 * GiB));
    }

    [Fact]
    public void Volumebezeichnung_Grenzen()
    {
        Assert.Contains("label=ABCDEFGHIJK'", UsbWriter.BuildPrepareScript(Stick(), Iso, "ABCDEFGHIJK"));
        Assert.Throws<ArgumentException>(() => UsbWriter.BuildPrepareScript(Stick(), Iso, "ABCDEFGHIJKL"));
        Assert.Throws<ArgumentException>(() => UsbWriter.BuildPrepareScript(Stick(), Iso, ""));
        Assert.Throws<ArgumentException>(() => UsbWriter.BuildPrepareScript(Stick(), Iso, "A B"));
        Assert.Throws<ArgumentException>(() => UsbWriter.BuildPrepareScript(Stick(), Iso, "A'; clean"));
    }

    [Fact]
    public void PrepareScript_PruefungenStehenVorDiskpart()
    {
        var s = UsbWriter.BuildPrepareScript(Stick(size: 64 * GB), @"E:\win.iso");
        var dp = s.IndexOf("diskpart.exe", StringComparison.Ordinal);
        Assert.Contains("[int64]$d.Size -ne 64000000000", s);
        Assert.Contains("$d.IsOffline) { exit 5 }", s);
        Assert.True(s.IndexOf("exit 5", StringComparison.Ordinal) < dp);
        Assert.True(s.IndexOf("exit 7", StringComparison.Ordinal) < dp);
        Assert.Contains("$iso = " + PsText.Literal("E:\\win.iso"), s);
        Assert.True(s.IndexOf("$ErrorActionPreference = 'Continue'", StringComparison.Ordinal) < dp);
    }

    // ---------- Quoting in erzeugten PowerShell-Skripten ----------

    [Fact]
    public void AsciiHochkommaUndSonderzeichenInUniqueIdBleibenLiteral()
    {
        var s = UsbWriter.BuildPrepareScript(Stick(id: "USBSTOR\\Disk&Ven_It's&Prod_A B\\0123$x `n"), "C:\\ISO\\it's $(x).iso");
        Assert.Contains("-cne " + PsText.Literal("USBSTOR\\Disk&Ven_It's&Prod_A B\\0123$x `n") + " -or", s);
        Assert.Contains("$iso = " + PsText.Literal("C:\\ISO\\it's $(x).iso"), s);
        Assert.DoesNotContain("It's", s);   // der Wert selbst steht nicht im Skripttext
    }

    /// <summary>Regressionstest: PowerShell beendet '…'-Strings auch an typografischen Hochkommas (‘ ’ ‚ ‛). Früher führte eine präparierte
    /// UniqueId wie "X’) {}; Write-Output PWNED; …" Code aus und umging die Prüfung (mit pwsh nachgewiesen). Werte werden jetzt Base64-kodiert eingebettet.</summary>
    [Fact]
    public void TypografischesHochkommaWirdMaskiert_PrepareScript()
    {
        var s = UsbWriter.BuildPrepareScript(Stick(id: "X’) {}; Write-Output PWNED; if (’1’ -eq ’2"), "C:\\ISO\\Marcel’s Win11.iso");
        Assert.DoesNotContain("’", s);   // kein typografisches Hochkomma (und kein anderes Zeichen des Werts) im Skripttext
        Assert.DoesNotContain("PWNED", s);
        Assert.Contains(PsText.Literal("C:\\ISO\\Marcel’s Win11.iso"), s);
    }

    [Fact]
    public void TypografischesHochkommaWirdMaskiert_MountUndDismount()
    {
        Assert.DoesNotContain("’", ImageTools.BuildMountScript("C:\\ISO\\Marcel’s Win11.iso"));
        Assert.DoesNotContain("’", ImageTools.BuildDismountScript("C:\\ISO\\Marcel’s Win11.iso"));
        Assert.Contains(PsText.Literal("C:\\ISO\\Marcel’s Win11.iso"), ImageTools.BuildMountScript("C:\\ISO\\Marcel’s Win11.iso"));
    }

    // ---------- Write() mit nachgebauter Prozessausführung (Exitcodes der Skripte) ----------

    sealed class FakeExec : IProcessExec
    {
        public readonly List<string> Calls = new();
        public int PrepExit = 0; public string? PrepDrive = "E";
        public ProcResult Run(string file, IEnumerable<string> args, int[]? allowed = null, string? activity = null, bool noLogOutput = false, CancellationToken ct = default)
        {
            Calls.Add(activity ?? file);
            var (rc, outp) = activity switch
            {
                "ISO einhängen" => (0, new[] { "WINIMAGER_DRIVE=G" }),
                "USB-Stick vorbereiten" => (PrepExit, PrepDrive == null ? new[] { "diskpart: ok" } : new[] { "diskpart: ok", "WINIMAGER_DRIVE=" + PrepDrive }),
                _ => (0, Array.Empty<string>())
            };
            if (!(allowed ?? new[] { 0 }).Contains(rc)) throw new InvalidOperationException($"{activity} fehlgeschlagen (Exit {rc}).");
            return new ProcResult(rc, outp);
        }
    }

    static (string iso, string media, string target) Medium(string root)
    {
        var media = Path.Combine(root, "G"); var target = Path.Combine(root, "E");
        foreach (var f in new[] { "efi/boot/bootx64.efi", "sources/boot.wim", "sources/install.wim", "setup.exe" })
        { var p = Path.Combine(media, f); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, f); }
        Directory.CreateDirectory(target);
        var iso = Path.Combine(root, "win.iso"); File.WriteAllText(iso, "iso");
        return (iso, media, target);
    }

    [Theory]
    [InlineData(5, false, "nichts gelöscht")]
    [InlineData(7, false, "nichts gelöscht")]
    [InlineData(6, true, "diskpart")]
    [InlineData(4, true, "keinen Laufwerksbuchstaben")]
    [InlineData(1, false, "fehlgeschlagen (Exit 1)")]   // z. B. Get-Disk findet die Nummer nicht / ParserError
    public void Write_ExitcodesDesVorbereitungsskripts(int exit, bool erased, string msg)
    {
        var root = ServicingFixtures.TempDir("usbw-");
        try
        {
            var (iso, _, target) = Medium(root);
            var exec = new FakeExec { PrepExit = exit, PrepDrive = exit == 4 ? null : "E" };
            var w = new UsbWriter(new BuildLog(), exec, l => Path.Combine(root, l), requireWindows: false);
            var ex = Assert.Throws<InvalidOperationException>(() => w.Write(Stick(), iso));
            Assert.Contains(msg, ex.Message);
            if (exit != 1) Assert.Equal(erased, w.DiskErased);
            Assert.Equal("ISO aushängen", exec.Calls.Last());                 // ISO wird in jedem Fall ausgehängt
            Assert.Empty(Directory.EnumerateFileSystemEntries(target));       // nichts kopiert
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Write_Erfolg_KopiertUndPrueftVollstaendigkeit()
    {
        var root = ServicingFixtures.TempDir("usbw-");
        try
        {
            var (iso, _, target) = Medium(root);
            var exec = new FakeExec();
            var w = new UsbWriter(new BuildLog(), exec, l => Path.Combine(root, l), requireWindows: false);
            w.Write(Stick(), iso);
            Assert.True(w.DiskErased);
            Assert.Empty(UsbWriter.MissingOnTarget(target));
            Assert.Equal(new[] { "ISO einhängen", "USB-Stick vorbereiten", "ISO aushängen" }, exec.Calls);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Write_IsoAufDemStick_WirdVorJedemProzessAbgelehnt()
    {
        var exec = new FakeExec();
        var w = new UsbWriter(new BuildLog(), exec, null, requireWindows: false);
        var d = Stick() with { Volumes = new[] { new UsbVolume("E", "", 1, 1) } };
        Assert.Throws<InvalidOperationException>(() => w.Write(d, @"E:\win.iso"));
        Assert.Empty(exec.Calls);
    }

    [Fact]
    public void MissingOnTarget_MeldetFehlendeTeile()
    {
        var root = ServicingFixtures.TempDir("usbm-");
        try
        {
            Assert.Equal(4, UsbWriter.MissingOnTarget(root).Count);
            Directory.CreateDirectory(Path.Combine(root, "sources"));
            File.WriteAllText(Path.Combine(root, "sources", "install.swm"), "x");
            Assert.DoesNotContain(@"sources\install.wim/.swm", UsbWriter.MissingOnTarget(root));
        }
        finally { Directory.Delete(root, true); }
    }

    // ---------- PlanCopy ----------

    static void Sparse(string path, long len)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path); fs.SetLength(len);
    }

    [Fact]
    public void PlanCopy_GenauFat32MaximumWirdKopiertNichtGeteilt()
    {
        var root = ServicingFixtures.TempDir("usbb-");
        try
        {
            Sparse(Path.Combine(root, "sources", "install.wim"), UsbWriter.Fat32MaxFileBytes);   // 4 GiB - 1
            Sparse(Path.Combine(root, "sources", "other.esd"), UsbWriter.Fat32MaxFileBytes);
            var plan = UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes);
            Assert.Null(plan.WimToSplit);
            Assert.Equal(2, plan.Files.Count);
            Assert.Equal(2 * UsbWriter.Fat32MaxFileBytes, plan.TotalBytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PlanCopy_InstallWimMitGrossschreibungWirdGeteilt_InstallEsdNicht()
    {
        var root = ServicingFixtures.TempDir("usbb-");
        try
        {
            Sparse(Path.Combine(root, "sources", "INSTALL.WIM"), UsbWriter.Fat32MaxFileBytes + 1);
            Assert.EndsWith("INSTALL.WIM", UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes).WimToSplit);
            File.Delete(Path.Combine(root, "sources", "INSTALL.WIM"));
            Sparse(Path.Combine(root, "sources", "install.esd"), UsbWriter.Fat32MaxFileBytes + 1);
            Assert.Throws<InvalidOperationException>(() => UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes));
            File.Delete(Path.Combine(root, "sources", "install.esd"));
            Sparse(Path.Combine(root, "x", "sources", "install.wim"), UsbWriter.Fat32MaxFileBytes + 1);   // nur im Wurzel-sources teilen
            Assert.Throws<InvalidOperationException>(() => UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PlanCopy_VerschachtelteOrdnerUndLeererOrdner()
    {
        var root = ServicingFixtures.TempDir("usbb-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "leer", "auch leer"));
            File.WriteAllText(Path.Combine(root, "setup.exe"), "abc");
            Directory.CreateDirectory(Path.Combine(root, "efi", "microsoft", "boot", "fonts"));
            File.WriteAllText(Path.Combine(root, "efi", "microsoft", "boot", "fonts", "segoe_slboot.ttf"), "12345");
            Directory.CreateDirectory(Path.Combine(root, "sources", "de-de"));
            File.WriteAllText(Path.Combine(root, "sources", "de-de", "setup.exe.mui"), "1");
            var plan = UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes);
            Assert.Equal(3, plan.Files.Count);
            Assert.Equal(9, plan.TotalBytes);
            Assert.Contains(plan.Files, f => f.Relative == Path.Combine("efi", "microsoft", "boot", "fonts", "segoe_slboot.ttf"));
            Assert.All(plan.Files, f => Assert.False(Path.IsPathRooted(f.Relative)));
            // leere Ordner tauchen im Plan nicht auf (CopyFiles legt nur Ordner von Dateien an)
            Assert.DoesNotContain(plan.Files, f => f.Relative.StartsWith("leer"));

            var empty = ServicingFixtures.TempDir("usbb-");
            try { var p = UsbWriter.PlanCopy(empty, UsbWriter.Fat32PartitionBytes); Assert.Empty(p.Files); Assert.Equal(0, p.TotalBytes); Assert.Null(p.WimToSplit); }
            finally { Directory.Delete(empty, true); }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PlanCopy_PlatzgrenzeGenau64MiBReserve()
    {
        var root = ServicingFixtures.TempDir("usbb-");
        try
        {
            Sparse(Path.Combine(root, "a.bin"), 100 * MiB);
            Assert.Single(UsbWriter.PlanCopy(root, 164 * MiB).Files);                 // genau passend
            Assert.Throws<InvalidOperationException>(() => UsbWriter.PlanCopy(root, 164 * MiB - 1));
        }
        finally { Directory.Delete(root, true); }
    }
}
