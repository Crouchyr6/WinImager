using WinImager.Core;

namespace WinImager.Tests;

public class UsbWriterTests
{
    const long GB = 1000L * 1000 * 1000;
    static UsbDisk Stick(int nr = 3, long size = 32 * GB, string bus = "USB", bool boot = false, bool sys = false, bool off = false, string id = "USBSTOR\\X")
        => new(nr, "SanDisk Ultra", size, bus, boot, sys, off, id);

    [Fact]
    public void NurEchteUsbSticksSindErlaubt()
    {
        Assert.True(UsbWriter.IsEligible(Stick(), out _));
        Assert.False(UsbWriter.IsEligible(Stick(bus: "NVMe"), out var r1)); Assert.Contains("kein USB", r1);
        Assert.False(UsbWriter.IsEligible(Stick(bus: "SATA"), out _));
        Assert.False(UsbWriter.IsEligible(Stick(boot: true), out var r2)); Assert.Contains("System", r2);
        Assert.False(UsbWriter.IsEligible(Stick(sys: true), out _));
        Assert.False(UsbWriter.IsEligible(Stick(off: true), out _));
        Assert.False(UsbWriter.IsEligible(Stick(size: 4 * GB), out var r3)); Assert.Contains("zu klein", r3);
        Assert.True(UsbWriter.IsEligible(Stick(size: 7_750_000_000), out _));   // typischer "8-GB"-Stick
        Assert.False(UsbWriter.IsEligible(Stick(size: 1000 * GB), out var r4)); Assert.Contains("Festplatte", r4);
        Assert.False(UsbWriter.IsEligible(Stick(id: " "), out _));
    }

    [Fact]
    public void DatentraegerlisteAusPowerShellJson()
    {
        var json = "WINIMAGER_DISKS=[{\"Number\":0,\"FriendlyName\":\"Samsung SSD\",\"Size\":512110190592,\"BusType\":\"NVMe\",\"IsBoot\":true,\"IsSystem\":true,\"IsOffline\":false,\"UniqueId\":\"A\"}," +
                   "{\"Number\":2,\"FriendlyName\":\" SanDisk Ultra \",\"Size\":30752000000,\"BusType\":\"USB\",\"IsBoot\":false,\"IsSystem\":false,\"IsOffline\":false,\"UniqueId\":\"USBSTOR\\\\DISK\"}]";
        var disks = UsbWriter.ParseDiskList(new[] { "irgendwas", json });
        Assert.Equal(2, disks.Count);
        var usb = Assert.Single(UsbWriter.Eligible(disks));
        Assert.Equal(2, usb.Number);
        Assert.Equal("SanDisk Ultra", usb.FriendlyName);
        Assert.Equal("USBSTOR\\DISK", usb.UniqueId);
        Assert.Equal("Datenträger 2: SanDisk Ultra (30,8 GB)", usb.Display);

        var single = UsbWriter.ParseDiskList(new[] { "WINIMAGER_DISKS={\"Number\":1,\"FriendlyName\":\"X\",\"Size\":16000000000,\"BusType\":\"USB\",\"IsBoot\":false,\"IsSystem\":false,\"IsOffline\":false,\"UniqueId\":\"U\"}" });
        Assert.Single(single);
        Assert.Throws<InvalidOperationException>(() => UsbWriter.ParseDiskList(new[] { "keine Ausgabe" }));
    }

    [Fact]
    public void PartitionHoechstens32000MB()
    {
        Assert.Equal(32000L * 1024 * 1024, UsbWriter.PartitionBytes(64 * GB));
        var small = UsbWriter.PartitionBytes(16 * GB);
        Assert.True(small < 16 * GB && small > 15 * GB);
        Assert.Equal(0, small % (1024 * 1024));
    }

    [Fact]
    public void VorbereitungsskriptPrueftIdentitaetVorDemLoeschen()
    {
        var s = UsbWriter.BuildPrepareScript(Stick(nr: 3, size: 64 * GB, id: "USBSTOR\\it's"), @"C:\Out\a'b.iso");
        var check = s.IndexOf("exit 5", StringComparison.Ordinal);
        var clear = s.IndexOf("'clean'", StringComparison.Ordinal);
        Assert.True(check > 0 && check < clear);   // erst prüfen, dann löschen
        Assert.Contains("$n = 3", s);
        Assert.Contains(PsText.Literal("USBSTOR\\it's"), s);   // Wert Base64-kodiert, kein Quoting-Problem
        Assert.Contains("-IsBoot", s.Replace("$d.IsBoot", "-IsBoot"));
        Assert.Contains("\"select disk $n\"", s);
        Assert.Contains("'format fs=fat32 quick label=WINIMAGER'", s);
        Assert.Contains("'active'", s);
        Assert.Contains("'create partition primary size=32000'", s);
        Assert.Contains("diskpart.exe", s);
        Assert.Contains("[int64]$d.Size -ne 64000000000", s);
        Assert.Contains("$d.IsOffline", s);
        Assert.Contains("$iso = " + PsText.Literal(@"C:\Out\a'b.iso"), s);
        Assert.True(s.IndexOf("exit 7", StringComparison.Ordinal) < clear);   // ISO-auf-dem-Stick-Prüfung vor dem Löschen
        Assert.Throws<ArgumentException>(() => UsbWriter.BuildPrepareScript(Stick(), "x.iso", "zu lang und klein"));
    }

    [Fact]
    public void KopierplanTeiltNurInstallWim()
    {
        var root = ServicingFixtures.TempDir("usb-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sources"));
            File.WriteAllText(Path.Combine(root, "setup.exe"), "x");
            File.WriteAllText(Path.Combine(root, "sources", "boot.wim"), "bootwim");
            using (var fs = File.Create(Path.Combine(root, "sources", "install.wim"))) fs.SetLength(UsbWriter.Fat32MaxFileBytes + 1);   // sparse, belegt keinen Platz
            var plan = UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes);
            Assert.Equal(Path.Combine(root, "sources", "install.wim"), plan.WimToSplit);
            Assert.Equal(2, plan.Files.Count);
            Assert.DoesNotContain(plan.Files, f => f.Relative.EndsWith("install.wim"));

            File.Move(Path.Combine(root, "sources", "install.wim"), Path.Combine(root, "sources", "big.esd"));
            var ex = Assert.Throws<InvalidOperationException>(() => UsbWriter.PlanCopy(root, UsbWriter.Fat32PartitionBytes));
            Assert.Contains("4 GB", ex.Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void KopierplanPrueftPlatz()
    {
        var root = ServicingFixtures.TempDir("usb-");
        try
        {
            using (var fs = File.Create(Path.Combine(root, "gross.bin"))) fs.SetLength(100L * 1024 * 1024);
            var ex = Assert.Throws<InvalidOperationException>(() => UsbWriter.PlanCopy(root, 120L * 1024 * 1024));
            Assert.Contains("passt nicht", ex.Message);
            Assert.Single(UsbWriter.PlanCopy(root, 1024L * 1024 * 1024).Files);
        }
        finally { Directory.Delete(root, true); }
    }
}
