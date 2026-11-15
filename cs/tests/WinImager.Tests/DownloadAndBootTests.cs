using System.Net;
using System.Security.Cryptography;
using System.Text;
using WinImager.Core;

namespace WinImager.Tests;

public class ResumableDownloadTests
{
    /// <summary>Liefert die Daten; der erste Abruf bricht nach <c>cutAfter</c> Bytes ab (wie "response ended prematurely").</summary>
    sealed class FlakyHandler : HttpMessageHandler
    {
        readonly byte[] _data; readonly int _cutAfter; public int Calls; public List<long?> RangeFrom = new();
        public bool SupportRange = true; public HttpStatusCode? FailWith; public long WrongRangeOffset; public TimeSpan? Hang;
        public FlakyHandler(byte[] data, int cutAfter) { _data = data; _cutAfter = cutAfter; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Hang is { } hang && Calls == 1) return HangAsync(hang, ct);
            if (FailWith is { } code) return Task.FromResult(new HttpResponseMessage(code));
            var from = request.Headers.Range?.Ranges.First().From;
            RangeFrom.Add(from);
            if (from.HasValue && SupportRange)
            {
                if (from.Value >= _data.Length)
                {
                    var full = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                    full.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(_data.Length);
                    return Task.FromResult(full);
                }
                var part = _data.AsSpan((int)from.Value).ToArray();
                var r = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(part) };
                r.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from.Value + WrongRangeOffset, _data.Length - 1, _data.Length);
                return Task.FromResult(r);
            }
            Stream body = Calls == 1 ? new CuttingStream(_data, _cutAfter) : new MemoryStream(_data);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        }
    }

    static async Task<HttpResponseMessage> HangAsync(TimeSpan t, CancellationToken ct) { await Task.Delay(t, ct); throw new InvalidOperationException("unerreichbar"); }

    sealed class CuttingStream : Stream
    {
        readonly byte[] _d; readonly int _cut; int _pos;
        public CuttingStream(byte[] d, int cut) { _d = d; _cut = cut; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _cut) throw new IOException("The response ended prematurely.");
            var n = Math.Min(count, _cut - _pos);
            Array.Copy(_d, _pos, buffer, offset, n); _pos += n; return n;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    static byte[] Data(int n) => Enumerable.Range(0, n).Select(i => (byte)(i % 251)).ToArray();

    [Fact]
    public async Task AbbruchWirdMitRangeFortgesetzt()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var data = Data(100_000);
            var h = new FlakyHandler(data, 30_000);
            var warns = new List<string>();
            var part = Path.Combine(dir, "x.part");
            await ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", part, warns.Add, default, delay: _ => TimeSpan.Zero);
            Assert.Equal(data, File.ReadAllBytes(part));
            Assert.Equal(2, h.Calls);
            Assert.Equal(30_000, h.RangeFrom[1]);
            Assert.Single(warns);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task OhneRangeUnterstuetzungWirdNeuGeladen()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var data = Data(50_000);
            var h = new FlakyHandler(data, 10_000) { SupportRange = false };
            var part = Path.Combine(dir, "x.part");
            await ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", part, _ => { }, default, delay: _ => TimeSpan.Zero);
            Assert.Equal(data, File.ReadAllBytes(part));   // 200 statt 206: Datei überschrieben, nicht angehängt
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task NotFoundWirdNichtWiederholt()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var h = new FlakyHandler(Data(10), 10) { FailWith = HttpStatusCode.NotFound };
            await Assert.ThrowsAsync<HttpRequestException>(() => ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", Path.Combine(dir, "x.part"), _ => { }, default, delay: _ => TimeSpan.Zero));
            Assert.Equal(1, h.Calls);
            h.FailWith = HttpStatusCode.ServiceUnavailable; h.Calls = 0;
            await Assert.ThrowsAsync<HttpRequestException>(() => ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", Path.Combine(dir, "x.part"), _ => { }, default, maxAttempts: 3, delay: _ => TimeSpan.Zero));
            Assert.Equal(3, h.Calls);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task VollstaendigePartDateiWirdNichtNeuGeladen()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var data = Data(1000);
            var part = Path.Combine(dir, "x.part");
            File.WriteAllBytes(part, data);
            var h = new FlakyHandler(data, 1000);
            await ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", part, _ => { }, default, delay: _ => TimeSpan.Zero);
            Assert.Equal(data, File.ReadAllBytes(part));
            Assert.Equal(1, h.Calls);   // 416 mit "bytes */1000" = fertig
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task FalscherBereichWirdNichtAngehaengt()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var data = Data(20_000);
            var h = new FlakyHandler(data, 5_000) { WrongRangeOffset = 7 };
            var part = Path.Combine(dir, "x.part");
            await ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", part, _ => { }, default, delay: _ => TimeSpan.Zero);
            Assert.Equal(data, File.ReadAllBytes(part));   // Versuch 2 verworfen, Versuch 3 lädt von vorn
            Assert.Equal(3, h.Calls);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ZeitlimitJeVersuchWirdWiederholtBenutzerabbruchNicht()
    {
        var dir = ServicingFixtures.TempDir("dl-");
        try
        {
            var data = Data(1000);
            var h = new FlakyHandler(data, 1000) { Hang = TimeSpan.FromSeconds(30) };
            var part = Path.Combine(dir, "x.part");
            await ResumableDownload.DownloadAsync(new HttpClient(h), "https://example.test/x", part, _ => { }, default, attemptTimeout: TimeSpan.FromMilliseconds(100), delay: _ => TimeSpan.Zero);
            Assert.Equal(data, File.ReadAllBytes(part));
            Assert.Equal(2, h.Calls);

            var h2 = new FlakyHandler(data, 1000) { Hang = TimeSpan.FromSeconds(30) };
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ResumableDownload.DownloadAsync(new HttpClient(h2), "https://example.test/x", Path.Combine(dir, "y.part"), _ => { }, cts.Token, delay: _ => TimeSpan.Zero));
            Assert.Equal(1, h2.Calls);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Sha1AusDemKatalogDateinamen()
    {
        var dir = ServicingFixtures.TempDir("sha-");
        try
        {
            var content = Encoding.ASCII.GetBytes("PAYLOAD");
            var sha = Convert.ToHexString(SHA1.HashData(content)).ToLowerInvariant();
            var good = Path.Combine(dir, $"windows11.0-kb1-x64_{sha}.msu");
            File.WriteAllBytes(good, content);
            Assert.True(CatalogClient.Sha1FromFileNameMatches(good));
            var bad = Path.Combine(dir, $"windows11.0-kb2-x64_{new string('0', 40)}.msu");
            File.WriteAllBytes(bad, content);
            Assert.False(CatalogClient.Sha1FromFileNameMatches(bad));
            var plain = Path.Combine(dir, "a.msu");
            File.WriteAllBytes(plain, content);
            Assert.True(CatalogClient.Sha1FromFileNameMatches(plain));   // kein Hash im Namen: nichts zu prüfen
            var part = Path.Combine(dir, "x.part");
            File.WriteAllBytes(part, content);
            Assert.True(CatalogClient.Sha1FromFileNameMatches(part, Path.GetFileName(good)));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SecureBoot2023Tests
{
    static void Touch(string p) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, Path.GetFileName(p)); }

    [Fact]
    public void KopierplanWieMake2023BootableMedia()
    {
        var root = ServicingFixtures.TempDir("sb-");
        try
        {
            var mount = Path.Combine(root, "mount"); var media = Path.Combine(root, "media");
            var b = Path.Combine(mount, "Windows", "Boot");
            Touch(Path.Combine(b, "EFI_EX", "bootmgfw_EX.efi"));
            Touch(Path.Combine(b, "EFI_EX", "bootmgr_EX.efi"));
            Touch(Path.Combine(b, "DVD_EX", "EFI", "en-US", "efisys_EX.bin"));
            Touch(Path.Combine(b, "DVD_EX", "EFI", "en-US", "efisys_noprompt_EX.bin"));
            Touch(Path.Combine(b, "FONTS_EX", "segoen_slboot_EX.ttf"));
            Touch(Path.Combine(b, "EFI", "boot.stl"));
            Touch(Path.Combine(media, "efi", "boot", "bootx64.efi"));

            var plan = BootWim.Plan2023BootFiles(mount, media).ToDictionary(p => p.Target, p => Path.GetFileName(p.Source));
            Assert.Equal("bootmgfw_EX.efi", plan[Path.Combine(media, "efi", "boot", "bootx64.efi")]);
            Assert.Equal("bootmgr_EX.efi", plan[Path.Combine(media, "bootmgr.efi")]);
            Assert.Equal("efisys_noprompt_EX.bin", plan[BootWim.Efisys2023Path(media)]);   // ohne "Press any key"
            Assert.Equal("segoen_slboot_EX.ttf", plan[Path.Combine(media, "efi", "microsoft", "boot", "fonts", "segoen_slboot.ttf")]);
            Assert.Equal("boot.stl", plan[Path.Combine(media, "efi", "microsoft", "boot", "boot.stl")]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ArmMediumUndFehlenderNopromptFallback()
    {
        var root = ServicingFixtures.TempDir("sb-");
        try
        {
            var mount = Path.Combine(root, "mount"); var media = Path.Combine(root, "media");
            var b = Path.Combine(mount, "Windows", "Boot");
            Touch(Path.Combine(b, "EFI_EX", "bootmgfw_EX.efi"));
            Touch(Path.Combine(b, "DVD_EX", "EFI", "en-US", "efisys_EX.bin"));
            Directory.CreateDirectory(Path.Combine(b, "FONTS_EX"));
            Touch(Path.Combine(media, "efi", "boot", "bootaa64.efi"));
            var plan = BootWim.Plan2023BootFiles(mount, media);
            Assert.Contains(plan, p => p.Target == Path.Combine(media, "efi", "boot", "bootaa64.efi"));
            Assert.DoesNotContain(plan, p => p.Target.EndsWith("bootmgr.efi"));
            Assert.Equal("efisys_EX.bin", Path.GetFileName(plan.Single(p => p.Target == BootWim.Efisys2023Path(media)).Source));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AlteBootWimOhneEx_DateienBrichtVerstaendlichAb()
    {
        var root = ServicingFixtures.TempDir("sb-");
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => BootWim.Plan2023BootFiles(Path.Combine(root, "m"), Path.Combine(root, "media")));
            Assert.Contains("Zertifikat 2023", ex.Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void OptionIstStandardmaessigAus()
    {
        Assert.False(ConfigStore.Defaults().Bool("iso.secureBoot2023"));
    }
}
