using System.Text;

namespace WinImager.Core;

/// <summary>Eintrag einer CAB-Datei.</summary>
public sealed class CabEntry { public string Name = ""; public int Size; public int Offset; public int Folder; }

/// <summary>
/// Eigener CAB-Leser (MSZIP und unkomprimiert), unabhängig von expand.exe (Port von Cab.ps1, läuft auch unter Linux).
/// Hintergrund: Der Dell-Katalog ist eine signierte CAB (Reservebereich im Kopf, Signatur am Dateiende). Der Leser ignoriert
/// angehängte Daten und liest nur, was im Kopf steht. Nicht unterstützt: mehrteilige CABs, andere Kompression (LZX/Quantum).
/// </summary>
public static class CabTools
{
    sealed class Huff { public short[] Count = new short[16]; public short[] Symbol = Array.Empty<short>(); }

    sealed class Inflater {
        readonly byte[] src; int pos; readonly int end; int bitBuf; int bitCnt;
        readonly byte[] outBuf; public int OutPos;
        static readonly short[] Lens = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly short[] LExt = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly short[] Dists = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
        static readonly short[] DExt = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly short[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

        public Inflater(byte[] src, int start, int end, byte[] outBuf, int outPos) { this.src = src; pos = start; this.end = end; this.outBuf = outBuf; OutPos = outPos; }

        int Bits(int need) {
            int val = bitBuf;
            while (bitCnt < need) {
                if (pos >= end) throw new InvalidDataException("CAB: unerwartetes Ende der Daten.");
                val |= src[pos++] << bitCnt; bitCnt += 8;
            }
            bitBuf = val >> need; bitCnt -= need;
            return val & ((1 << need) - 1);
        }

        static int Construct(Huff h, short[] length, int off, int n) {
            for (int l = 0; l <= 15; l++) h.Count[l] = 0;
            for (int s = 0; s < n; s++) h.Count[length[off + s]]++;
            h.Symbol = new short[n > 0 ? n : 1];
            if (h.Count[0] == n) return 0;
            int left = 1;
            for (int l = 1; l <= 15; l++) { left <<= 1; left -= h.Count[l]; if (left < 0) return left; }
            short[] offs = new short[16];
            for (int l = 1; l < 15; l++) offs[l + 1] = (short)(offs[l] + h.Count[l]);
            for (int s = 0; s < n; s++) if (length[off + s] != 0) h.Symbol[offs[length[off + s]]++] = (short)s;
            return left;
        }

        int Decode(Huff h) {
            int code = 0, first = 0, index = 0;
            for (int len = 1; len <= 15; len++) {
                code |= Bits(1);
                int count = h.Count[len];
                if (code - count < first) return h.Symbol[index + (code - first)];
                index += count; first += count; first <<= 1; code <<= 1;
            }
            throw new InvalidDataException("CAB: ungültiger Huffman-Code.");
        }

        void Codes(Huff lc, Huff dc) {
            int sym;
            do {
                sym = Decode(lc);
                if (sym < 256) {
                    if (OutPos >= outBuf.Length) throw new InvalidDataException("CAB: mehr Daten als angegeben.");
                    outBuf[OutPos++] = (byte)sym;
                }
                else if (sym > 256) {
                    sym -= 257;
                    if (sym >= 29) throw new InvalidDataException("CAB: ungültiges Längensymbol.");
                    int len = Lens[sym] + Bits(LExt[sym]);
                    int ds = Decode(dc);
                    if (ds >= 30) throw new InvalidDataException("CAB: ungültiges Distanzsymbol.");
                    int dist = Dists[ds] + Bits(DExt[ds]);
                    if (dist > OutPos) throw new InvalidDataException("CAB: Distanz zeigt vor den Anfang.");
                    if (OutPos + len > outBuf.Length) throw new InvalidDataException("CAB: mehr Daten als angegeben.");
                    for (; len > 0; len--) { outBuf[OutPos] = outBuf[OutPos - dist]; OutPos++; }
                }
            } while (sym != 256);
        }

        void Stored() {
            bitBuf = 0; bitCnt = 0;
            if (pos + 4 > end) throw new InvalidDataException("CAB: unerwartetes Ende der Daten.");
            int len = src[pos] | (src[pos + 1] << 8); int nlen = src[pos + 2] | (src[pos + 3] << 8); pos += 4;
            if (len != (~nlen & 0xFFFF)) throw new InvalidDataException("CAB: ungültiger Stored-Block.");
            if (pos + len > end || OutPos + len > outBuf.Length) throw new InvalidDataException("CAB: Stored-Block zu lang.");
            Buffer.BlockCopy(src, pos, outBuf, OutPos, len); pos += len; OutPos += len;
        }

        void Fixed() {
            short[] l = new short[288];
            int i;
            for (i = 0; i < 144; i++) l[i] = 8;
            for (; i < 256; i++) l[i] = 9;
            for (; i < 280; i++) l[i] = 7;
            for (; i < 288; i++) l[i] = 8;
            Huff lc = new Huff(); Construct(lc, l, 0, 288);
            short[] d = new short[30]; for (i = 0; i < 30; i++) d[i] = 5;
            Huff dc = new Huff(); Construct(dc, d, 0, 30);
            Codes(lc, dc);
        }

        void Dynamic() {
            int nlen = Bits(5) + 257, ndist = Bits(5) + 1, ncode = Bits(4) + 4;
            if (nlen > 286 || ndist > 30) throw new InvalidDataException("CAB: ungültige Tabellenlängen.");
            short[] lengths = new short[320];
            int index;
            for (index = 0; index < ncode; index++) lengths[Order[index]] = (short)Bits(3);
            for (; index < 19; index++) lengths[Order[index]] = 0;
            Huff lencode = new Huff();
            if (Construct(lencode, lengths, 0, 19) != 0) throw new InvalidDataException("CAB: unvollständiger Code-Längen-Code.");
            index = 0;
            while (index < nlen + ndist) {
                int sym = Decode(lencode);
                if (sym < 16) lengths[index++] = (short)sym;
                else {
                    int len = 0;
                    if (sym == 16) { if (index == 0) throw new InvalidDataException("CAB: ungültige Wiederholung."); len = lengths[index - 1]; sym = 3 + Bits(2); }
                    else if (sym == 17) sym = 3 + Bits(3);
                    else sym = 11 + Bits(7);
                    if (index + sym > nlen + ndist) throw new InvalidDataException("CAB: zu viele Längen.");
                    while (sym-- > 0) lengths[index++] = (short)len;
                }
            }
            if (lengths[256] == 0) throw new InvalidDataException("CAB: Block ohne Endsymbol.");
            Huff lc = new Huff();
            int err = Construct(lc, lengths, 0, nlen);
            if (err != 0 && (err < 0 || nlen != lc.Count[0] + lc.Count[1])) throw new InvalidDataException("CAB: ungültiger Literal/Längen-Code.");
            Huff dc = new Huff();
            err = Construct(dc, lengths, nlen, ndist);
            if (err != 0 && (err < 0 || ndist != dc.Count[0] + dc.Count[1])) throw new InvalidDataException("CAB: ungültiger Distanz-Code.");
            Codes(lc, dc);
        }

        public void Run() {
            int last;
            do {
                last = Bits(1);
                int type = Bits(2);
                if (type == 0) Stored();
                else if (type == 1) Fixed();
                else if (type == 2) Dynamic();
                else throw new InvalidDataException("CAB: ungültiger Blocktyp.");
            } while (last == 0);
        }
    }


    static int U16(byte[] d, int p) { return d[p] | (d[p + 1] << 8); }
    static int U32(byte[] d, int p) { return d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24); }

    /// <summary>Liest alle Ordner entpackt in den Speicher und liefert Dateiliste + Inhalte.</summary>
    public static List<KeyValuePair<CabEntry, byte[]>> ReadAll(string path, long maxBytes)
    {
        try { return ReadAllCore(path, maxBytes); }
        catch (IndexOutOfRangeException) { throw new InvalidDataException("CAB: Datei abgeschnitten oder beschädigt."); }
        catch (ArgumentException) { throw new InvalidDataException("CAB: Datei abgeschnitten oder beschädigt."); }
        catch (OverflowException) { throw new InvalidDataException("CAB: Datei abgeschnitten oder beschädigt."); }
    }

    static List<KeyValuePair<CabEntry, byte[]>> ReadAllCore(string path, long maxBytes)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 36 || d[0] != 'M' || d[1] != 'S' || d[2] != 'C' || d[3] != 'F') throw new InvalidDataException("Keine CAB-Datei (Signatur MSCF fehlt).");
        int coffFiles = U32(d, 16);
        int nFolders = U16(d, 26), nFiles = U16(d, 28), flags = U16(d, 30);
        if ((flags & 3) != 0) throw new NotSupportedException("Mehrteilige CAB-Dateien werden nicht unterstützt.");
        int p = 36, cbFolder = 0, cbData = 0;
        if ((flags & 4) != 0) { int cbHdr = U16(d, 36); cbFolder = d[38]; cbData = d[39]; p = 40 + cbHdr; }
        // Ordner
        int[] fOff = new int[nFolders], fCnt = new int[nFolders], fType = new int[nFolders];
        for (int i = 0; i < nFolders; i++) { fOff[i] = U32(d, p); fCnt[i] = U16(d, p + 4); fType[i] = U16(d, p + 6) & 0xF; p += 8 + cbFolder; }
        // Dateien
        var entries = new List<CabEntry>();
        p = coffFiles;
        for (int i = 0; i < nFiles; i++)
        {
            var e = new CabEntry { Size = U32(d, p), Offset = U32(d, p + 4), Folder = U16(d, p + 8) };
            int q = p + 16; int s = q; while (d[q] != 0) q++;
            e.Name = Encoding.UTF8.GetString(d, s, q - s);
            entries.Add(e); p = q + 1;
        }
        // Ordner entpacken
        var folders = new byte[nFolders][];
        for (int f = 0; f < nFolders; f++)
        {
            long total = 0; int bp = fOff[f];
            var bStart = new int[fCnt[f]]; var bLen = new int[fCnt[f]]; var bUnc = new int[fCnt[f]];
            for (int b = 0; b < fCnt[f]; b++)
            {
                int cb = U16(d, bp + 4), cu = U16(d, bp + 6);
                bStart[b] = bp + 8 + cbData; bLen[b] = cb; bUnc[b] = cu; total += cu; bp = bStart[b] + cb;
            }
            if (total > maxBytes) throw new InvalidDataException("CAB: entpackte Größe über dem Limit.");
            var buf = new byte[total]; int outPos = 0;
            for (int b = 0; b < fCnt[f]; b++)
            {
                if (bStart[b] + bLen[b] > d.Length) throw new InvalidDataException("CAB: Datei abgeschnitten.");
                if (fType[f] == 0) { Buffer.BlockCopy(d, bStart[b], buf, outPos, bUnc[b]); outPos += bUnc[b]; }
                else if (fType[f] == 1)
                {
                    if (bLen[b] < 2 || d[bStart[b]] != 'C' || d[bStart[b] + 1] != 'K') throw new InvalidDataException("CAB: MSZIP-Blocksignatur 'CK' fehlt.");
                    var inf = new Inflater(d, bStart[b] + 2, bStart[b] + bLen[b], buf, outPos);
                    inf.Run();
                    if (inf.OutPos - outPos != bUnc[b]) throw new InvalidDataException("CAB: Blockgröße stimmt nicht.");
                    outPos = inf.OutPos;
                }
                else throw new NotSupportedException("CAB-Kompression Typ " + fType[f] + " wird nicht unterstützt (nur unkomprimiert und MSZIP).");
            }
            folders[f] = buf;
        }
        var res = new List<KeyValuePair<CabEntry, byte[]>>();
        foreach (var e in entries)
        {
            if (e.Folder >= folders.Length) throw new InvalidDataException("CAB: ungültiger Ordnerverweis.");
            var fb = folders[e.Folder];
            if ((long)e.Offset + e.Size > fb.Length) throw new InvalidDataException("CAB: Dateiangabe passt nicht zum Ordner.");
            var content = new byte[e.Size]; Buffer.BlockCopy(fb, e.Offset, content, 0, e.Size);
            res.Add(new KeyValuePair<CabEntry, byte[]>(e, content));
        }
        return res;
    }

    /// <summary>
    /// Entpackt Dateien einer CAB (ohne expand.exe). name: nur diese Datei (ohne Beachtung der Groß-/Kleinschreibung); leer = alle.
    /// Liefert die geschriebenen Dateipfade. Die Ordner-Hierarchie aus Dateinamen wird abgeflacht (kein Pfad-Ausbruch).
    /// </summary>
    public static List<string> Expand(string cabPath, string destination, string name = "", long maxBytes = 400L * 1024 * 1024)
        => Expand(cabPath, destination, leaf => name.Length == 0 || string.Equals(leaf, name, StringComparison.OrdinalIgnoreCase), maxBytes);

    public static List<string> Expand(string cabPath, string destination, Func<string, bool> filter, long maxBytes = 400L * 1024 * 1024)
    {
        var all = ReadAll(cabPath, maxBytes);
        Directory.CreateDirectory(destination);
        var written = new List<string>();
        foreach (var kv in all)
        {
            var leaf = Path.GetFileName(kv.Key.Name.Replace('\\', '/'));
            if (string.IsNullOrEmpty(leaf)) continue;
            if (!filter(leaf)) continue;
            var target = Path.Combine(destination, leaf);
            File.WriteAllBytes(target, kv.Value);
            written.Add(target);
        }
        return written;
    }
}
