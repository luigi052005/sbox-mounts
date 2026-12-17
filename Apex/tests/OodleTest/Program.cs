using System.Diagnostics;
using Apex.Formats;
// usage: OodleTest <rpak>...           parse each pak and print a summary
// usage: OodleTest --scan <dir> <maxMB> parse every non-patch pak up to maxMB, print asset-type histogram
if (args[0] == "--scan")
{
    var hist = new SortedDictionary<string, int>(); int ok = 0, fail = 0, skip = 0; var sw = Stopwatch.StartNew();
    foreach (var f in Directory.GetFiles(args[1], "*.rpak"))
    {
        if (new FileInfo(f).Length > long.Parse(args[2]) * 1048576) { skip++; continue; }
        try
        {
            var p = RPakFile.Parse(File.ReadAllBytes(f));
            ok++; foreach (var a in p.Assets) { hist[a.Type] = hist.GetValueOrDefault(a.Type) + 1; }
            int bad = p.PointerSlots.Count(s => p.Follow(s) < 0) ;
            if (bad > 0) Console.WriteLine($"{Path.GetFileName(f)}: {bad} unresolved pointers");
        }
        catch (NotSupportedException) { skip++; }
        catch (Exception e) { fail++; Console.WriteLine($"FAIL {Path.GetFileName(f)}: {e.Message}"); }
    }
    Console.WriteLine($"ok={ok} fail={fail} skipped={skip} in {sw.ElapsedMilliseconds} ms");
    foreach (var kv in hist.OrderByDescending(k => k.Value)) Console.WriteLine($"{kv.Key} {kv.Value}");
    return 0;
}
if (args[0] == "--txtr")
{
    int shown = 0;
    foreach (var f in Directory.GetFiles(args[1], "*.rpak").OrderBy(x => new FileInfo(x).Length))
    {
        if (shown >= int.Parse(args[2])) break;
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in p.Assets.Where(a => a.Type == "txtr").Take(2))
        {
            var h = p.GetHeader(a);
            Console.WriteLine($"{Path.GetFileName(f)} v{a.Version} hdr={a.HeaderSize} data=({a.Data.Page},{a.Data.Offset}) pageEnd={a.PageEnd} starpak=0x{a.StarpakOffset:x} opt=0x{a.OptStarpakOffset:x}");
            Console.WriteLine("   " + Convert.ToHexString(h).ToLower());
            shown++;
        }
    }
    return 0;
}
if (args[0] == "--txtr2")
{
    var rnd = new Random(int.Parse(args[3])); int shown = 0;
    var files = Directory.GetFiles(args[1], "*.rpak").Where(x => new FileInfo(x).Length < 6000000).OrderBy(_ => rnd.Next()).ToArray();
    foreach (var f in files)
    {
        if (shown >= int.Parse(args[2])) break;
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var tx = p.Assets.Select((a, i) => (a, i)).Where(t => t.a.Type == "txtr").ToList();
        foreach (var (a, i) in tx.Take(2))
        {
            var h = p.GetHeader(a).ToArray();
            // data length: distance to next data start on same page, else page end
            long start = a.Data.Offset, end = p.Pages[a.Data.Page].Size;
            foreach (var b in p.Assets) if (b.Data.Page == a.Data.Page && b.Data.Offset > a.Data.Offset && b.Data.Offset < end) end = b.Data.Offset;
            uint U32(int o) => BitConverter.ToUInt32(h, o); ushort U16(int o) => BitConverter.ToUInt16(h, o);
            Console.WriteLine($"v{a.Version} fmt={U16(8)} w={U16(10)} h={U16(12)} u14={U16(14)} u16={U32(16)} u20={U32(20)} b24={h[24]},{h[25]},{h[26]},{h[27]} u28={U32(28)} u32={U32(32)} u36={U32(36)} u40={U32(40)} u44={U32(44)} u48={U32(48)} u52={U32(52)} | datalen={end - start} sp={(a.StarpakOffset == ulong.MaxValue ? "-" : a.StarpakOffset.ToString("x"))} opt={(a.OptStarpakOffset == ulong.MaxValue ? "-" : a.OptStarpakOffset.ToString("x"))}");
            shown++;
        }
    }
    return 0;
}
if (args[0] == "--txtr3")
{
    var rnd = new Random(1); var dir = args[1];
    var files = Directory.GetFiles(dir, "*.rpak").Where(x => new FileInfo(x).Length < 30000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])).ToArray();
    var fm = new SortedDictionary<ushort, int>(); var other = new SortedDictionary<string, int>();
    int n = 0, ok = 0;
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in p.Assets.Where(a => a.Type == "txtr"))
        {
            var h = p.GetHeader(a).ToArray(); n++;
            ushort fmt = BitConverter.ToUInt16(h, 8), w = BitConverter.ToUInt16(h, 10), ht = BitConverter.ToUInt16(h, 12);
            fm[fmt] = fm.GetValueOrDefault(fmt) + 1;
            int bpb = fmt switch { 0 or 1 or 6 or 7 => 8, 2 or 3 or 4 or 5 or 8 or 9 or 10 or 11 or 12 or 13 => 16, _ => -1 };
            uint u20 = BitConverter.ToUInt32(h, 20); int mips = h[24], b25 = h[25];
            if (bpb < 0) continue;
            long sum = 0; var sz = new List<long>();
            for (int m = 0; m < mips; m++) { int mw = Math.Max(1, w >> m), mh = Math.Max(1, ht >> m); sz.Add((long)((mw + 3) / 4) * ((mh + 3) / 4) * bpb); }
            int s = Math.Min(mips, b25 + 2); for (int m = 0; m < s; m++) sum += sz[m];
            if (sum == u20) ok++; else { var k = $"fmt{fmt} {w}x{ht} mips={mips} b25={b25} u20={u20} calc={sum}"; other[k] = other.GetValueOrDefault(k) + 1; }
        }
    }
    Console.WriteLine($"textures={n} sizeRuleOK={ok}");
    Console.WriteLine("formats: " + string.Join(", ", fm.Select(k => $"{k.Key}:{k.Value}")));
    foreach (var kv in other.OrderByDescending(k => k.Value).Take(15)) Console.WriteLine($"  MISMATCH x{kv.Value} {kv.Key}");
    return 0;
}
if (args[0] == "--txtr4")
{
    var rnd = new Random(2); var dir = args[1];
    var files = Directory.GetFiles(dir, "*.rpak").Where(x => new FileInfo(x).Length < 30000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])).ToArray();
    int n = 0, noK = 0, spOk = 0, spBad = 0, optOk = 0, optBad = 0, missing = 0, multiRef = 0; var bad = new List<string>();
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string rel) { var full = Path.Combine(dir, "..", "..", rel.Replace('\\', '/')); full = Path.GetFullPath(full); if (!File.Exists(full)) return null; if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        if (p.StarpakRefs.Length > 1 || p.OptStarpakRefs.Length > 1) multiRef++;
        foreach (var a in p.Assets.Where(a => a.Type == "txtr"))
        {
            var h = p.GetHeader(a).ToArray(); n++;
            ushort fmt = BitConverter.ToUInt16(h, 8), w = BitConverter.ToUInt16(h, 10), ht = BitConverter.ToUInt16(h, 12);
            int bpb = fmt switch { 0 or 1 or 6 or 7 => 8, _ => 16 };
            uint u20 = BitConverter.ToUInt32(h, 20); int mips = h[24];
            var sz = new long[mips];
            for (int m = 0; m < mips; m++) sz[m] = (long)((Math.Max(1, w >> m) + 3) / 4) * ((Math.Max(1, ht >> m) + 3) / 4) * bpb;
            int k = -1; long acc = 0; if (u20 == 0) k = 0; else for (int m = 0; m < mips; m++) { acc += sz[m]; if (acc == u20) { k = m + 1; break; } }
            if (k < 0) { noK++; continue; }
            int nOpt = Math.Min(2, k); long optSize = 0, spSize = 0; for (int m = 0; m < k; m++) { if (m < nOpt) optSize += sz[m]; else spSize += sz[m]; }
            if (spSize > 0)
            {
                int si = (int)(a.StarpakOffset & 0xFFF); var s = si < p.StarpakRefs.Length ? Open(p.StarpakRefs[si]) : null;
                if (s == null) { missing++; }
                else { long got = s.SizeAt((long)(a.StarpakOffset & ~0xFFFul)); if (got == spSize) spOk++; else { spBad++; if (bad.Count < 6) bad.Add($"{Path.GetFileName(f)} sp off=0x{a.StarpakOffset:x} want {spSize} got {got} fmt{fmt} {w}x{ht} mips={mips} k={k}"); } }
            }
            if (optSize > 0)
            {
                int oi = (int)(a.OptStarpakOffset & 0xFFF); var s = oi < p.OptStarpakRefs.Length ? Open(p.OptStarpakRefs[oi]) : null;
                if (s == null) { missing++; }
                else { long got = s.SizeAt((long)(a.OptStarpakOffset & ~0xFFFul)); if (got == optSize) optOk++; else { optBad++; if (bad.Count < 6) bad.Add($"{Path.GetFileName(f)} opt off=0x{a.OptStarpakOffset:x} want {optSize} got {got} fmt{fmt} {w}x{ht} mips={mips} k={k}"); } }
            }
        }
    }
    Console.WriteLine($"textures={n} noPrefixMatch={noK} sp ok/bad={spOk}/{spBad} opt ok/bad={optOk}/{optBad} missingFile={missing} paksWithMultiRefs={multiRef}");
    foreach (var b in bad) Console.WriteLine("  " + b);
    return 0;
}
if (args[0] == "--spblock")
{
    // usage: --spblock <starpak> <offset hex> <rawsize>
    var ra = new FileRA(args[1]); var sp = new StarpakFile(ra); long off = Convert.ToInt64(args[2], 16); int raw = int.Parse(args[3]);
    var blk = sp.ReadBlock(off); Console.WriteLine($"block {blk.Length} bytes: {Convert.ToHexString(blk.AsSpan(0, 16))}");
    var dst = new byte[raw]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk, dst); File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "sp.in"), blk); File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "sp.mine"), dst);
    Console.WriteLine($"leviathan ok={ok} first: {Convert.ToHexString(dst.AsSpan(0, 16))}");
    return 0;
}
if (args[0] == "--spidx")
{
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var dir = Path.GetDirectoryName(args[1]);
    var h = new SortedDictionary<string, int>();
    foreach (var a in p.Assets) { if (a.StarpakOffset == ulong.MaxValue) continue; var k = $"{a.Type} low12=0x{a.StarpakOffset & 0xFFF:x}"; h[k] = h.GetValueOrDefault(k) + 1; }
    foreach (var kv in h) Console.WriteLine(kv);
    Console.WriteLine(string.Join(" | ", p.StarpakRefs) + " || opt: " + string.Join(" | ", p.OptStarpakRefs));
    return 0;
}
if (args[0] == "--spstreams")
{
    // usage: --spstreams <starpak> <offset hex> <size1> [size2 ...]  decode back-to-back streams, report consumed
    var sp = new StarpakFile(new FileRA(args[1])); var blk = sp.ReadBlock(Convert.ToInt64(args[2], 16)); int pos = 0;
    Console.WriteLine($"block {blk.Length} bytes");
    foreach (var sz in args.Skip(3).Select(int.Parse))
    {
        var dst = new byte[sz]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk.AsSpan(pos), dst, out int used);
        Console.WriteLine($"  stream raw={sz} ok={ok} used={used} at {pos}; next bytes {Convert.ToHexString(blk.AsSpan(pos + used, Math.Min(8, blk.Length - pos - used)))}");
        if (!ok) break; pos += used;
    }
    return 0;
}
if (args[0] == "--txtr5")
{
    var rnd = new Random(int.Parse(args[3])); var dir = args[1];
    var files = Directory.GetFiles(dir, "*.rpak").Where(x => new FileInfo(x).Length < 30000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])).ToArray();
    var cache = new Dictionary<string, StarpakFile>(); int n = 0, ok = 0, bad = 0, err = 0; var msgs = new List<string>();
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); if (!File.Exists(full)) return null; if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in p.Assets.Where(a => a.Type == "txtr"))
        {
            n++;
            try
            {
                var t = TextureAsset.Read(p, a); var mips = t.LoadMips(p, Open);
                if (mips.All(m => m != null)) ok++; else { bad++; if (msgs.Count < 8) msgs.Add($"{Path.GetFileName(f)} fmt{t.Format} {t.Width}x{t.Height} mips={t.MipCount} streamed={t.StreamedMipCount} sp={t.StarpakMipCount} missing={string.Join(",", mips.Select((m, i) => m == null ? i : -1).Where(i => i >= 0))}"); }
            }
            catch (Exception e) { err++; if (msgs.Count < 8) msgs.Add($"{Path.GetFileName(f)} EXC {e.Message}"); }
        }
    }
    Console.WriteLine($"textures={n} allMipsLoaded={ok} someMissing={bad} errors={err}");
    foreach (var m in msgs) Console.WriteLine("  " + m);
    return 0;
}
if (args[0] == "--blk")
{
    // usage: --blk <rpak> <assetIndexAmongTxtr> : dump stream positions in its sp block
    var dir = Path.GetDirectoryName(args[1]);
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = p.Assets.Where(x => x.Type == "txtr").ElementAt(int.Parse(args[2])); var t = TextureAsset.Read(p, a);
    var sizes = Enumerable.Range(0, t.MipCount).Select(i => TextureAsset.MipSize(t.Format, t.Width, t.Height, i)).ToArray();
    Console.WriteLine($"fmt{t.Format} {t.Width}x{t.Height} mips={t.MipCount} streamed={t.StreamedMipCount} sp={t.StarpakMipCount} sizes={string.Join(",", sizes)}");
    int idx = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", p.StarpakRefs[idx])))); var blk = sp.ReadBlock((long)(a.StarpakOffset & ~0xFFFul));
    Console.WriteLine($"sp block {blk.Length} bytes");
    int pos = 0;
    for (int m = t.OptionalMipCount; m < t.StreamedMipCount; m++)
    {
        var dst = new byte[sizes[m]]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk.AsSpan(pos), dst, out int used);
        Console.WriteLine($" mip{m} raw={sizes[m]} at {pos} head={Convert.ToHexString(blk.AsSpan(pos, Math.Min(10, blk.Length - pos)))} ok={ok} used={used}");
        if (!ok) break; pos = (pos + used + 0xFFF) & ~0xFFF;
    }
    return 0;
}
if (args[0] == "--dds")
{
    // usage: --dds <rpak> <outdir> [max]  : write DDS of each txtr (top streamed mip first)
    var dir = Path.GetDirectoryName(args[1]); Directory.CreateDirectory(args[2]);
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); return File.Exists(full) ? new StarpakFile(new FileRA(full)) : null; }
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); int i = 0, max = args.Length > 3 ? int.Parse(args[3]) : 99;
    foreach (var a in p.Assets.Where(x => x.Type == "txtr"))
    {
        if (i >= max) break; var t = TextureAsset.Read(p, a); var mips = t.LoadMips(p, Open);
        var f = Path.Combine(args[2], $"{Path.GetFileNameWithoutExtension(args[1])}_{i}_fmt{t.Format}_{t.Width}x{t.Height}.dds");
        File.WriteAllBytes(f, DdsWriter.Write(t.Format, t.Width, t.Height, mips)); Console.WriteLine(f); i++;
    }
    return 0;
}
if (args[0] == "--dumpstreams")
{
    // usage: --dumpstreams <paksdir> <outdir> <numPaks> <seed> : dump compressed starpak streams + my output for oracle comparison
    var dir = args[1]; Directory.CreateDirectory(args[2]); var rnd = new Random(int.Parse(args[4]));
    var files = Directory.GetFiles(dir, "*.rpak").Where(x => new FileInfo(x).Length < 30000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[3])).ToArray();
    var cache = new Dictionary<string, StarpakFile>(); int n = 0, types6 = 0, types10 = 0, fails = 0;
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); if (!File.Exists(full)) return null; if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in p.Assets.Where(a => a.Type == "txtr"))
        {
            var t = TextureAsset.Read(p, a);
            var sizes = Enumerable.Range(0, t.MipCount).Select(i => TextureAsset.MipSize(t.Format, t.Width, t.Height, i)).ToArray();
            foreach (var (refs, off, first, count) in new[] { (p.OptStarpakRefs, a.OptStarpakOffset, 0, t.OptionalMipCount), (p.StarpakRefs, a.StarpakOffset, t.OptionalMipCount, t.StarpakMipCount) })
            {
                if (count == 0) continue; int idx = (int)(off & 0xFFF); if (idx >= refs.Length) continue; var sp = Open(refs[idx]); if (sp == null) continue;
                var blk = sp.ReadBlock((long)(off & ~0xFFFul)); int pos = 0;
                for (int m = first; m < first + count; m++)
                {
                    if (pos >= blk.Length || (blk[pos] & 0xF) != 0xC) break;
                    var dst = new byte[sizes[m]];
                    if (!Apex.Oodle.Oodle.TryDecompress(blk.AsSpan(pos), dst, out int used)) { fails++; Console.WriteLine($"MY FAIL {Path.GetFileName(f)} mip{m} type={blk[pos + 1] & 0x7F}"); break; }
                    if ((blk[pos + 1] & 0x7F) == 6) types6++; else types10++;
                    File.WriteAllBytes(Path.Combine(args[2], $"s{n}.in"), blk.AsSpan(pos, Math.Min(blk.Length - pos, used + 4096)).ToArray());
                    File.WriteAllBytes(Path.Combine(args[2], $"s{n}.mine"), dst); File.WriteAllText(Path.Combine(args[2], $"s{n}.size"), dst.Length.ToString()); n++;
                    pos = (pos + used + 0xFFF) & ~0xFFF;
                }
            }
        }
    }
    Console.WriteLine($"streams={n} kraken={types6} mermaid/other={types10} myFailures={fails}");
    return 0;
}
if (args[0] == "--cmp")
{
    // usage: --cmp <rpak> <oracle.bin>: decode the pak body and compare with ooz output
    var d = File.ReadAllBytes(args[1]); var sw = Stopwatch.StartNew();
    var dst = RPakLoader.ReadBody(d, out _);
    Console.WriteLine($"{Path.GetFileName(args[1])}: ok={dst != null} {dst?.Length} bytes in {sw.ElapsedMilliseconds} ms");
    if (dst != null) Console.WriteLine(File.ReadAllBytes(args[2]).AsSpan().SequenceEqual(dst) ? "MATCH oracle" : "MISMATCH vs oracle");
    return dst != null ? 0 : 1;
}
if (args[0] == "--matl")
{
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); int shown = 0; int max = int.Parse(args[2]);
    var byGuid = p.Assets.ToDictionary(a => a.Guid, a => a.Type);
    foreach (var a in p.Assets.Where(x => x.Type == "matl"))
    {
        if (shown++ >= max) break;
        var h = p.GetHeader(a); int hs = p.Resolve(a.Head);
        Console.WriteLine($"matl v{a.Version} hdr={a.HeaderSize} guid={a.Guid:x16} head=({a.Head.Page},{a.Head.Offset}) deps={a.DependenciesCount}");
        for (int i = 0; i < h.Length; i += 16) Console.WriteLine($"  {i:x3} {Convert.ToHexString(h.Slice(i, Math.Min(16, h.Length - i)))}");
        foreach (var g in p.GuidSlots.Where(s => s.Page == a.Head.Page && s.Offset >= a.Head.Offset && s.Offset < a.Head.Offset + a.HeaderSize))
        {
            int at = p.Resolve(g); ulong v = BitConverter.ToUInt64(p.Body, at);
            Console.WriteLine($"   guidslot +0x{g.Offset - a.Head.Offset:x2} -> {v:x16} {(byGuid.TryGetValue(v, out var ty) ? ty : "(external/0)")}");
        }
        foreach (var s in p.PointerSlots.Where(s => s.Page == a.Head.Page && s.Offset >= a.Head.Offset && s.Offset < a.Head.Offset + a.HeaderSize))
        {
            int at = p.Follow(s); string str = ""; if (at >= 0) { int e = at; while (e < p.Body.Length && e - at < 80 && p.Body[e] >= 32 && p.Body[e] < 127) e++; str = System.Text.Encoding.ASCII.GetString(p.Body, at, e - at); }
            Console.WriteLine($"   ptrslot +0x{s.Offset - a.Head.Offset:x2} -> {p.Body.Length > 0 && at >= 0} \"{str}\"");
        }
    }
    return 0;
}
if (args[0] == "--matl2")
{
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); int shown = 0; int max = int.Parse(args[2]);
    var byGuid = p.Assets.ToDictionary(a => a.Guid, a => a.Type);
    var all = p.Assets.ToList();
    foreach (var a in p.Assets.Where(x => x.Type == "matl"))
    {
        if (shown++ >= max) break;
        // end of data block = next higher data offset on same page among all assets, else page size
        long start = a.Data.Offset, end = p.Pages[a.Data.Page].Size;
        foreach (var b in all) if (b.Data.Page == a.Data.Page && b.Data.Offset > start && b.Data.Offset < end) end = b.Data.Offset;
        Console.WriteLine($"matl guid={a.Guid:x16} data=({a.Data.Page},{a.Data.Offset}) len~{end - start} hdr@({a.Head.Page},{a.Head.Offset}) deps={a.DependenciesCount}");
        int ds = p.Resolve(a.Data);
        for (long i = 0; i < Math.Min(end - start, 0x120); i += 16) Console.WriteLine($"  {i:x3} {Convert.ToHexString(p.Body.AsSpan(ds + (int)i, (int)Math.Min(16, end - start - i)))}");
        foreach (var g in p.GuidSlots.Where(s => s.Page == a.Data.Page && s.Offset >= start && s.Offset < end))
        {
            int at = p.Resolve(g); ulong v = BitConverter.ToUInt64(p.Body, at);
            Console.WriteLine($"   guidslot +0x{g.Offset - start:x3} -> {v:x16} {(byGuid.TryGetValue(v, out var ty) ? ty : v == 0 ? "(null)" : "(external)")}");
        }
        foreach (var s in p.PointerSlots.Where(s => s.Page == a.Data.Page && s.Offset >= start && s.Offset < end))
            Console.WriteLine($"   ptrslot +0x{s.Offset - start:x3} -> {p.Follow(s)}");
    }
    return 0;
}
if (args[0] == "--matl3")
{
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); int shown = 0; int max = int.Parse(args[2]);
    var byGuid = p.Assets.ToDictionary(a => a.Guid, a => a.Type);
    foreach (var a in p.Assets.Where(x => x.Type == "matl"))
    {
        if (shown++ >= max) break;
        var h = p.GetHeader(a).ToArray(); uint U32(int o) => BitConverter.ToUInt32(h, o);
        var texPtr = new RPakPtr(U32(0x60), U32(0x64)); var strPtr = new RPakPtr(U32(0x68), U32(0x6C));
        Console.WriteLine($"matl {a.Guid:x16} texPtr=({texPtr.Page},{texPtr.Offset}) streamPtr=({strPtr.Page},{strPtr.Offset}) w={BitConverter.ToUInt16(h, 0x72)} h={BitConverter.ToUInt16(h, 0x74)} u32@78={U32(0x78):x} deps={a.DependenciesCount} depsIdx={a.DependenciesIndex}");
        int at = p.Resolve(texPtr); if (at < 0) continue;
        int n = 0;
        for (int i = 0; i < 24; i++)
        {
            var slot = new RPakPtr(texPtr.Page, texPtr.Offset + (uint)(i * 8));
            bool isGuid = p.GuidSlots.Contains(slot);
            ulong v = BitConverter.ToUInt64(p.Body, at + i * 8);
            if (!isGuid && n > 0 && v == 0) break;
            Console.WriteLine($"   [{i}] {(isGuid ? "GUID" : "raw ")} {v:x16} {(byGuid.TryGetValue(v, out var ty) ? ty : v == 0 ? "" : "(external)")}"); n++;
        }
    }
    return 0;
}
if (args[0] == "--index")
{
    // usage: --index <paksdir> <out.tsv> : guid, type, version, pak, name for every asset in every non-patch pak
    using var w = new StreamWriter(args[2]); int paks = 0, assets = 0;
    foreach (var f in Directory.GetFiles(args[1], "*.rpak").OrderBy(x => x))
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        paks++;
        foreach (var a in p.Assets)
        {
            string name = "";
            foreach (var s in p.PointerSlots.Where(s => s.Page == a.Head.Page && s.Offset >= a.Head.Offset && s.Offset < a.Head.Offset + a.HeaderSize))
            {
                int at = p.Follow(s); if (at < 0) continue; int e = at; while (e < p.Body.Length && e - at < 260 && p.Body[e] >= 32 && p.Body[e] < 127) e++;
                if (e - at >= 4 && e < p.Body.Length && p.Body[e] == 0) { name = System.Text.Encoding.ASCII.GetString(p.Body, at, e - at); break; }
            }
            w.WriteLine($"{a.Guid:x16}\t{a.Type}\t{a.Version}\t{Path.GetFileName(f)}\t{name}"); assets++;
        }
    }
    Console.WriteLine($"paks={paks} assets={assets}");
    return 0;
}
if (args[0] == "--matl4")
{
    // usage: --matl4 <paksdir> <index.tsv> <numPaks> <seed>
    var idx = new Dictionary<ulong, string>();
    foreach (var l in File.ReadLines(args[2])) { var t = l.Split('\t'); idx[Convert.ToUInt64(t[0], 16)] = t[1]; }
    var rnd = new Random(int.Parse(args[4]));
    var files = Directory.GetFiles(args[1], "*.rpak").Where(x => new FileInfo(x).Length < 60000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[3])).ToArray();
    var slotTypes = new SortedDictionary<string, int>(); var shTypes = new SortedDictionary<string, int>(); var g8 = new SortedDictionary<string, int>(); var counts = new SortedDictionary<int, int>();
    int n = 0, err = 0; string Ty(ulong g) => g == 0 ? "null" : idx.TryGetValue(g, out var s) ? s : "unknown";
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in p.Assets.Where(x => x.Type == "matl"))
        {
            try
            {
                var m = MaterialAsset.Read(p, a); n++;
                counts[m.TextureGuids.Length] = counts.GetValueOrDefault(m.TextureGuids.Length) + 1;
                for (int i = 0; i < m.TextureGuids.Length; i++) { var k = $"slot{i:D2}:{Ty(m.TextureGuids[i])}"; slotTypes[k] = slotTypes.GetValueOrDefault(k) + 1; }
                var s1 = Ty(m.ShaderSetGuid); shTypes[s1] = shTypes.GetValueOrDefault(s1) + 1;
                var s2 = Ty(m.GuidAt08); g8[s2] = g8.GetValueOrDefault(s2) + 1;
            }
            catch (Exception) { err++; }
        }
    }
    Console.WriteLine($"materials={n} errors={err}");
    Console.WriteLine("texture-table length histogram: " + string.Join(", ", counts.Select(k => $"{k.Key}:{k.Value}")));
    Console.WriteLine("shaderset guid -> " + string.Join(", ", shTypes.Select(k => $"{k.Key}:{k.Value}")));
    Console.WriteLine("guid@0x08 -> " + string.Join(", ", g8.Select(k => $"{k.Key}:{k.Value}")));
    foreach (var kv in slotTypes) Console.WriteLine($"  {kv.Key} {kv.Value}");
    return 0;
}
if (args[0] == "--matl5")
{
    var rnd = new Random(int.Parse(args[3]));
    var files = Directory.GetFiles(args[1], "*.rpak").Where(x => new FileInfo(x).Length < 60000000).OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])).ToArray();
    var empty = new SortedDictionary<string, int>(); var fmts = new SortedDictionary<string, int>(); var nonEmpty = new SortedDictionary<string, int>();
    string Cat(string n) { if (n == null) return "noname"; if (n.StartsWith("depth/")) return "depth/"; if (n.EndsWith("_colpass")) return "_colpass"; if (n.EndsWith("_shadow")) return "_shadow"; return "other"; }
    foreach (var f in files)
    {
        RPakFile p; try { p = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var tx = p.Assets.Where(a => a.Type == "txtr").ToDictionary(a => a.Guid, a => a);
        foreach (var a in p.Assets.Where(x => x.Type == "matl"))
        {
            var m = MaterialAsset.Read(p, a); var c = Cat(m.Name);
            if (m.TextureGuids.Length == 0) empty[c] = empty.GetValueOrDefault(c) + 1; else nonEmpty[c] = nonEmpty.GetValueOrDefault(c) + 1;
            for (int i = 0; i < m.TextureGuids.Length; i++) if (tx.TryGetValue(m.TextureGuids[i], out var ta)) { var t = TextureAsset.Read(p, ta); var k = $"slot{i:D2} fmt{t.Format}"; fmts[k] = fmts.GetValueOrDefault(k) + 1; }
        }
    }
    Console.WriteLine("no table: " + string.Join(", ", empty.Select(k => $"{k.Key}:{k.Value}")));
    Console.WriteLine("has table: " + string.Join(", ", nonEmpty.Select(k => $"{k.Key}:{k.Value}")));
    foreach (var kv in fmts) Console.WriteLine($"  {kv.Key} {kv.Value}");
    return 0;
}
if (args[0] == "--matl6")
{
    // usage: --matl6 <paksdir> <index.tsv> <name substring> <outdir> : load one material's textures across paks, write DDS
    var dir = args[1]; var ix = AssetIndex.FromTsv(File.ReadLines(args[2])); Directory.CreateDirectory(args[4]);
    var loc = ix.All.First(a => a.Type == "matl" && a.Name.Contains(args[3]) && !a.Name.StartsWith("depth/") && !a.Name.EndsWith("_colpass"));
    Console.WriteLine($"material {loc.Name} in {loc.Pak}");
    var mp = RPakFile.Parse(File.ReadAllBytes(Path.Combine(dir, loc.Pak)));
    var m = MaterialAsset.Read(mp, mp.Assets.First(a => a.Guid == loc.Guid));
    Console.WriteLine($"shaderset {m.ShaderSetGuid:x16} -> {(ix.TryGet(m.ShaderSetGuid, out var sh) ? sh.Type + " " + sh.Pak : "?")}; {m.TextureGuids.Length} textures; surface={m.Surface}");
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); return File.Exists(full) ? new StarpakFile(new FileRA(full)) : null; }
    var paks = new Dictionary<string, RPakFile>();
    for (int i = 0; i < m.TextureGuids.Length; i++)
    {
        if (!ix.TryGet(m.TextureGuids[i], out var tl)) { Console.WriteLine($"  slot{i} {m.TextureGuids[i]:x16} not in index"); continue; }
        if (!paks.TryGetValue(tl.Pak, out var tp)) paks[tl.Pak] = tp = RPakFile.Parse(File.ReadAllBytes(Path.Combine(dir, tl.Pak)));
        var t = TextureAsset.Read(tp, tp.Assets.First(a => a.Guid == tl.Guid)); var mips = t.LoadMips(tp, Open);
        var f = Path.Combine(args[4], $"slot{i}_{MaterialAsset.SlotName(i)}_fmt{t.Format}_{t.Width}x{t.Height}.dds");
        File.WriteAllBytes(f, DdsWriter.Write(t.Format, t.Width, t.Height, mips));
        Console.WriteLine($"  slot{i} {MaterialAsset.SlotName(i)}: fmt{t.Format} {t.Width}x{t.Height} from {tl.Pak}{(mips.All(x => x != null) ? "" : "  MISSING MIPS")}");
    }
    return 0;
}
if (args[0] == "--mdl")
{
    var dir = Path.GetDirectoryName(args[1]);
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var byGuid = p.Assets.ToDictionary(a => a.Guid, a => a.Type);
    foreach (var a in p.Assets.Where(x => x.Type == "mdl_").Take(int.Parse(args[2])))
    {
        var h = p.GetHeader(a);
        Console.WriteLine($"mdl_ v{a.Version} hdr={a.HeaderSize} head=({a.Head.Page},{a.Head.Offset}) data=({a.Data.Page},{a.Data.Offset}) starpak=0x{a.StarpakOffset:x} opt=0x{a.OptStarpakOffset:x} deps={a.DependenciesCount}");
        for (int i = 0; i < h.Length; i += 16) Console.WriteLine($"  {i:x3} {Convert.ToHexString(h.Slice(i, Math.Min(16, h.Length - i)))}");
        foreach (var g in p.GuidSlots.Where(s => s.Page == a.Head.Page && s.Offset >= a.Head.Offset && s.Offset < a.Head.Offset + a.HeaderSize))
        { ulong v = BitConverter.ToUInt64(p.Body, p.Resolve(g)); Console.WriteLine($"   guidslot +0x{g.Offset - a.Head.Offset:x2} -> {v:x16} {(byGuid.TryGetValue(v, out var ty) ? ty : "ext")}"); }
        foreach (var s in p.PointerSlots.Where(s => s.Page == a.Head.Page && s.Offset >= a.Head.Offset && s.Offset < a.Head.Offset + a.HeaderSize))
            Console.WriteLine($"   ptrslot +0x{s.Offset - a.Head.Offset:x2} -> ({BitConverter.ToUInt32(p.Body, p.Resolve(s))},{BitConverter.ToUInt32(p.Body, p.Resolve(s) + 4)})");
        int ds = p.Resolve(a.Data); Console.WriteLine($"  data@{ds}: {Convert.ToHexString(p.Body.AsSpan(ds, 96))}");
        if (a.StarpakOffset != ulong.MaxValue)
        {
            int idx = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", p.StarpakRefs[idx])))); var blk = sp.ReadBlock((long)(a.StarpakOffset & ~0xFFFul));
            Console.WriteLine($"  starpak block {blk.Length} bytes: {Convert.ToHexString(blk.AsSpan(0, 32))}");
        }
    }
    return 0;
}
if (args[0] == "--mdl2")
{
    var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = p.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    var h = p.GetHeader(a); var ptr = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
    int at = p.Resolve(ptr); int len = Math.Min(int.Parse(args[3]), p.Body.Length - at);
    Console.WriteLine($"studio ptr=({ptr.Page},{ptr.Offset}) pageSize={p.Pages[ptr.Page].Size} head page={a.Head.Page}");
    for (int i = 0; i < len; i += 16) Console.WriteLine($"{i:x4} {Convert.ToHexString(p.Body.AsSpan(at + i, Math.Min(16, len - i)))}");
    return 0;
}
if (args[0] == "--vgsize")
{
    var dir = Path.GetDirectoryName(args[1]); var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = p.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    int idx = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", p.StarpakRefs[idx])))); var blk = sp.ReadBlock((long)(a.StarpakOffset & ~0xFFFul));
    Console.WriteLine($"block {blk.Length} bytes; probing raw size...");
    var sw = Stopwatch.StartNew(); int n = Apex.Oodle.Oodle.ProbeRawSize(blk, int.Parse(args[3]), int.Parse(args[4]));
    Console.WriteLine($"raw size = {n} (0x{n:x}) in {sw.ElapsedMilliseconds} ms");
    return 0;
}
if (args[0] == "--vgdump")
{
    // usage: --vgdump <rpak> <mdlIndex> <rawsize> <outfile>
    var dir = Path.GetDirectoryName(args[1]); var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = p.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    int idx = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", p.StarpakRefs[idx])))); var blk = sp.ReadBlock((long)(a.StarpakOffset & ~0xFFFul));
    var dst = new byte[int.Parse(args[3])]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk, dst, out int used); Console.WriteLine($"ok={ok} used={used}");
    File.WriteAllBytes(args[4], dst);
    for (int i = 0; i < Math.Min(dst.Length, 320); i += 16) Console.WriteLine($"{i:x4} {Convert.ToHexString(dst.AsSpan(i, 16))}");
    return 0;
}
if (args[0] == "--vg")
{
    // usage: --vg <rpak> <outfile> : decode the single mdl_'s VG using sizes found in the studio blob
    var dir = Path.GetDirectoryName(args[1]); var p = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = p.Assets.First(x => x.Type == "mdl_");
    var h = p.GetHeader(a); var sp0 = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
    int at = p.Resolve(sp0); int end = p.Resolve(new RPakPtr(sp0.Page, p.Pages[sp0.Page].Size));
    int idx = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", p.StarpakRefs[idx])))); long off = (long)(a.StarpakOffset & ~0xFFFul);
    long blkSize = sp.SizeAt(off); var blk = sp.ReadBlock(off);
    int found = -1; uint comp = 0, raw = 0;
    for (int i = at; i + 8 <= end; i += 1)
    {
        uint x = BitConverter.ToUInt32(p.Body, i), y = BitConverter.ToUInt32(p.Body, i + 4);
        if (x > 0 && y > x && y < (1u << 26) && y < 64u * x && ((x + 5 + 0xFFF) & ~0xFFFu) == blkSize) { found = i - at; comp = x; raw = y; break; }
    }
    Console.WriteLine($"studio page {sp0.Page} size {p.Pages[sp0.Page].Size}; block {blkSize}; stream info at studio+0x{found:x} comp={comp} raw={raw}");
    if (found < 0) return 1;
    var dst = new byte[raw]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk, dst, out int used); Console.WriteLine($"decode ok={ok} used={used}");
    File.WriteAllBytes(args[2], dst); File.WriteAllBytes(args[2] + ".studio", p.Body.AsSpan(at, end - at).ToArray());
    return ok ? 0 : 1;
}
if (args[0] == "--mdlobj" || args[0] == "--mdlbatch")
{
    // --mdlobj <rpak> <outdir>  : export every mdl_ in the pak as .obj
    // --mdlbatch <paksdir> <n> <seed> : decode mdl_ assets from n random paks, report success rate
    var root = args[0] == "--mdlobj" || File.Exists(args[1]) ? Path.GetDirectoryName(args[1])! : args[1];
    var files = args[0] == "--mdlobj" || File.Exists(args[1]) ? new[] { args[1] } : Directory.GetFiles(args[1], "*.rpak").OrderBy(x => x).ToArray();
    if (args[0] == "--mdlbatch") { var rnd = new Random(int.Parse(args[3])); files = files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])).ToArray(); }
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s)) return s; var path = Path.GetFullPath(Path.Combine(root, "..", "..", r)); s = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s; return s; }
    int okc = 0, bad = 0; var errs = new Dictionary<string, int>();
    foreach (var f in files)
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        int n = 0;
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_").Take(args[0] == "--mdlobj" ? (args.Length > 3 ? int.Parse(args[3]) : int.MaxValue) : (args.Length > 4 ? int.Parse(args[4]) : int.MaxValue)))
        {
            try
            {
                var m = ModelAsset.Read(pk, a); var meshes = m.LoadMeshes(pk, Open);
                if (meshes == null) { bad++; errs["no starpak"] = errs.GetValueOrDefault("no starpak") + 1; continue; }
                int tv = 0, inb = 0; foreach (var mesh in meshes) for (int i = 0; i < mesh.VertexCount; i++) { tv++; bool ok = true; for (int k = 0; k < 3; k++) { float v = mesh.Positions[i * 3 + k]; if (v < m.Bounds[k] - 0.02f || v > m.Bounds[3 + k] + 0.02f) ok = false; } if (ok) inb++; }
                if (inb < tv * 0.99) { bad++; errs["outside bbox"] = errs.GetValueOrDefault("outside bbox") + 1; float[] lo = { 1e9f, 1e9f, 1e9f }, hi = { -1e9f, -1e9f, -1e9f }; foreach (var mm in meshes) for (int i = 0; i < mm.VertexCount; i++) for (int k = 0; k < 3; k++) { lo[k] = Math.Min(lo[k], mm.Positions[i*3+k]); hi[k] = Math.Max(hi[k], mm.Positions[i*3+k]); } foreach (var mm in meshes) { int ib = 0; for (int i = 0; i < mm.VertexCount; i++) { bool ok = true; for (int k = 0; k < 3; k++) { float v = mm.Positions[i*3+k]; if (v < m.Bounds[k] - 0.02f || v > m.Bounds[3+k] + 0.02f) ok = false; } if (ok) ib++; } Console.WriteLine($"      mesh flags=0x{mm.Flags:x} extra={mm.StrideExtra} verts={mm.VertexCount} inbbox={ib}"); }
                    Console.WriteLine($"  [bbox] {Path.GetFileName(f)} meshes={meshes.Length} inb={inb}/{tv} decoded {lo[0]:F2},{lo[1]:F2},{lo[2]:F2}..{hi[0]:F2},{hi[1]:F2},{hi[2]:F2} header {string.Join(",", m.Bounds.Select(x => x.ToString("F2")))}"); continue; }
                okc++;
                if (args[0] == "--mdlobj")
                {
                    Directory.CreateDirectory(args[2]); var sb = new System.Text.StringBuilder(); int vbase = 0, mi = 0;
                    foreach (var mesh in meshes)
                    {
                        sb.Append($"o mesh{mi++}\n");
                        for (int i = 0; i < mesh.VertexCount; i++) sb.Append(FormattableString.Invariant($"v {mesh.Positions[i*3]} {mesh.Positions[i*3+1]} {mesh.Positions[i*3+2]}\n"));
                        for (int i = 0; i < mesh.Indices.Length; i += 3) sb.Append($"f {mesh.Indices[i]+1+vbase} {mesh.Indices[i+1]+1+vbase} {mesh.Indices[i+2]+1+vbase}\n");
                        vbase += mesh.VertexCount;
                    }
                    File.WriteAllText(Path.Combine(args[2], Path.GetFileNameWithoutExtension(f) + (n++ == 0 ? "" : "_" + n) + ".obj"), sb.ToString());
                    Console.WriteLine($"{Path.GetFileName(f)}: {meshes.Length} meshes, " + string.Join(" + ", meshes.Select(x => $"{x.VertexCount}v/{x.TriangleCount}t")));
                }
            }
            catch (Exception e) { bad++; var key = e.GetType().Name + ": " + (e.Message.Length > 60 ? e.Message[..60] : e.Message); errs[key] = errs.GetValueOrDefault(key) + 1; if (errs[key] <= 6) Console.WriteLine($"  [{key[..Math.Min(28,key.Length)]}] {Path.GetFileName(f)} sp=0x{a.StarpakOffset:x} opt=0x{a.OptStarpakOffset:x} hdr={pk.GetHeader(a).Length} spRefs={pk.StarpakRefs.Length} opt={pk.OptStarpakRefs.Length}"); }
        }
    }
    Console.WriteLine($"ok={okc} failed={bad}"); foreach (var kv in errs.OrderByDescending(k => k.Value)) Console.WriteLine($"  {kv.Value}x {kv.Key}");
    return 0;
}
if (args[0] == "--mdlinfo")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1]));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var h = pk.GetHeader(a); var ptr = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
        int at = pk.Resolve(ptr), end = pk.Resolve(new RPakPtr(ptr.Page, pk.Pages[ptr.Page].Size));
        int fi = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", pk.StarpakRefs[fi])))); long off = (long)(a.StarpakOffset & ~0xFFFul);
        long bs = sp.SizeAt(off);
        Console.WriteLine($"mdl_ studio len {end - at} blockSize {bs} sp=0x{a.StarpakOffset:x}");
        var st = pk.Body.AsSpan(at, end - at);
        for (int i = 0; i + 8 <= st.Length; i++) { uint x = BitConverter.ToUInt32(st.Slice(i)), y = BitConverter.ToUInt32(st.Slice(i + 4)); if (x > 1000 && y > x && y < 4000000 && x + 5 <= bs && x + 5 + 0x2000 >= bs) Console.WriteLine($"  cand +0x{i:x}: {x} {y}"); }
    }
    return 0;
}
if (args[0] == "--mdlstreams")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1]));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var h = pk.GetHeader(a); var ptr = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
        int at = pk.Resolve(ptr), end = pk.Resolve(new RPakPtr(ptr.Page, pk.Pages[ptr.Page].Size));
        int fi = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", pk.StarpakRefs[fi])))); long off = (long)(a.StarpakOffset & ~0xFFFul);
        var blk = sp.ReadBlock(off); var st = pk.Body.AsSpan(at, end - at);
        Console.WriteLine($"mdl_ studio {end - at} block {blk.Length}");
        var starts = new List<int>();
        for (int o = 0; o < blk.Length; o += 0x1000) if ((blk[o] & 0xF) == 0xC && (blk[o + 1] & 0xF) is 6 or 10 or 12) starts.Add(o);
        Console.WriteLine("  stream starts: " + string.Join(" ", starts.Select(x => "0x" + x.ToString("x"))));
        for (int k = 0; k < starts.Count; k++)
        {
            int len = (k + 1 < starts.Count ? starts[k + 1] : blk.Length) - starts[k];
            var pairs = new List<string>();
            for (int i = 0; i + 8 <= st.Length; i++) { uint x = BitConverter.ToUInt32(st.Slice(i)), y = BitConverter.ToUInt32(st.Slice(i + 4)); if (x > 0 && y > x && y < (1u << 26) && ((x + 5 + 0xFFF) & ~0xFFFu) == len) pairs.Add($"+0x{i:x}:{x}/{y}"); }
            Console.WriteLine($"  stream@0x{starts[k]:x} len {len}: {string.Join(" ", pairs)}");
        }
    }
    return 0;
}
if (args[0] == "--studio")
{
    // --studio <rpak> <mdlIndex> <out>: dump the studio blob
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    var h = pk.GetHeader(a); var ptr = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
    int at = pk.Resolve(ptr), end = pk.Resolve(new RPakPtr(ptr.Page, pk.Pages[ptr.Page].Size));
    File.WriteAllBytes(args[3], pk.Body.AsSpan(at, end - at).ToArray()); File.WriteAllBytes(args[3] + ".hdr", h.ToArray());
    { int ps = pk.Resolve(new RPakPtr(ptr.Page, 0)); int pe = pk.Resolve(new RPakPtr(ptr.Page, pk.Pages[ptr.Page].Size)); File.WriteAllBytes(args[3] + ".page", pk.Body.AsSpan(ps, pe - ps).ToArray()); Console.WriteLine($"page {ptr.Page} size {pe - ps}"); }
    Console.WriteLine($"studio {end - at} bytes, page {ptr.Page} offset {ptr.Offset}, header {h.Length}");
    return 0;
}
if (args[0] == "--probeblk")
{
    // --probeblk <rpak> <mdlIdx> <start> <len> <min> <max> <out>
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    int fi = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", pk.StarpakRefs[fi])))); long off = (long)(a.StarpakOffset & ~0xFFFul);
    var blk = sp.ReadBlock(off); int st = Convert.ToInt32(args[3], 16), len = int.Parse(args[4]);
    var src = blk.AsSpan(st, Math.Min(len, blk.Length - st)).ToArray(); File.WriteAllBytes(args[7] + ".blk", blk.ToArray()); Console.WriteLine("first bytes: " + Convert.ToHexString(src.AsSpan(0, 24)) + " block " + blk.Length);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    int raw = Apex.Oodle.Oodle.ProbeRawSize(src, int.Parse(args[5]), int.Parse(args[6]));
    Console.WriteLine($"raw size = {raw} (0x{raw:x}) in {sw.ElapsedMilliseconds} ms");
    if (raw > 0) { var dst = new byte[raw]; Apex.Oodle.Oodle.TryDecompress(src, dst, out int used); Console.WriteLine($"used {used}"); File.WriteAllBytes(args[7], dst); }
    return 0;
}
if (args[0] == "--trysize")
{
    // --trysize <blkfile> <raw> <out>
    var blk = File.ReadAllBytes(args[1]); var dst = new byte[int.Parse(args[2])];
    bool ok = Apex.Oodle.Oodle.TryDecompress(blk, dst, out int used);
    Console.WriteLine($"ok={ok} used={used} failLine={Apex.Oodle.OodleDecoder.LastFailLine}");
    File.WriteAllBytes(args[3], dst);
    return 0;
}
if (args[0] == "--mdlcand")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    var m = ModelAsset.Read(pk, a);
    var h = pk.GetHeader(a); var ptr = new RPakPtr(BitConverter.ToUInt32(h), BitConverter.ToUInt32(h.Slice(4)));
    int at = pk.Resolve(ptr), end = pk.Resolve(new RPakPtr(ptr.Page, pk.Pages[ptr.Page].Size)); var st = pk.Body.AsSpan(at, end - at);
    int fi = (int)(a.StarpakOffset & 0xFFF); var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", pk.StarpakRefs[fi])))); long off = (long)(a.StarpakOffset & ~0xFFFul);
    var blk = sp.ReadBlock(off); Console.WriteLine($"block {blk.Length}");
    for (int i = 0; i + 8 <= st.Length; i++)
    {
        uint x = BitConverter.ToUInt32(st.Slice(i)), y = BitConverter.ToUInt32(st.Slice(i + 4));
        if (!(x > 0 && y > x && y < (1u << 26) && y < 64u * x && ((x + 5 + 0xFFF) & ~0xFFFu) <= blk.Length)) continue;
        var dst = new byte[y]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk, dst, out int used);
        string res = "";
        if (ok) { try { var ms = ModelAsset.ParseVertexGroup(dst, null); res = $"PARSED {ms.Length} meshes"; } catch (Exception e) { res = e.GetType().Name + ": " + e.Message; } }
        Console.WriteLine($"  +0x{i:x} {x}/{y} decode={ok} used={used} head={Convert.ToHexString(dst.AsSpan(0, Math.Min(16, dst.Length)))} {res}");
    }
    return 0;
}
if (args[0] == "--normals")
{
    // --normals <rpak>: mean cosine between each vertex normal and the direction from the mesh centre (a sphere gives ~1)
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1]));
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var meshes = ModelAsset.Read(pk, a).LoadMeshes(pk, Open);
        for (int mi = 0; mi < meshes.Length; mi++)
        {
            var m = meshes[mi]; var n = m.ComputeNormals(); int nv = m.VertexCount;
            double cx = 0, cy = 0, cz = 0; for (int i = 0; i < nv; i++) { cx += m.Positions[i*3]; cy += m.Positions[i*3+1]; cz += m.Positions[i*3+2]; } cx /= nv; cy /= nv; cz /= nv;
            double sum = 0; int cnt = 0, bad = 0;
            for (int i = 0; i < nv; i++) { double dx = m.Positions[i*3]-cx, dy = m.Positions[i*3+1]-cy, dz = m.Positions[i*3+2]-cz; double l = Math.Sqrt(dx*dx+dy*dy+dz*dz); if (l < 1e-6) continue; double c = (n[i*3]*dx + n[i*3+1]*dy + n[i*3+2]*dz) / l; sum += c; cnt++; double nl = Math.Sqrt(n[i*3]*n[i*3]+n[i*3+1]*n[i*3+1]+n[i*3+2]*n[i*3+2]); if (Math.Abs(nl - 1) > 1e-3) bad++; }
            Console.WriteLine($"mesh {mi}: {nv} verts {m.TriangleCount} tris  mean cos {sum / Math.Max(1, cnt):F2}  non-unit normals {bad}");
        }
    }
    return 0;
}
if (args[0] == "--vtx")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1]));
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    int shown = 0;
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        ModelMesh[] meshes; try { meshes = ModelAsset.Read(pk, a).LoadMeshes(pk, Open); } catch { continue; }
        if (meshes == null) continue;
        for (int mi = 0; mi < meshes.Length && mi < 3; mi++)
        {
            var m = meshes[mi]; if (args.Length > 3) { var nn = m.ComputeNormals(); using var w = new StreamWriter(args[3] + $"_{mi}.txt"); for (int i = 0; i < m.VertexCount; i++) w.WriteLine($"{BitConverter.ToUInt32(m.Raw, i*m.Stride+16)} {nn[i*3].ToString("F4",System.Globalization.CultureInfo.InvariantCulture)} {nn[i*3+1].ToString("F4",System.Globalization.CultureInfo.InvariantCulture)} {nn[i*3+2].ToString("F4",System.Globalization.CultureInfo.InvariantCulture)}"); } Console.WriteLine($"mesh {mi} flags={m.Flags:x} stride={m.Stride} extra={m.StrideExtra:x} nv={m.VertexCount}");
            for (int i = 0; i < 4 && i < m.VertexCount; i++) Console.WriteLine("  " + BitConverter.ToString(m.Raw, i * m.Stride + 8, m.Stride - 8));
        }
        if (++shown >= int.Parse(args[2])) break;
    }
    return 0;
}
if (args[0] == "--uvstat")
{
    // --uvstat <paksdir> <n> <seed> <cap>: per stride, share of meshes whose uvs are finite and within [-8,8], and share that are not all zero
    var rng = new Random(int.Parse(args[3])); var files = Directory.GetFiles(args[1], "*.rpak").OrderBy(_ => rng.Next()).Take(int.Parse(args[2])).ToList();
    var st = new SortedDictionary<int, int[]>(); int shownS = 0;
    foreach (var f in files)
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        int c = 0;
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            if (c++ >= int.Parse(args[4])) break;
            ModelMesh[] ms; try { ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open); } catch { continue; }
            if (ms == null) continue;
            foreach (var m in ms)
            {
                if ((m.Stride == 32 || m.Stride == 40) && args.Length > 5 && shownS++ < 6) { Console.WriteLine($"{Path.GetFileName(f)} stride {m.Stride} flags {m.Flags:x}"); for (int i = 0; i < 3; i++) Console.WriteLine("  " + BitConverter.ToString(m.Raw, i * m.Stride + 8, m.Stride - 8)); }
                if (!st.TryGetValue(m.Stride, out var t)) st[m.Stride] = t = new int[3];
                t[0]++; bool ok = true, nz = false;
                foreach (var u in m.Uvs) { if (float.IsNaN(u) || Math.Abs(u) > 8) ok = false; if (u != 0) nz = true; }
                if (ok) t[1]++; if (nz) t[2]++;
            }
        }
    }
    foreach (var kv in st) Console.WriteLine($"stride {kv.Key}: meshes {kv.Value[0]}, sane uv {kv.Value[1]}, non-zero {kv.Value[2]}");
    return 0;
}
if (args[0] == "--body")
{
    var raw = File.ReadAllBytes(args[1]); var body = RPakLoader.ReadBody(raw, out var h);
    Console.WriteLine($"patch={h.PatchIndex} comp={h.CompressedSize} decomp={h.DecompressedSize} body={(body == null ? -1 : body.Length)}");
    if (body != null) File.WriteAllBytes(args[2], body);
    return 0;
}
if (args[0] == "--patchtry")
{
    var raw = File.ReadAllBytes(args[1]); var body = RPakLoader.ReadBody(raw, out var h);
    Console.WriteLine($"hdr: starpakBytes={h.StarpakRefBytes} optBytes={h.StarpakOptRefBytes} segs={h.SegmentCount} pages={h.PageCount} ptrs={h.PointerCount} assets={h.AssetCount} guids={h.GuidSlotCount} rel={h.RelationCount} extra={h.ExtraSize} body={body.Length}");
    for (int pre = 0; pre <= 0x400; pre += 1)
    {
        try { var b2 = body.AsSpan(pre).ToArray(); var f = RPakFile.Build(h, b2, h.RelationCount, h.ExtraSize); Console.WriteLine($"prefix {pre:x} fits: assets={f.Assets.Length}"); foreach (var a in f.Assets) Console.WriteLine($"  {a.Type} guid={a.Guid:x}"); break; }
        catch (Exception e) { if (pre % 0x100 == 0) Console.WriteLine($"  {pre:x}: {e.GetType().Name}"); }
    }
    return 0;
}
if (args[0] == "--mdlmat")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1]));
    var byGuid = pk.Assets.ToDictionary(a => a.Guid, a => a, EqualityComparer<ulong>.Default);
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var m = ModelAsset.Read(pk, a);
        Console.WriteLine($"mdl_ head={a.Head.Page}:{a.Head.Offset:x} hs={a.HeaderSize}");
        foreach (var g in pk.GuidSlots)
        {
            int at = pk.Resolve(g); if (at < 0) continue; ulong v = BitConverter.ToUInt64(pk.Body, at);
            // guid slots near the model's studio page
            if (g.Page != m.StudioPage || g.Offset < m.StudioPtr.Offset) continue;
            string d = byGuid.TryGetValue(v, out var t2) ? t2.Type : "(other pak)";
            Console.WriteLine($"  slot {g.Page}:{g.Offset:x} -> {v:x} {d}");
        }
    }
    return 0;
}
if (args[0] == "--matstat")
{
    // --matstat <paksdir> <glob>: per pak, material count and whether the albedo texture of each loads (format, size, mips read)
    int pakN = 0, withMat = 0, albedoOk = 0, multi = 0; var fmts = new SortedDictionary<int, int>();
    foreach (var f in Directory.GetFiles(args[1], args[2]).Where(x => !x.Contains("(")))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        var a0 = pk.Assets.FirstOrDefault(x => x.Type == "mdl_"); if (a0.Type != "mdl_") continue; pakN++;
        var gs = ModelAsset.Read(pk, a0).FindMaterialTable(pk).Where(g => pk.Assets.Any(x => x.Type == "matl" && x.Guid == g)).ToArray(); if (gs.Length > 0) withMat++; if (gs.Length > 1) multi++;
        bool ok = false;
        foreach (var g in gs.Take(1))
        {
            var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == g); var mat = MaterialAsset.Read(pk, ma);
            var tg = mat.TextureGuids.Length > 0 ? mat.TextureGuids[0] : 0; var ta = pk.Assets.Where(x => x.Type == "txtr" && x.Guid == tg).ToArray(); if (ta.Length == 0) continue;
            try { var t = TextureAsset.Read(pk, ta[0]); var mips = t.LoadMips(pk, Open); var d = TextureAsset.BestMip(mips, t.Width, t.Height, out var w, out var h); if (d != null) { ok = true; fmts[t.Format] = fmts.GetValueOrDefault(t.Format) + 1; } } catch { }
        }
        if (ok) albedoOk++;
    }
    Console.WriteLine($"models {pakN}, with matl {withMat}, several matl {multi}, albedo loaded {albedoOk}; formats: " + string.Join(", ", fmts.Select(k => $"{k.Key}x{k.Value}")));
    return 0;
}
if (args[0] == "--meshctr")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    var ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open);
    for (int i = 0; i < ms.Length; i++) { var m = ms[i]; float[] mn = { 1e9f, 1e9f, 1e9f }, mx = { -1e9f, -1e9f, -1e9f }; for (int v = 0; v < m.VertexCount; v++) for (int k = 0; k < 3; k++) { mn[k] = Math.Min(mn[k], m.Positions[v*3+k]); mx[k] = Math.Max(mx[k], m.Positions[v*3+k]); } Console.WriteLine($"{i} nv={m.VertexCount} nt={m.TriangleCount} flags={m.Flags:x} extra={m.StrideExtra:x} min={mn[0]:F3},{mn[1]:F3},{mn[2]:F3} max={mx[0]:F3},{mx[1]:F3},{mx[2]:F3}"); }
    return 0;
}
if (args[0] == "--matnames")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]));
    foreach (var g in ModelAsset.Read(pk, a).FindMaterialTable(pk).Where(g => pk.Assets.Any(x => x.Type == "matl" && x.Guid == g)).ToArray()) { var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == g); var m = MaterialAsset.Read(pk, ma); Console.WriteLine($"{g:x} {m.Name} tex={m.TextureGuids.Length}"); }
    return 0;
}
if (args[0] == "--tabletest")
{
    // --tabletest <paksdir> <n> <seed>: tables-only parse must give the same asset list as the full parse; reports time per pak
    var rng = new Random(int.Parse(args[3])); var files = Directory.GetFiles(args[1], "*.rpak").Where(x => !x.Contains("(")).OrderBy(_ => rng.Next()).Take(int.Parse(args[2])).ToList();
    int same = 0, fell = 0, bad = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); long tFast = 0;
    foreach (var f in files)
    {
        var t0 = sw.ElapsedMilliseconds; RPakFile fast = null;
        try { fast = RPakFile.ParseTables(new FileRA(f)); } catch (InvalidOperationException) { fell++; continue; } catch (NotSupportedException) { continue; }
        tFast += sw.ElapsedMilliseconds - t0;
        var full = RPakFile.Parse(File.ReadAllBytes(f));
        if (fast.Assets.Length == full.Assets.Length && fast.Assets.Zip(full.Assets).All(p => p.First.Guid == p.Second.Guid && p.First.Type == p.Second.Type)) same++; else bad++;
    }
    Console.WriteLine($"same {same}, differ {bad}, fell back {fell}; tables-only time {tFast} ms for {files.Count} paks");
    return 0;
}
if (args[0] == "--extstat")
{
    // --extstat <paksdir> <n> <seed>: build the GUID index from tables only, then resolve albedo / normal / gloss / ao of the first material of random models across paks
    var sw = System.Diagnostics.Stopwatch.StartNew(); var all = Directory.GetFiles(args[1], "*.rpak").Where(x => !x.Contains("(")).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    var idx = new Dictionary<ulong, int>();
    for (int i = 0; i < all.Length; i++) { try { var tb = RPakFile.ParseTables(new FileRA(all[i])); foreach (var a in tb.Assets) if (a.Type == "txtr" || a.Type == "matl") idx.TryAdd(a.Guid, i); } catch { } }
    Console.WriteLine($"index {idx.Count} guids over {all.Length} paks in {sw.Elapsed.TotalSeconds:F1}s");
    var rng = new Random(int.Parse(args[3])); int models = 0, mat = 0, alb = 0, nrm = 0, gls = 0, ao = 0, external = 0;
    foreach (var f in all.OrderBy(_ => rng.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var a0 = pk.Assets.FirstOrDefault(x => x.Type == "mdl_"); if (a0.Type != "mdl_") continue; models++;
        var gs = ModelAsset.Read(pk, a0).FindMaterialTable(pk).Where(g => pk.Assets.Any(x => x.Type == "matl" && x.Guid == g)).ToArray(); if (gs.Length == 0) continue; mat++;
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == gs[0]); var m = MaterialAsset.Read(pk, ma);
        bool Slot(int slot, int[] fmts, bool decode)
        {
            if (slot >= m.TextureGuids.Length || m.TextureGuids[slot] == 0) return false; ulong g = m.TextureGuids[slot];
            RPakFile tp = pk; var ta = pk.Assets.Where(x => x.Type == "txtr" && x.Guid == g).ToArray();
            if (ta.Length == 0) { if (!idx.TryGetValue(g, out int pi)) return false; tp = RPakFile.Parse(File.ReadAllBytes(all[pi])); ta = tp.Assets.Where(x => x.Type == "txtr" && x.Guid == g).ToArray(); if (ta.Length == 0) return false; external++; }
            try { var t = TextureAsset.Read(tp, ta[0]); if (!fmts.Contains(t.Format)) return false; var mips = t.LoadMips(tp, Open); int pm = t.PickMip(mips, 1024); if (pm < 0) return false;
                  if (decode) { int w = Math.Max(1, t.Width >> pm), h = Math.Max(1, t.Height >> pm); if (fmts[0] == 8) BlockDecode.Bc5(mips[pm], w, h, out _, out _); else BlockDecode.Bc4(mips[pm], w, h); }
                  return true; } catch { return false; }
        }
        if (Slot(0, new[] { 0, 1, 2, 3, 4, 5, 12, 13 }, false)) alb++; if (Slot(1, new[] { 8, 9 }, true)) nrm++; if (Slot(2, new[] { 6, 7 }, true)) gls++; if (Slot(5, new[] { 6, 7 }, true)) ao++;
    }
    Console.WriteLine($"models {models}, with matl {mat}, albedo {alb}, normal {nrm}, gloss {gls}, ao {ao}, textures fetched from another pak {external}");
    return 0;
}
if (args[0] == "--meshmat")
{
    // --meshmat <paksdir> <n> <seed> <cap>: does every multi-mesh model have a mesh->material table, and are its indices inside the material table?
    var rng = new Random(int.Parse(args[3])); int found = 0, missing = 0, outside = 0, multi = 0;
    foreach (var f in Directory.GetFiles(args[1], "*.rpak").Where(x => !x.Contains("(")).OrderBy(_ => rng.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        int c = 0;
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            if (c++ >= int.Parse(args[4])) break;
            var md = ModelAsset.Read(pk, a); ModelMesh[] ms; try { ms = md.LoadMeshes(pk, Open); } catch { continue; }
            if (ms == null || ms.Length < 2) continue; multi++;
            var mm = md.FindMeshMaterials(pk, ms.Length); var tab = md.FindMaterialTable(pk);
            if (mm == null) { missing++; if (missing <= 3) Console.WriteLine($"  no table: {Path.GetFileName(f)} meshes={ms.Length}"); continue; }
            found++; if (mm.Any(v => v >= tab.Length)) { outside++; if (outside <= 3) Console.WriteLine($"  outside: {Path.GetFileName(f)} mm=[{string.Join(",", mm)}] table={tab.Length}"); }
        }
    }
    Console.WriteLine($"multi-mesh models {multi}: table found {found}, missing {missing}, index beyond material table {outside}");
    return 0;
}
if (args[0] == "--albedo")
{
    // --albedo <rpak> <out.dds> <uvs.txt>: albedo of the first mdl_'s first material as DDS, plus the mesh uvs
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.First(x => x.Type == "mdl_"); var md = ModelAsset.Read(pk, a); var tab = md.FindMaterialTable(pk);
    var ms = md.LoadMeshes(pk, Open); var mm = md.FindMeshMaterials(pk, ms.Length);
    Console.WriteLine($"meshes {ms.Length} materials {tab.Length} meshmat [{string.Join(",", mm ?? new int[0])}]");
    var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[0]); var m = MaterialAsset.Read(pk, ma);
    Console.WriteLine($"matl {m.Name} textures {m.TextureGuids.Length}");
    var ta = pk.Assets.First(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]); var t0 = TextureAsset.Read(pk, ta);
    var mips = t0.LoadMips(pk, Open);
    Console.WriteLine($"tex fmt {t0.Format} {t0.Width}x{t0.Height} mips {t0.MipCount} streamed {t0.StreamedMipCount} loaded: {string.Join(",", mips.Select(x => x == null ? "-" : x.Length.ToString()))}");
    File.WriteAllBytes(args[2], DdsWriter.Write(t0.Format, t0.Width, t0.Height, mips));
    using (var w2 = new StreamWriter(args[3] + ".mesh")) { int baseV = 0; foreach (var q in ms) { for (int i = 0; i < q.VertexCount; i++) w2.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "v {0} {1} {2} {3} {4}", q.Positions[i*3], q.Positions[i*3+1], q.Positions[i*3+2], q.Uvs[i*2], q.Uvs[i*2+1])); for (int i = 0; i + 2 < q.Indices.Length; i += 3) w2.WriteLine($"t {q.Indices[i] + baseV} {q.Indices[i+1] + baseV} {q.Indices[i+2] + baseV}"); baseV += q.VertexCount; } }
    using (var w = new StreamWriter(args[3])) for (int k = 0; k < ms.Length; k++) for (int i = 0; i < ms[k].VertexCount; i++) w.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1} {2}", k, ms[k].Uvs[i*2], ms[k].Uvs[i*2+1]));
    return 0;
}
if (args[0] == "--uvsmooth")
{
    // --uvsmooth <paksdir> <glob> <cap>: median uv distance along triangle edges per mesh; correct uvs are small (<0.05), wrong ones look random (~0.3+)
    var st = new SortedDictionary<int, List<double>>(); var worst = new List<(double, string, int, int)>();
    foreach (var f in Directory.GetFiles(args[1], args[2]).Where(x => !x.Contains("(")).Take(int.Parse(args[3])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        var a = pk.Assets.FirstOrDefault(x => x.Type == "mdl_"); if (a.Type != "mdl_") continue;
        ModelMesh[] ms; try { ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open); } catch { continue; } if (ms == null) continue;
        for (int k = 0; k < ms.Length; k++)
        {
            var m = ms[k]; var d = new List<double>();
            for (int i = 0; i + 2 < m.Indices.Length; i += 3) for (int e = 0; e < 3; e++) { int p = m.Indices[i + e], q = m.Indices[i + (e + 1) % 3]; d.Add(Math.Sqrt(Math.Pow(m.Uvs[p*2] - m.Uvs[q*2], 2) + Math.Pow(m.Uvs[p*2+1] - m.Uvs[q*2+1], 2))); }
            if (d.Count == 0) continue; d.Sort(); double med = d[d.Count / 2];
            if (!st.TryGetValue(m.Stride, out var l)) st[m.Stride] = l = new List<double>(); l.Add(med);
            if (med > 0.15) worst.Add((med, Path.GetFileName(f), k, m.Stride));
        }
    }
    foreach (var kv in st) { kv.Value.Sort(); Console.WriteLine($"stride {kv.Key}: meshes {kv.Value.Count}, median-of-medians {kv.Value[kv.Value.Count / 2]:F4}, share above 0.15: {kv.Value.Count(x => x > 0.15) * 100.0 / kv.Value.Count:F1}%"); }
    foreach (var w in worst.OrderByDescending(x => x.Item1).Take(8)) Console.WriteLine($"  worst {w.Item1:F3} {w.Item2} mesh {w.Item3} stride {w.Item4}");
    return 0;
}
if (args[0] == "--mipdata")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.First(x => x.Type == "mdl_"); var md = ModelAsset.Read(pk, a); var tab = md.FindMaterialTable(pk);
    var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[0]); var m = MaterialAsset.Read(pk, ma);
    var ta = pk.Assets.First(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]); var t0 = TextureAsset.Read(pk, ta);
    int at = pk.Resolve(ta.Data); Console.WriteLine($"data ptr {ta.Data.Page}:{ta.Data.Offset:x} at {at}, page size {pk.Pages[ta.Data.Page].Size}, headersize {ta.HeaderSize}");
    int end = pk.Resolve(new RPakPtr(ta.Data.Page, pk.Pages[ta.Data.Page].Size)); int len = Math.Min(end - at, 20000);
    File.WriteAllBytes(args[2], pk.Body.AsSpan(at, len).ToArray()); Console.WriteLine($"wrote {len}");
    return 0;
}
if (args[0] == "--mipexp")
{
    // --mipexp <paksdir> <outdir> <n>: export BC1 albedo textures with in-pak mips: <i>.mip0 (first streamed mip raw), <i>.bin (pak page data), <i>.txt (dims)
    Directory.CreateDirectory(args[2]); int done = 0;
    foreach (var f in Directory.GetFiles(args[1], "charm_*.rpak").Where(x => !x.Contains("(")).Skip(7))
    {
        if (done >= int.Parse(args[3])) break;
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        foreach (var ta in pk.Assets.Where(x => x.Type == "txtr"))
        {
            TextureAsset t0; try { t0 = TextureAsset.Read(pk, ta); } catch { continue; }
            if (t0.Format != 1 || t0.StreamedMipCount == 0 || t0.StreamedMipCount >= t0.MipCount) continue;
            var mips = t0.LoadMips(pk, Open); if (mips[0] == null) continue;
            int at = pk.Resolve(ta.Data), end = pk.Resolve(new RPakPtr(ta.Data.Page, pk.Pages[ta.Data.Page].Size));
            long inpak = 0; for (int m = t0.StreamedMipCount; m < t0.MipCount; m++) inpak += TextureAsset.MipSize(t0.Format, t0.Width, t0.Height, m);
            File.WriteAllBytes($"{args[2]}/{done}.mip0", mips[0]); File.WriteAllBytes($"{args[2]}/{done}.bin", pk.Body.AsSpan(at, (int)Math.Min(end - at, inpak + 4096)).ToArray());
            File.WriteAllText($"{args[2]}/{done}.txt", $"{t0.Width} {t0.Height} {t0.MipCount} {t0.StreamedMipCount} {inpak} {Path.GetFileName(f)} dataoff {ta.Data.Offset} hdr {ta.HeaderSize}");
            done++; if (done >= int.Parse(args[3])) break;
        }
    }
    Console.WriteLine($"exported {done}");
    return 0;
}
if (args[0] == "--mipcheck")
{
    // --mipcheck <paksdir> <glob> <cap>: for BC1 textures, mean abs difference of every mip against the box-downscaled mip 0 (correct mips are close, wrong ones are not)
    int tex = 0, bad = 0; var shapes = new Dictionary<string, (int, int)>();
    foreach (var f in Directory.GetFiles(args[1], args[2]).Where(x => !x.Contains("(")).Take(int.Parse(args[3])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        foreach (var ta in pk.Assets.Where(x => x.Type == "txtr").Take(6))
        {
            TextureAsset t0; try { t0 = TextureAsset.Read(pk, ta); } catch { continue; }
            if (t0.Format != 1 || t0.StreamedMipCount >= t0.MipCount || t0.Width != t0.Height) continue;
            byte[][] mips; try { mips = t0.LoadMips(pk, Open); } catch { continue; } if (mips[0] == null) continue;
            float[] D(byte[] raw, int w) { var r = new float[w * w]; int bw = Math.Max(1, (w + 3) / 4); for (int b = 0; b < bw * bw; b++) { if ((b + 1) * 8 > raw.Length) break; int c0 = raw[b*8] | raw[b*8+1] << 8, c1 = raw[b*8+2] | raw[b*8+3] << 8; uint bits = BitConverter.ToUInt32(raw, b*8+4);
                  float G(float v) => MathF.Pow(v / 255f, 2.2f) * 255f; float L(int c) => G((c >> 11 & 31) * 255f / 31) * 0.3f + G((c >> 5 & 63) * 255f / 63) * 0.6f + G((c & 31) * 255f / 31) * 0.1f; float a = L(c0), bb = L(c1); float[] pal = c0 > c1 ? new[] { a, bb, (2*a+bb)/3, (a+2*bb)/3 } : new[] { a, bb, (a+bb)/2, 0f };
                  for (int p = 0; p < 16; p++) { int x = b % bw * 4 + (p & 3), y = b / bw * 4 + (p >> 2); if (x < w && y < w) r[y * w + x] = pal[(bits >> (2 * p)) & 3]; } } return r; }
            var b0 = D(mips[0], t0.Width); tex++; bool ok = true; string diffs = "";
            for (int m = 1; m < t0.MipCount; m++) { int w = t0.Width >> m; if (w < 8 || mips[m] == null) continue; var dm = D(mips[m], w); int k = t0.Width / w; double e = 0; for (int y = 0; y < w; y++) for (int x = 0; x < w; x++) { double s2 = 0; for (int yy = 0; yy < k; yy++) for (int xx = 0; xx < k; xx++) s2 += b0[(y*k+yy) * t0.Width + x*k+xx]; e += Math.Abs(dm[y*w+x] - s2 / (k*k)); } e /= w * w; diffs += $" {e:F1}"; if (e > 6) ok = false; }
            if (!ok) { bad++; if (bad <= 4) Console.WriteLine($"  bad {Path.GetFileName(f)} {t0.Width} mips {t0.MipCount}/{t0.StreamedMipCount}:{diffs}"); }
        }
    }
    Console.WriteLine($"textures {tex}, with a mip off by more than 6: {bad}");
    return 0;
}
if (args[0] == "--multi")
{
    // --multi <rpak> <outprefix>: per mesh k: <p>_k.dds (albedo of mapped material, BC1) + <p>_k.mesh
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.First(x => x.Type == "mdl_"); var md = ModelAsset.Read(pk, a); var tab = md.FindMaterialTable(pk);
    var ms = md.LoadMeshes(pk, Open); var mm = md.FindMeshMaterials(pk, ms.Length);
    Console.WriteLine($"meshes {ms.Length} table {tab.Length} meshmat [{string.Join(",", mm ?? new int[0])}]");
    for (int k = 0; k < ms.Length; k++)
    {
        int slot = mm != null && k < mm.Length ? mm[k] : 0; string tex = "none";
        if (slot < tab.Length && pk.Assets.Any(x => x.Type == "matl" && x.Guid == tab[slot]))
        {
            var m = MaterialAsset.Read(pk, pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[slot]));
            var ta = pk.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]);
            if (ta.Type == "txtr") { var t0 = TextureAsset.Read(pk, ta); File.WriteAllBytes($"{args[2]}_{k}.dds", DdsWriter.Write(t0.Format, t0.Width, t0.Height, t0.LoadMips(pk, Open))); tex = $"{t0.Width}x{t0.Height} fmt {t0.Format}"; }
        }
        Console.WriteLine($"mesh {k}: slot {slot} verts {ms[k].VertexCount} stride {ms[k].Stride} tex {tex}");
        using var w2 = new StreamWriter($"{args[2]}_{k}.mesh");
        for (int i = 0; i < ms[k].VertexCount; i++) w2.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "v {0} {1} {2} {3} {4}", ms[k].Positions[i*3], ms[k].Positions[i*3+1], ms[k].Positions[i*3+2], ms[k].Uvs[i*2], ms[k].Uvs[i*2+1]));
        for (int i = 0; i + 2 < ms[k].Indices.Length; i += 3) w2.WriteLine($"t {ms[k].Indices[i]} {ms[k].Indices[i+1]} {ms[k].Indices[i+2]}");
    }
    return 0;
}
if (args[0] == "--matdump")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.First(x => x.Type == "mdl_"); var tab = ModelAsset.Read(pk, a).FindMaterialTable(pk);
    var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[int.Parse(args[2])]); var h = pk.GetHeader(ma).ToArray();
    Console.WriteLine($"header {h.Length} bytes");
    for (int o = 0; o + 8 <= h.Length; o += 8)
    {
        uint pg = BitConverter.ToUInt32(h, o), of = BitConverter.ToUInt32(h, o + 4); ulong u = BitConverter.ToUInt64(h, o); string tgt = "";
        if (u != 0 && pg < pk.Pages.Length && of <= pk.Pages[(int)pg].Size) { int at = pk.Resolve(new RPakPtr(pg, of)); int n = Math.Min(48, pk.Body.Length - at); if (at >= 0) tgt = $" -> page {pg}+{of:x} size-left {pk.Pages[(int)pg].Size - of}: " + BitConverter.ToString(pk.Body, at, n).Replace("-", ""); }
        Console.WriteLine($"  {o:x2}: {u:x16}  u16s {BitConverter.ToUInt16(h,o)} {BitConverter.ToUInt16(h,o+2)} {BitConverter.ToUInt16(h,o+4)} {BitConverter.ToUInt16(h,o+6)}{tgt}");
    }
    return 0;
}
if (args[0] == "--matdata")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var a = pk.Assets.First(x => x.Type == "mdl_"); var tab = ModelAsset.Read(pk, a).FindMaterialTable(pk);
    var ma = pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[int.Parse(args[2])]);
    int at = pk.Resolve(ma.Data); Console.WriteLine($"data ptr {ma.Data.Page}:{ma.Data.Offset:x} at {at} page size {pk.Pages[ma.Data.Page].Size} datasize? ");
    if (at < 0) return 0; int len = Math.Min(int.Parse(args[3]), pk.Body.Length - at);
    for (int o = 0; o < len; o += 16) { Console.Write($"{o:x3}: " + BitConverter.ToString(pk.Body, at + o, Math.Min(16, len - o)).Replace("-", " ") + "   "); for (int k = 0; k + 4 <= Math.Min(16, len - o); k += 4) Console.Write(BitConverter.ToSingle(pk.Body, at + o + k).ToString("G4") + " "); Console.WriteLine(); }
    return 0;
}
if (args[0] == "--slots")
{
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.First(x => x.Type == "mdl_"); var tab = ModelAsset.Read(pk, a).FindMaterialTable(pk);
    var m = MaterialAsset.Read(pk, pk.Assets.First(x => x.Type == "matl" && x.Guid == tab[0]));
    for (int i = 0; i < m.TextureGuids.Length; i++)
    {
        var g = m.TextureGuids[i]; var ta = pk.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == g);
        if (g == 0 || ta.Type != "txtr") { Console.WriteLine($"slot {i}: {(g == 0 ? "empty" : $"guid {g:x} not in pak")}"); continue; }
        var t0 = TextureAsset.Read(pk, ta); var mips = t0.LoadMips(pk, Open); int f = Array.FindIndex(mips, x => x != null);
        Console.WriteLine($"slot {i}: fmt {t0.Format} {t0.Width}x{t0.Height}");
        File.WriteAllBytes($"{args[2]}_s{i}_f{t0.Format}_{t0.Width >> f}.raw", mips[f]);
    }
    return 0;
}
if (args[0] == "--skinsurvey")
{
    // --skinsurvey <paksdir> <n> <seed>: per skin pak: each mdl_ (meshes, verts, material table size, how many table matls/albedos are in this pak)
    var files = Directory.GetFiles(args[1], "root_lgnd_skins_*_w.rpak").Where(x => !x.Contains("(")).OrderBy(x => x).ToList(); var rnd = new Random(int.Parse(args[3]));
    int totalMdl = 0, packs = 0, noMat = 0;
    foreach (var f in files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: parse failed {e.GetType().Name}"); continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        var mdls = pk.Assets.Where(x => x.Type == "mdl_").ToList(); packs++; totalMdl += mdls.Count;
        Console.WriteLine($"{Path.GetFileName(f).Replace("root_lgnd_skins_", "")}: {mdls.Count} mdl_, {pk.Assets.Count(x => x.Type == "matl")} matl, {pk.Assets.Count(x => x.Type == "txtr")} txtr");
        foreach (var a in mdls)
        {
            try
            {
                var md = ModelAsset.Read(pk, a); var ms = md.LoadMeshes(pk, Open); var tab = md.FindMaterialTable(pk);
                int inpak = tab.Count(g => pk.Assets.Any(x => x.Type == "matl" && x.Guid == g)); if (inpak == 0) noMat++;
                Console.WriteLine($"    mdl: meshes {ms?.Length} verts {ms?.Sum(m => m.VertexCount)} table {tab.Length} matl-in-pak {inpak}");
            }
            catch (Exception e) { Console.WriteLine($"    mdl: {e.GetType().Name} {e.Message}"); }
        }
    }
    Console.WriteLine($"paks {packs}, mdl_ {totalMdl}, models with no in-pak material {noMat}");
    return 0;
}
if (args[0] == "--skinmat")
{
    // --skinmat <paksdir> <n> <seed>: why would a material of a skin fail? (reason histogram over every matl of the model tables)
    var files = Directory.GetFiles(args[1], "root_lgnd_skins_*_w.rpak").Where(x => !x.Contains("(")).OrderBy(x => x).ToList(); var rnd = new Random(int.Parse(args[3]));
    var h = new SortedDictionary<string, int>(); var fmts = new SortedDictionary<string, int>();
    foreach (var f in files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            ulong[] tab; try { tab = ModelAsset.Read(pk, a).FindMaterialTable(pk); } catch { continue; }
            foreach (var g in tab)
            {
                void Add(string k) { h[k] = h.GetValueOrDefault(k) + 1; }
                var ma = pk.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); if (ma.Type != "matl") { Add("matl in another pak"); continue; }
                MaterialAsset m; try { m = MaterialAsset.Read(pk, ma); } catch { Add("matl unreadable"); continue; }
                if (m.TextureGuids.Length == 0) { Add("no texture table"); continue; }
                if (m.TextureGuids[0] == 0) { Add("slot0 empty"); continue; }
                var ta = pk.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]); if (ta.Type != "txtr") { Add("albedo txtr in another pak"); continue; }
                var t0 = TextureAsset.Read(pk, ta); string fk = $"fmt {t0.Format}"; fmts[fk] = fmts.GetValueOrDefault(fk) + 1;
                Add(t0.Format is 0 or 1 or 2 or 3 or 4 or 5 or 12 or 13 ? "ok (supported format)" : $"UNSUPPORTED albedo format {t0.Format}");
            }
        }
    }
    foreach (var kv in h) Console.WriteLine($"{kv.Value,5}  {kv.Key}"); Console.WriteLine("albedo formats: " + string.Join(", ", fmts.Select(k => $"{k.Key}:{k.Value}")));
    return 0;
}
if (args[0] == "--xindex")
{
    // --xindex <paksdir> <n> <seed>: build the GUID index like PakSet does, then check every cross-pak matl/albedo a skin needs
    var all = Directory.GetFiles(args[1], "*.rpak").Where(x => !Path.GetFileName(x).Contains("(")).OrderBy(x => x, StringComparer.Ordinal).ToList();
    var index = new Dictionary<ulong, int>(); var sw = System.Diagnostics.Stopwatch.StartNew(); int bad = 0;
    for (int i = 0; i < all.Count; i++) { try { var ra = new FileRA(all[i]); var tb = RPakFile.ParseTables(ra); foreach (var a in tb.Assets) if (a.Type == "txtr" || a.Type == "matl") index.TryAdd(a.Guid, i); } catch { bad++; } }
    Console.WriteLine($"index {index.Count} in {all.Count} paks ({bad} unreadable) {sw.Elapsed.TotalSeconds:F1}s");
    var files = all.Where(x => Path.GetFileName(x).StartsWith("root_lgnd_skins_") && x.EndsWith("_w.rpak")).ToList(); var rnd = new Random(int.Parse(args[3]));
    var h = new SortedDictionary<string, int>(); var shown = 0;
    foreach (var f in files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        void Add(string k) { h[k] = h.GetValueOrDefault(k) + 1; }
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_")) { ulong[] tab; try { tab = ModelAsset.Read(pk, a).FindMaterialTable(pk); } catch { continue; }
            foreach (var g in tab)
            {
                var ma = pk.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); RPakFile mp = pk; RPakAsset mas = ma;
                if (ma.Type != "matl")
                {
                    if (!index.TryGetValue(g, out int at)) { Add("matl NOT in index"); if (shown++ < 5) Console.WriteLine($"   missing matl {g:x} for {Path.GetFileName(f)}"); continue; }
                    try { mp = RPakFile.Parse(File.ReadAllBytes(all[at])); } catch (Exception e) { Add($"matl pak {e.GetType().Name} ({Path.GetFileName(all[at])})"); continue; }
                    mas = mp.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); if (mas.Type != "matl") { Add("matl guid not in its indexed pak"); continue; }
                    Add("matl found via index");
                }
                MaterialAsset m; try { m = MaterialAsset.Read(mp, mas); } catch { Add("matl unreadable"); continue; }
                if (m.TextureGuids.Length == 0 || m.TextureGuids[0] == 0) { Add("no albedo slot"); continue; }
                var ta = mp.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]);
                if (ta.Type != "txtr") { if (index.ContainsKey(m.TextureGuids[0])) Add("albedo via index"); else { Add("albedo NOT in index"); if (shown++ < 8) Console.WriteLine($"   missing albedo {m.TextureGuids[0]:x} of matl {m.Name}"); } }
            } }
    }
    foreach (var kv in h) Console.WriteLine($"{kv.Value,5}  {kv.Key}");
    return 0;
}
if (args[0] == "--guidfind")
{
    var want = args.Skip(2).Select(x => Convert.ToUInt64(x, 16)).ToHashSet(); var all = Directory.GetFiles(args[1], "*.rpak").OrderBy(x => x, StringComparer.Ordinal).ToList();
    foreach (var f in all)
    {
        try { var ra = new FileRA(f); var tb = RPakFile.ParseTables(ra); foreach (var a in tb.Assets) if (want.Contains(a.Guid)) Console.WriteLine($"{a.Guid:x} type {a.Type} in {Path.GetFileName(f)}"); }
        catch (NotSupportedException) { /* patch pak: try the body tables anyway */ }
        catch { }
    }
    return 0;
}
if (args[0] == "--meshres")
{
    // --meshres <paksdir> <n> <seed>: for every mesh of every mdl_, is the material it points at resolvable (in pak / via index / nowhere)?
    var all = Directory.GetFiles(args[1], "*.rpak").Where(x => !Path.GetFileName(x).Contains("(")).OrderBy(x => x, StringComparer.Ordinal).ToList();
    var index = new Dictionary<ulong, int>();
    for (int i = 0; i < all.Count; i++) { try { var ra = new FileRA(all[i]); var tb = RPakFile.ParseTables(ra); foreach (var a in tb.Assets) if (a.Type == "txtr" || a.Type == "matl") index.TryAdd(a.Guid, i); } catch { } }
    var files = all.Where(x => Path.GetFileName(x).StartsWith("root_lgnd_skins_") && x.EndsWith("_w.rpak")).ToList(); var rnd = new Random(int.Parse(args[3]));
    var h = new SortedDictionary<string, int>(); int shown = 0;
    foreach (var f in files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        void Add(string k) { h[k] = h.GetValueOrDefault(k) + 1; }
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            ModelAsset md; ModelMesh[] ms; ulong[] tab; int[] pm;
            try { md = ModelAsset.Read(pk, a); ms = md.LoadMeshes(pk, Open); tab = md.FindMaterialTable(pk); pm = md.FindMeshMaterials(pk, ms.Length); } catch { Add("model failed"); continue; }
            for (int k = 0; k < ms.Length; k++)
            {
                if (pm == null) { Add(ms.Length == 1 ? "single mesh, slot 0" : "NO mesh->material table"); }
                int slot = pm != null ? pm[k] : Math.Min(k, tab.Length - 1);
                if (slot < 0 || slot >= tab.Length) { Add("slot out of range"); if (shown++ < 6) Console.WriteLine($"   {Path.GetFileName(f)} mesh {k}/{ms.Length} slot {slot} table {tab.Length}"); continue; }
                ulong g = tab[slot];
                if (pk.Assets.Any(x => x.Type == "matl" && x.Guid == g)) Add("mesh matl in pak");
                else if (index.ContainsKey(g)) Add("mesh matl via index");
                else { Add("MESH MATL UNRESOLVABLE"); if (shown++ < 6) Console.WriteLine($"   unresolved {g:x} {Path.GetFileName(f)} mesh {k}/{ms.Length} slot {slot} table {tab.Length}"); }
            }
        }
    }
    foreach (var kv in h) Console.WriteLine($"{kv.Value,5}  {kv.Key}");
    return 0;
}
if (args[0] == "--guidfull")
{
    // --guidfull <paksdir> <glob> <hex...>: full parse (not tables-only) and search assets + all 8-byte-aligned raw values
    var want = args.Skip(3).Select(x => Convert.ToUInt64(x, 16)).ToHashSet();
    foreach (var f in Directory.GetFiles(args[1], args[2]).OrderBy(x => x, StringComparer.Ordinal))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.GetType().Name}"); continue; }
        foreach (var a in pk.Assets) if (want.Contains(a.Guid)) Console.WriteLine($"ASSET {a.Guid:x} {a.Type} in {Path.GetFileName(f)}");
        for (int o = 0; o + 8 <= pk.Body.Length; o += 8) { var v = BitConverter.ToUInt64(pk.Body, o); if (want.Contains(v)) { Console.WriteLine($"raw {v:x} at {o} in {Path.GetFileName(f)}"); break; } }
    }
    return 0;
}
if (args[0] == "--tablecmp")
{
    var f = args[1]; var sw0 = System.Diagnostics.Stopwatch.StartNew(); var full = RPakFile.Parse(File.ReadAllBytes(f)); Console.WriteLine($"full parse {sw0.Elapsed.TotalSeconds:F1}s, body {full.Body.Length >> 20} MiB"); var tb = full;
    Console.WriteLine($"full: assets {full.Assets.Length} txtr {full.Assets.Count(a => a.Type == "txtr")} matl {full.Assets.Count(a => a.Type == "matl")}; tables-only: assets {tb.Assets.Length} txtr {tb.Assets.Count(a => a.Type == "txtr")} matl {tb.Assets.Count(a => a.Type == "matl")}");
    return 0;
}
if (args[0] == "--lazytest")
{
    var f = args[1]; var guids = args.Skip(2).Select(x => Convert.ToUInt64(x, 16)).ToArray(); var dir = Path.GetDirectoryName(f);
    var sw = System.Diagnostics.Stopwatch.StartNew(); var lazy = RPakFile.Open(new FileRA(f)); Console.WriteLine($"lazy open {sw.Elapsed.TotalSeconds:F2}s lazy={lazy.IsLazy} assets {lazy.Assets.Length}");
    sw.Restart(); var full = RPakFile.Parse(File.ReadAllBytes(f)); Console.WriteLine($"full parse {sw.Elapsed.TotalSeconds:F2}s");
    var c1 = new Dictionary<string, StarpakFile>(); var c2 = new Dictionary<string, StarpakFile>();
    StarpakFile Op(Dictionary<string, StarpakFile> c, string r) { if (c.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; c[r] = s2; return s2; }
    foreach (var g in guids)
    {
        sw.Restart(); var la = lazy.Assets.First(x => x.Guid == g && x.Type == "matl"); var ml = MaterialAsset.Read(lazy, la); var fa = full.Assets.First(x => x.Guid == g && x.Type == "matl"); var mf = MaterialAsset.Read(full, fa);
        Console.WriteLine($"matl {g:x}: lazy '{ml.Name}' vs full '{mf.Name}' same={ml.Name == mf.Name && ml.TextureGuids.SequenceEqual(mf.TextureGuids)} ({sw.ElapsedMilliseconds} ms)");
        foreach (var tg in ml.TextureGuids.Take(2).Where(x => x != 0))
        {
            var lt = lazy.Assets.FirstOrDefault(x => x.Guid == tg && x.Type == "txtr"); if (lt.Type != "txtr") { Console.WriteLine($"   tex {tg:x} not in common"); continue; }
            sw.Restart(); var tl = TextureAsset.Read(lazy, lt); var a1 = tl.LoadMips(lazy, r => Op(c1, r)); var ft = full.Assets.First(x => x.Guid == tg && x.Type == "txtr"); var tf = TextureAsset.Read(full, ft); var a2 = tf.LoadMips(full, r => Op(c2, r));
            bool same = a1.Length == a2.Length && Enumerable.Range(0, a1.Length).All(i => (a1[i] == null && a2[i] == null) || (a1[i] != null && a2[i] != null && a1[i].AsSpan().SequenceEqual(a2[i])));
            Console.WriteLine($"   tex {tg:x} fmt {tl.Format} {tl.Width}x{tl.Height}: all mips identical={same} ({sw.ElapsedMilliseconds} ms)");
        }
    }
    return 0;
}
if (args[0] == "--mdlnames")
{
    foreach (var f in args.Skip(1))
    {
        var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        Console.WriteLine(Path.GetFileName(f));
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            var md = ModelAsset.Read(pk, a); var ms = md.LoadMeshes(pk, Open); var tab = md.FindMaterialTable(pk);
            int at = pk.Resolve(md.StudioPtr); var names = new List<string>();
            if (at >= 0) { int end = Math.Min(pk.Body.Length, at + 4096); var sb = new System.Text.StringBuilder(); for (int i = at; i < end; i++) { byte c = pk.Body[i]; if (c >= 32 && c < 127) sb.Append((char)c); else { if (sb.Length >= 6) names.Add(sb.ToString()); sb.Clear(); } } }
            float[] b = md.Bounds; var mat = tab.Select(g => pk.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g)).Where(x => x.Type == "matl").Select(x => MaterialAsset.Read(pk, x).Name?.Split('/').Last()).ToArray();
            Console.WriteLine($"  mdl_ guid {a.Guid:x} meshes {ms.Length} verts {ms.Sum(m => m.VertexCount)} strings [{string.Join(" | ", names.Take(4))}] bounds [{(b == null ? "-" : string.Join(",", b.Select(v => v.ToString("0.0"))))}] mats [{string.Join(",", mat.Take(6))}]");
        }
    }
    return 0;
}
if (args[0] == "--viewcheck")
{
    var files = Directory.GetFiles(args[1], "root_lgnd_skins_*_w.rpak").Where(x => !x.Contains("(")).OrderBy(x => x).ToList(); var h = new SortedDictionary<string, int>();
    foreach (var f in files.Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        int w = 0, v = 0; foreach (var a in pk.Assets.Where(x => x.Type == "mdl_")) { if (ModelAsset.Read(pk, a).IsViewModel(pk)) v++; else w++; }
        var k = $"world {w}, view {v}"; h[k] = h.GetValueOrDefault(k) + 1; if (w == 0 && h[k] <= 2) Console.WriteLine("  no world model: " + Path.GetFileName(f));
    }
    foreach (var kv in h) Console.WriteLine($"{kv.Value,5}  {kv.Key}");
    return 0;
}
if (args[0] == "--eyes")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var all = Directory.GetFiles(Path.GetDirectoryName(f), "common.rpak"); var common = RPakFile.Open(new FileRA(all[0]));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_" && !ModelAsset.Read(pk, x).IsViewModel(pk)))
    {
        var md = ModelAsset.Read(pk, a); var ms = md.LoadMeshes(pk, Open); var tab = md.FindMaterialTable(pk); var pm = md.FindMeshMaterials(pk, ms.Length);
        Console.WriteLine($"world mdl: {ms.Length} meshes, table {tab.Length}");
        for (int k = 0; k < ms.Length; k++)
        {
            int slot = pm != null ? pm[k] : k; ulong g = slot < tab.Length ? tab[slot] : 0; var src = pk; var ma = pk.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g);
            if (ma.Type != "matl") { src = common; ma = common.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); }
            string name = ma.Type == "matl" ? MaterialAsset.Read(src, ma).Name.Split('/').Last() : "(unresolved)"; var m2 = ma.Type == "matl" ? MaterialAsset.Read(src, ma) : null;
            Console.WriteLine($"  mesh {k}: slot {slot} verts {ms[k].VertexCount} flags {ms[k].Flags:x} mat {name} shaderset {m2?.ShaderSetGuid:x} surface {m2?.Surface}");
        }
        Console.WriteLine("  table: " + string.Join(", ", tab.Select((g, i) => { var q = pk.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); var sp = pk; if (q.Type != "matl") { sp = common; q = common.Assets.FirstOrDefault(x => x.Type == "matl" && x.Guid == g); } return $"{i}:{(q.Type == "matl" ? MaterialAsset.Read(sp, q).Name.Split('/').Last() : "?")}"; })));
    }
    return 0;
}
if (args[0] == "--slotsguid")
{
    // --slotsguid <common.rpak> <outprefix> <matl guid>: export the textures of one matl in common.rpak
    var dir = Path.GetDirectoryName(args[1]); var pk = RPakFile.Open(new FileRA(args[1])); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var g = Convert.ToUInt64(args[3], 16); var m = MaterialAsset.Read(pk, pk.Assets.First(x => x.Type == "matl" && x.Guid == g)); Console.WriteLine($"{m.Name} shaderset {m.ShaderSetGuid:x} slots {m.TextureGuids.Length}");
    for (int i = 0; i < m.TextureGuids.Length; i++)
    {
        var tg = m.TextureGuids[i]; var ta = pk.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == tg); if (tg == 0 || ta.Type != "txtr") { Console.WriteLine($"slot {i}: {(tg == 0 ? "empty" : "not in common")}"); continue; }
        var t0 = TextureAsset.Read(pk, ta); var mips = t0.LoadMips(pk, Open); int f = Array.FindIndex(mips, x => x != null); Console.WriteLine($"slot {i}: fmt {t0.Format} {t0.Width}x{t0.Height}");
        File.WriteAllBytes($"{args[2]}_s{i}_f{t0.Format}_{t0.Width >> f}.raw", mips[f]);
    }
    return 0;
}
if (args[0] == "--albedoexp")
{
    // --albedoexp <paksdir> <outdir> <n> <seed>: export slot-0 albedo of skin materials whose format has alpha (DXT3/5, BC7) as <i>_<fmt>_<w>_<matname>.raw
    Directory.CreateDirectory(args[1] + "/../_x"); var outdir = args[2]; Directory.CreateDirectory(outdir);
    var files = Directory.GetFiles(args[1], "root_lgnd_skins_*_w.rpak").Where(x => !x.Contains("(")).OrderBy(x => x).ToList(); var rnd = new Random(int.Parse(args[4])); int n = 0;
    foreach (var f in files.OrderBy(_ => rnd.Next()).Take(int.Parse(args[3])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; } var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
        foreach (var ma in pk.Assets.Where(x => x.Type == "matl"))
        {
            var m = MaterialAsset.Read(pk, ma); if (m.TextureGuids.Length == 0 || m.TextureGuids[0] == 0) continue;
            var ta = pk.Assets.FirstOrDefault(x => x.Type == "txtr" && x.Guid == m.TextureGuids[0]); if (ta.Type != "txtr") continue;
            var t0 = TextureAsset.Read(pk, ta); if (t0.Format is not (2 or 3 or 4 or 5 or 12 or 13)) continue;
            var mips = t0.LoadMips(pk, Open); int fi = Array.FindIndex(mips, x => x != null); if (fi < 0 || (t0.Width >> fi) > 1024) { fi = Array.FindIndex(mips, (x) => x != null); int j = fi; while (j < mips.Length && (t0.Width >> j) > 512) j++; if (j >= mips.Length || mips[j] == null) continue; fi = j; }
            File.WriteAllBytes($"{outdir}/{n++}_{t0.Format}_{t0.Width >> fi}_{m.Name.Split('/').Last()}.raw", mips[fi]);
        }
    }
    Console.WriteLine($"exported {n}");
    return 0;
}
if (args[0] == "--studiodump")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); int idx = int.Parse(args[2]); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(idx); var md = ModelAsset.Read(pk, a);
    int at = pk.Resolve(md.StudioPtr); int pageEnd = pk.Resolve(new RPakPtr(md.StudioPtr.Page, pk.Pages[md.StudioPtr.Page].Size));
    Console.WriteLine($"studio at {at} page {md.StudioPtr.Page}+{md.StudioPtr.Offset:x}, page bytes left {pageEnd - at}");
    int from = args.Length > 4 ? int.Parse(args[4]) : 0; int len = Math.Min(int.Parse(args[3]), pageEnd - at);
    for (int o = from; o < len; o += 16) { Console.Write($"{o:x3}: "); for (int k = 0; k < 16 && o + k < len; k += 4) { uint u = BitConverter.ToUInt32(pk.Body, at + o + k); Console.Write($"{u:x8}({(int)u}) "); } Console.WriteLine(); }
    return 0;
}
if (args[0] == "--strs")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); int idx = int.Parse(args[2]); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(idx); var md = ModelAsset.Read(pk, a);
    int at = pk.Resolve(md.StudioPtr); int pageEnd = pk.Resolve(new RPakPtr(md.StudioPtr.Page, pk.Pages[md.StudioPtr.Page].Size));
    var sb = new System.Text.StringBuilder(); int st = 0;
    for (int i = at; i < pageEnd; i++) { byte c = pk.Body[i]; if (c >= 32 && c < 127) { if (sb.Length == 0) st = i - at; sb.Append((char)c); } else { if (sb.Length >= 3 && c == 0) Console.WriteLine($"  {st:x4} ({st}): {sb}"); sb.Clear(); } }
    return 0;
}
if (args[0] == "--studioraw")
{
    var pk = RPakFile.Parse(File.ReadAllBytes(args[1])); int idx = int.Parse(args[2]); var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(idx); var md = ModelAsset.Read(pk, a);
    int at = pk.Resolve(md.StudioPtr); int pageEnd = pk.Resolve(new RPakPtr(md.StudioPtr.Page, pk.Pages[md.StudioPtr.Page].Size));
    File.WriteAllBytes(args[3], pk.Body.AsSpan(at, pageEnd - at).ToArray()); Console.WriteLine($"{pageEnd - at} bytes");
    return 0;
}
if (args[0] == "--vbones")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2])); var ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open);
    for (int k = 0; k < ms.Length; k++)
    {
        var m = ms[k]; int st = m.Stride; var raw = m.Raw; Console.WriteLine($"mesh {k}: stride {st} verts {m.VertexCount} rawlen {raw?.Length}");
        if (raw == null) continue;
        for (int v = 0; v < Math.Min(4, m.VertexCount); v++) Console.WriteLine("   " + BitConverter.ToString(raw, v * st, st).Replace("-", ""));
        int nb = st >= 28 ? 8 : 0; if (nb == 0) continue;
        var mn = new int[8]; var mx = new int[8]; for (int i = 0; i < 8; i++) { mn[i] = 255; mx[i] = 0; }
        for (int v = 0; v < m.VertexCount; v++) for (int i = 0; i < 8; i++) { int b = raw[v * st + 8 + i]; mn[i] = Math.Min(mn[i], b); mx[i] = Math.Max(mx[i], b); }
        Console.WriteLine("   bytes 8..15 min " + string.Join(",", mn) + " max " + string.Join(",", mx));
    }
    return 0;
}
if (args[0] == "--vexport")
{
    // --vexport <rpak> <mdlindex> <outprefix>: per mesh: <p>_k.v (float x,y,z + raw 28 bytes per vertex as text)
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var a = pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2])); var ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open);
    for (int k = 0; k < ms.Length; k++) { var m = ms[k]; using var w = new StreamWriter($"{args[3]}_{k}.v"); w.WriteLine($"{m.Stride} {m.VertexCount}");
        for (int v = 0; v < m.VertexCount; v++) w.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1} {2} {3}", m.Positions[v*3], m.Positions[v*3+1], m.Positions[v*3+2], BitConverter.ToString(m.Raw, v * m.Stride, m.Stride).Replace("-", ""))); }
    return 0;
}
if (args[0] == "--vgraw")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var md = ModelAsset.Read(pk, pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]))); md.LoadMeshes(pk, Open);
    File.WriteAllBytes(args[3], md.VertexGroup); Console.WriteLine(md.VertexGroup.Length + " bytes"); return 0;
}
if (args[0] == "--skelsurvey")
{
    int ok = 0, bad = 0, unsorted = 0, many = 0, maxBones = 0, remapBad = 0, multi = 0, noRemap = 0;
    foreach (var f in Directory.GetFiles(args[1], "root_lgnd_skins_*_w.rpak").Where(x => !Path.GetFileName(x).Contains("(")).OrderBy(x => x).Take(int.Parse(args[2])))
    {
        RPakFile pk; try { pk = RPakFile.Parse(File.ReadAllBytes(f)); } catch { continue; }
        int worlds = 0;
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            var md = ModelAsset.Read(pk, a); if (md.IsViewModel(pk)) continue; worlds++;
            var sk = md.ReadSkeleton(pk);
            if (sk == null) { bad++; Console.WriteLine("  no skeleton: " + Path.GetFileName(f)); continue; }
            ok++; maxBones = Math.Max(maxBones, sk.BoneCount); if (sk.Names == null) Console.WriteLine("  no names: " + Path.GetFileName(f)); else if (!new[]{"def_c_hip","def_c_spineB","def_c_neckB","def_c_head","def_l_thigh","def_r_wrist","def_l_ball","def_r_elbow"}.All(x => sk.Names.Contains(x))) Console.WriteLine("  not humanoid: " + Path.GetFileName(f));
            if (sk.BoneCount > 255) many++;
            for (int i = 0; i < sk.BoneCount; i++) if (sk.Parents[i] >= i) { unsorted++; break; }
            if (sk.Remap == null) noRemap++;
        }
        if (worlds > 1) multi++;
    }
    Console.WriteLine($"ok {ok} bad {bad} unsortedParents {unsorted} >255bones {many} maxBones {maxBones} noRemap {noRemap} paksWithMultipleWorldModels {multi}");
    return 0;
}
if (args[0] == "--skincheck")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var md = ModelAsset.Read(pk, pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]))); var ms = md.LoadMeshes(pk, Open); var sk = md.ReadSkeleton(pk);
    int n = sk.BoneCount; var wp = new System.Numerics.Vector3[n]; var wq = new System.Numerics.Quaternion[n];
    for (int i = 0; i < n; i++) { var lp = new System.Numerics.Vector3(sk.LocalPositions[i*3], sk.LocalPositions[i*3+1], sk.LocalPositions[i*3+2]); var lq = new System.Numerics.Quaternion(sk.LocalRotations[i*4], sk.LocalRotations[i*4+1], sk.LocalRotations[i*4+2], sk.LocalRotations[i*4+3]);
        int p = sk.Parents[i]; if (p < 0) { wp[i] = lp; wq[i] = lq; } else { wp[i] = wp[p] + System.Numerics.Vector3.Transform(lp, wq[p]); wq[i] = wq[p] * lq; } }
    Console.WriteLine($"bones {n}, remap {sk.Remap?.Length}, head bone 11 world {wp[11]}");
    for (int k = 0; k < ms.Length; k++)
    {
        var m = ms[k]; bool has = m.BuildSkin(sk.Remap, n); if (!has) { Console.WriteLine($"mesh {k}: stride {m.Stride} no skin"); continue; }
        double tot = 0, tot0 = 0; int nv = m.VertexCount;
        for (int v = 0; v < nv; v++) { var pos = new System.Numerics.Vector3(m.Positions[v*3], m.Positions[v*3+1], m.Positions[v*3+2]); var acc = System.Numerics.Vector3.Zero; for (int j = 0; j < 4; j++) acc += wp[m.BoneIds[v*4+j]] * (m.BoneWeights[v*4+j] / 255f); tot += (pos - acc).Length(); tot0 += (pos - wp[m.BoneIds[v*4]]).Length(); }
        Console.WriteLine($"mesh {k}: verts {nv} mean dist to weighted bones {tot/nv:F2}, to first bone only {tot0/nv:F2}");
    }
    return 0;
}
if (args[0] == "--bonecheck")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var md = ModelAsset.Read(pk, pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]))); var sk = md.ReadSkeleton(pk); int n = sk.BoneCount;
    var wp = new System.Numerics.Vector3[n]; var wq = new System.Numerics.Quaternion[n]; double maxP = 0, maxR = 0; int worst = 0;
    for (int i = 0; i < n; i++) { var lp = new System.Numerics.Vector3(sk.LocalPositions[i*3], sk.LocalPositions[i*3+1], sk.LocalPositions[i*3+2]); var lq = new System.Numerics.Quaternion(sk.LocalRotations[i*4], sk.LocalRotations[i*4+1], sk.LocalRotations[i*4+2], sk.LocalRotations[i*4+3]);
        int p = sk.Parents[i]; if (p < 0) { wp[i] = lp; wq[i] = lq; } else { wp[i] = wp[p] + System.Numerics.Vector3.Transform(lp, wq[p]); wq[i] = wq[p] * lq; }
        var tp = new System.Numerics.Vector3(sk.WorldPositions[i*3], sk.WorldPositions[i*3+1], sk.WorldPositions[i*3+2]); var tq = new System.Numerics.Quaternion(sk.WorldRotations[i*4], sk.WorldRotations[i*4+1], sk.WorldRotations[i*4+2], sk.WorldRotations[i*4+3]);
        double dp = (wp[i] - tp).Length(); var a = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, wq[i]); var b = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, tq); var a2 = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, wq[i]); var b2 = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, tq);
        double dr = Math.Max((a - b).Length(), (a2 - b2).Length()); if (dp > maxP) { maxP = dp; worst = i; } maxR = Math.Max(maxR, dr); }
    Console.WriteLine($"max position error {maxP:F4} (bone {worst}), max rotation error {maxR:F4}"); return 0;
}
if (args[0] == "--driverdist")
{
    var f = args[1]; var pk = RPakFile.Parse(File.ReadAllBytes(f)); var dir = Path.GetDirectoryName(f); var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string r) { if (cache.TryGetValue(r, out var s2)) return s2; var path = Path.GetFullPath(Path.Combine(dir, "..", "..", r)); s2 = File.Exists(path) ? new StarpakFile(new FileRA(path)) : null; cache[r] = s2; return s2; }
    var md = ModelAsset.Read(pk, pk.Assets.Where(x => x.Type == "mdl_").ElementAt(int.Parse(args[2]))); var ms = md.LoadMeshes(pk, Open); var sk = md.ReadSkeleton(pk); int n = sk.BoneCount;
    var body = new bool[n]; foreach (var nm in new[]{"def_c_hip","def_c_spineB","def_c_neckB","def_c_head","def_l_thigh","def_l_knee","def_l_ankle","def_l_shoulder","def_l_elbow","def_l_wrist","def_r_thigh","def_r_knee","def_r_ankle","def_r_shoulder","def_r_elbow","def_r_wrist"}) body[Array.IndexOf(sk.Names, nm)] = true;
    var driver = new int[n]; for (int i = 0; i < n; i++) { int b = i; while (b >= 0 && !body[b]) b = sk.Parents[b]; driver[i] = b >= 0 ? b : Array.IndexOf(sk.Names, "def_c_hip"); }
    var perBone = new Dictionary<string, (int n, double max, double sum)>(); int far = 0, tot = 0;
    foreach (var m in ms) { if (!m.BuildSkin(sk.Remap, n)) continue; m.RemapBones(driver);
        for (int v = 0; v < m.VertexCount; v++) { int b = m.BoneIds[v*4]; var d = Math.Sqrt(Math.Pow(m.Positions[v*3]-sk.WorldPositions[b*3],2)+Math.Pow(m.Positions[v*3+1]-sk.WorldPositions[b*3+1],2)+Math.Pow(m.Positions[v*3+2]-sk.WorldPositions[b*3+2],2));
            var k = sk.Names[b]; perBone.TryGetValue(k, out var e); perBone[k] = (e.n+1, Math.Max(e.max, d), e.sum+d); tot++; if (d > 25) far++; } }
    foreach (var kv in perBone.OrderByDescending(x => x.Value.n)) Console.WriteLine($"{kv.Key,-20} verts {kv.Value.n,6}  mean dist {kv.Value.sum/kv.Value.n:F1}  max {kv.Value.max:F1}");
    Console.WriteLine($"verts farther than 25 from their body bone: {far}/{tot}"); return 0;
}
if (args[0] == "--types")
{
    foreach (var f in args.Skip(1)) { var pk = RPakFile.Parse(File.ReadAllBytes(f)); Console.WriteLine(Path.GetFileName(f) + ": " + string.Join(", ", pk.Assets.GroupBy(a => a.Type).Select(g => g.Key + "=" + g.Count()))); }
    return 0;
}
if (args[0] == "--asset")
{
    // --asset <rpak> <type> <index> [bytes]: header dump, pointers it holds, and the data block
    var pk = RPakFile.Open(new FileRA(args[1])); var a = pk.Assets.Where(x => x.Type == args[2]).ElementAt(int.Parse(args[3])); int len = args.Length > 4 ? int.Parse(args[4]) : 256;
    Console.WriteLine($"{a.Type} guid {a.Guid:x} version {a.Version} headerSize {a.HeaderSize} head page {a.Head.Page}+{a.Head.Offset:x} data page {a.Data.Page}+{a.Data.Offset:x} starpak {a.StarpakOffset:x} deps {a.DependenciesCount}");
    int h = pk.Resolve(a.Head);
    for (int o = 0; o < a.HeaderSize; o += 16) { Console.Write($"h{o:x3}: "); for (int k = 0; k < 16 && o + k < a.HeaderSize; k += 4) Console.Write($"{BitConverter.ToUInt32(pk.Body, h + o + k):x8} "); Console.WriteLine(); }
    if (a.Data.Page < pk.Pages.Length) { int d = pk.Resolve(a.Data); int pend = pk.Resolve(new RPakPtr(a.Data.Page, pk.Pages[a.Data.Page].Size)); len = Math.Min(len, pend - d); Console.WriteLine($"data at page {a.Data.Page}+{a.Data.Offset:x}, {pend - d} bytes to page end");
      for (int o = 0; o < len; o += 16) { Console.Write($"d{o:x3}: "); for (int k = 0; k < 16 && o + k < len; k++) Console.Write($"{pk.Body[d + o + k]:x2}" + (k % 4 == 3 ? " " : "")); Console.WriteLine(); } }
    return 0;
}
if (args[0] == "--typesurvey")
{
    var counts = new SortedDictionary<string, (int n, int paks, string example)>();
    foreach (var f in Directory.GetFiles(args[1], "*.rpak").Where(x => !Path.GetFileName(x).Contains("(")))
    {
        RPakFile pk; try { pk = RPakFile.ParseTables(new FileRA(f)); } catch { continue; }
        foreach (var g in pk.Assets.GroupBy(a => a.Type)) { counts.TryGetValue(g.Key, out var e); counts[g.Key] = (e.n + g.Count(), e.paks + 1, e.example ?? Path.GetFileName(f)); }
    }
    foreach (var kv in counts) Console.WriteLine($"{kv.Key}: {kv.Value.n} assets in {kv.Value.paks} paks, e.g. {kv.Value.example}");
    return 0;
}
if (args[0] == "--ptr")
{
    var pk = RPakFile.Open(new FileRA(args[1])); uint page = uint.Parse(args[2]); uint off = Convert.ToUInt32(args[3], 16); int len = int.Parse(args[4]);
    int d = pk.Resolve(new RPakPtr(page, off)); int pend = pk.Resolve(new RPakPtr(page, pk.Pages[page].Size)); len = Math.Min(len, pend - d);
    Console.WriteLine($"page {page}+{off:x}, {pend - d} bytes to page end");
    for (int o = 0; o < len; o += 16) { Console.Write($"{o:x4}: "); for (int k = 0; k < 16 && o + k < len; k += 4) Console.Write($"{BitConverter.ToUInt32(pk.Body, d + o + k):x8} "); Console.Write(" "); for (int k = 0; k < 16 && o + k < len; k++) { var c = pk.Body[d + o + k]; Console.Write(c >= 32 && c < 127 ? (char)c : '.'); } Console.WriteLine(); }
    return 0;
}
if (args[0] == "--aseqnames")
{
    var pk = RPakFile.Open(new FileRA(args[1])); string filter = args.Length > 2 ? args[2] : ""; int shown = 0, total = 0, max = args.Length > 3 ? int.Parse(args[3]) : 40;
    foreach (var a in pk.Assets.Where(x => x.Type == "aseq"))
    {
        total++; try {
            int h = pk.Resolve(a.Head); var np = new RPakPtr(BitConverter.ToUInt32(pk.Body, h + 8), BitConverter.ToUInt32(pk.Body, h + 12)); int n = pk.Resolve(np); int e = n; while (pk.Body[e] != 0) e++;
            var name = System.Text.Encoding.ASCII.GetString(pk.Body, n, e - n); if (name.Contains(filter, StringComparison.OrdinalIgnoreCase) && shown++ < max) Console.WriteLine($"{a.Guid:x} {name}"); } catch { }
    }
    Console.WriteLine($"{shown} of {total} match"); return 0;
}
if (args[0] == "--mdlnames")
{
    var pk = RPakFile.Open(new FileRA(args[1])); var body = pk.Body; string filter = args.Length > 2 ? args[2] : ""; int shown = 0, total = 0, max = args.Length > 3 ? int.Parse(args[3]) : 40;
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        total++; try {
            int h = pk.Resolve(a.Head); var np = new RPakPtr(BitConverter.ToUInt32(body, h + 8), BitConverter.ToUInt32(body, h + 12)); int n = pk.Resolve(np); int e = n; while (body[e] != 0) e++;
            var name = System.Text.Encoding.ASCII.GetString(body, n, e - n); if (name.Contains(filter, StringComparison.OrdinalIgnoreCase) && shown++ < max) Console.WriteLine($"{a.Guid:x} {name} data={(a.Data.Page == uint.MaxValue ? "none" : "page" + a.Data.Page)} starpak={(a.StarpakOffset == ulong.MaxValue ? "-" : "yes")}"); } catch { }
    }
    Console.WriteLine($"{shown} of {total} match"); return 0;
}
if (args[0] == "--patchinfo")
{
    foreach (var f in args.Skip(1))
    {
        var file = File.ReadAllBytes(f); var body = RPakLoader.ReadBody(file, out var h);
        Console.WriteLine($"{Path.GetFileName(f)}: patchIndex {h.PatchIndex} pages {h.PageCount} assets {h.AssetCount} dsz {h.DecompressedSize} csz {h.CompressedSize} flags {h.Flags:x} body {body?.Length}");
        if (body != null) { Console.Write("  prefix: "); for (int i = 0; i < 0x30; i++) Console.Write($"{body[i]:x2}" + (i % 4 == 3 ? " " : "")); Console.WriteLine(); Console.WriteLine($"  streamSize {BitConverter.ToInt32(body, 0)} firstPage {BitConverter.ToInt32(body, 4)}"); }
    }
    return 0;
}
if (args[0] == "--patchtest")
{
    // --patchtest <paks dir> <stem> [filter]: rebuild <stem>(01).rpak and check every mdl_ name reads as text
    var dir = args[1]; var stem = args[2]; string filter = args.Length > 3 ? args[3] : "mdl/weapons";
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var pak = RPakFile.OpenPatched(new FileRA(Path.Combine(dir, stem + "(01).rpak")), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak")));
    Console.WriteLine($"opened in {sw.Elapsed.TotalSeconds:F1}s: pages {pak.Pages.Length}, assets {pak.Assets.Length}, patched {pak.IsPatched}");
    var body = pak.Body; int mdl = 0, good = 0, bad = 0, matched = 0; var shown = new List<string>();
    foreach (var a in pak.Assets.Where(x => x.Type == "mdl_"))
    {
        mdl++;
        try {
            int h = pak.Resolve(a.Head); int n = pak.Resolve(new RPakPtr(BitConverter.ToUInt32(body, h + 8), BitConverter.ToUInt32(body, h + 12)));
            int e = n; while (body[e] != 0 && e - n < 300) e++;
            var name = System.Text.Encoding.ASCII.GetString(body, n, e - n);
            if (name.StartsWith("mdl/") && name.EndsWith(".rmdl") && name.All(c => c >= 32 && c < 127)) { good++; if (name.Contains(filter, StringComparison.OrdinalIgnoreCase)) { matched++; if (shown.Count < 5) shown.Add(name); } } else { bad++; if (bad <= 3) Console.WriteLine("  bad name: " + name.Substring(0, Math.Min(60, name.Length))); }
        } catch (Exception ex) { bad++; if (bad <= 3) Console.WriteLine("  error: " + ex.Message); }
    }
    Console.WriteLine($"mdl_ {mdl}: good names {good}, bad {bad}, matching '{filter}' {matched} in {sw.Elapsed.TotalSeconds:F1}s");
    foreach (var s in shown) Console.WriteLine("  " + s);
    return 0;
}
if (args[0] == "--surfaces")
{
    // --surfaces <pak file> [filter]: the surface property of every model in the pak
    var pk = RPakFile.Open(new FileRA(args[1])); var body = pk.Body; var counts = new SortedDictionary<string, int>(); string filter = args.Length > 2 ? args[2] : "";
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        try {
            int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(body, h + 8), BitConverter.ToUInt32(body, h + 12))); int e = n; while (body[e] != 0 && e - n < 300) e++;
            var name = System.Text.Encoding.ASCII.GetString(body, n, e - n); if (!name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var s = ModelAsset.Read(pk, a).ReadSurfaceProp(pk) ?? "(none)"; counts[s] = counts.GetValueOrDefault(s) + 1;
        } catch { }
    }
    foreach (var kv in counts.OrderByDescending(k => k.Value).Take(25)) Console.WriteLine($"{kv.Value,5} {kv.Key}");
    return 0;
}
if (args[0] == "--gameplay")
{
    var pk = RPakFile.Open(new FileRA(args[1]));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var m = ModelAsset.Read(pk, a); var sk = m.ReadSkeleton(pk); if (sk == null) continue;
        var (att, hit) = m.ReadGameplayData(pk, sk.BoneCount);
        Console.WriteLine($"model: bones {sk.BoneCount}, attachments {att.Length}, hitboxes {hit.Length}, surface {m.ReadSurfaceProp(pk)}");
        foreach (var t in att.Take(14)) Console.WriteLine($"  att {t.Name,-14} bone {sk.Names[t.Bone],-18} pos {t.Position[0]:F1},{t.Position[1]:F1},{t.Position[2]:F1}");
        foreach (var h in hit) Console.WriteLine($"  box group {h.Group} bone {sk.Names[h.Bone],-18} size {h.Max[0]-h.Min[0]:F1} x {h.Max[1]-h.Min[1]:F1} x {h.Max[2]-h.Min[2]:F1}");
    }
    return 0;
}
if (args[0] == "--mdlsurvey")
{
    // --mdlsurvey <paks dir> <out file>: pak<TAB>model name for every mdl_ in every pak (newest patch level applied where there is one)
    var dir = args[1]; using var outw = new StreamWriter(args[2]); int paks = 0, models = 0;
    foreach (var f in Directory.GetFiles(dir, "*.rpak").Where(x => !Path.GetFileName(x).Contains("(")).OrderBy(x => x))
    {
        try {
            var stem = Path.GetFileNameWithoutExtension(f); RPakFile pk;
            RPakFile tables = RPakFile.ParseTables(new FileRA(f)); if (!tables.Assets.Any(a => a.Type == "mdl_")) continue;
            var patch = Path.Combine(dir, stem + "(01).rpak");
            pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
            var body = pk.Body; paks++;
            foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
            {
                try { int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(body, h + 8), BitConverter.ToUInt32(body, h + 12))); int e = n; while (body[e] != 0 && e - n < 300) e++;
                    outw.WriteLine(Path.GetFileName(f) + "\t" + System.Text.Encoding.ASCII.GetString(body, n, e - n)); models++; } catch { }
            }
            outw.Flush(); pk = null; GC.Collect();
        } catch (Exception ex) { outw.WriteLine("#error\t" + Path.GetFileName(f) + "\t" + ex.Message); }
    }
    Console.WriteLine($"{paks} paks, {models} models"); return 0;
}
if (args[0] == "--weapontest")
{
    // --weapontest <paks dir> [name part]: load a model from the patched common.rpak and, when the base pak has it too, compare the two
    var dir = args[1]; var want = args.Length > 2 ? args[2] : "r301_base_w";
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); if (!File.Exists(full)) return null; if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
    string NameOf(RPakFile pk, RPakAsset a) { var b = pk.Body; int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++; return System.Text.Encoding.ASCII.GetString(b, n, e - n); }
    var patched = RPakFile.OpenPatched(new FileRA(Path.Combine(dir, "common(01).rpak")), l => new FileRA(Path.Combine(dir, "common" + (l == 0 ? "" : $"({l:D2})") + ".rpak")));
    RPakAsset? found = null; string full2 = null;
    foreach (var a in patched.Assets.Where(x => x.Type == "mdl_")) { var nm = NameOf(patched, a); if (nm.Contains(want, StringComparison.OrdinalIgnoreCase)) { found = a; full2 = nm; break; } }
    if (found == null) { Console.WriteLine("not found"); return 1; }
    var meshes = ModelAsset.Read(patched, found.Value).LoadMeshes(patched, Open);
    Console.WriteLine($"{full2}: {meshes.Length} meshes, vertices {meshes.Sum(m => m.VertexCount)}");
    foreach (var m in meshes) { float[] mn = { 1e9f, 1e9f, 1e9f }, mx = { -1e9f, -1e9f, -1e9f }; for (int i = 0; i < m.VertexCount; i++) for (int k = 0; k < 3; k++) { var v = m.Positions[i * 3 + k]; mn[k] = Math.Min(mn[k], v); mx[k] = Math.Max(mx[k], v); } Console.WriteLine($"  mesh verts {m.VertexCount} tris {m.Indices.Length / 3} size {mx[0]-mn[0]:F1} x {mx[1]-mn[1]:F1} x {mx[2]-mn[2]:F1}"); }
    var baseFile = RPakFile.Open(new FileRA(Path.Combine(dir, "common.rpak")));
    foreach (var a in baseFile.Assets.Where(x => x.Type == "mdl_" && x.Guid == found.Value.Guid))
    {
        var other = ModelAsset.Read(baseFile, a).LoadMeshes(baseFile, Open);
        bool same = other.Length == meshes.Length && other.Zip(meshes).All(t => t.First.VertexCount == t.Second.VertexCount && t.First.Positions.AsSpan().SequenceEqual(t.Second.Positions) && t.First.Indices.AsSpan().SequenceEqual(t.Second.Indices));
        Console.WriteLine($"  base pak has the same model: geometry identical = {same}");
    }
    return 0;
}
if (args[0] == "--scantime")
{
    foreach (var f in args.Skip(1))
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); var dir = Path.GetDirectoryName(f); var stem = Path.GetFileNameWithoutExtension(f);
        var patch = Path.Combine(dir, stem + "(01).rpak");
        var pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
        var opened = sw.Elapsed.TotalSeconds; var body = pk.Body; int n = 0;
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_")) { try { int h = pk.Resolve(a.Head); int at = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(body, h + 8), BitConverter.ToUInt32(body, h + 12))); if (at >= 0) n++; } catch { } }
        Console.WriteLine($"{Path.GetFileName(f)}: opened {opened:F1}s, {n} names in {sw.Elapsed.TotalSeconds:F1}s total, resident {pk.ResidentBytes / 1048576} MB, patched {pk.IsPatched}");
    }
    return 0;
}
if (args[0] == "--loadone")
{
    // --loadone <pak file> <name part>...: read the models with this name part and show the exception, if any
    var f = args[1]; var dir = Path.GetDirectoryName(f); var stem = Path.GetFileNameWithoutExtension(f);
    var cache = new Dictionary<string, StarpakFile>();
    StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); if (!File.Exists(full)) { Console.WriteLine("  missing starpak " + rel); return null; } if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
    var patch = Path.Combine(dir, stem + "(01).rpak");
    var pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var b = pk.Body; int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++;
        var nm = System.Text.Encoding.ASCII.GetString(b, n, e - n);
        if (!args.Skip(2).Any(w => nm.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
        try { var ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open); if (Environment.GetEnvironmentVariable("APEX_RAW") != null) foreach (var m in ms.Take(1)) { Console.WriteLine($"  stride {m.Stride} extra {m.StrideExtra} verts {m.VertexCount} tris {m.Indices.Length / 3} flags {m.Flags:x}"); for (int i = 0; i < 8; i++) Console.WriteLine("    " + BitConverter.ToString(m.Raw, i * m.Stride, m.Stride)); Console.WriteLine("    idx " + string.Join(" ", m.Indices.Take(24))); }
          if (Environment.GetEnvironmentVariable("APEX_DUMP") is string dumpDir) { var sbd = new System.Text.StringBuilder(); int vo = 0; foreach (var m in ms) { for (int i = 0; i < m.VertexCount; i++) sbd.AppendLine(FormattableString.Invariant($"v {m.Positions[i * 3]} {m.Positions[i * 3 + 1]} {m.Positions[i * 3 + 2]}")); for (int i = 0; i + 2 < m.Indices.Length; i += 3) sbd.AppendLine($"f {vo + m.Indices[i] + 1} {vo + m.Indices[i + 1] + 1} {vo + m.Indices[i + 2] + 1}"); vo += m.VertexCount; } File.WriteAllText(Path.Combine(dumpDir, Path.GetFileName(nm) + ".obj"), sbd.ToString()); } float lo = 1e9f, hi = -1e9f; foreach (var m in ms) for (int i = 0; i < m.Positions.Length; i++) { lo = Math.Min(lo, m.Positions[i]); hi = Math.Max(hi, m.Positions[i]); } Console.WriteLine($"{nm}: {ms.Length} meshes, verts {ms.Sum(m => m.VertexCount)}, coord range {lo:F1}..{hi:F1}, flags {string.Join(",", ms.Select(m => m.Flags.ToString("x")))}"); if (args.Length > 2 && (nm.Contains("vistas") || nm.Contains("stadium_screen") || nm.Contains("grass_panel"))) foreach (var m in ms) { var q = new float[3][]; for (int ax = 0; ax < 3; ax++) { q[ax] = Enumerable.Range(0, m.VertexCount).Select(i => m.Positions[i * 3 + ax]).OrderBy(v => v).ToArray(); } Console.WriteLine($"     p0/p5/p50/p95/p100 x {q[0][0]:F0}/{q[0][q[0].Length / 20]:F0}/{q[0][q[0].Length / 2]:F0}/{q[0][q[0].Length * 19 / 20]:F0}/{q[0][^1]:F0}  y {q[1][0]:F0}/{q[1][q[1].Length / 20]:F0}/{q[1][q[1].Length / 2]:F0}/{q[1][q[1].Length * 19 / 20]:F0}/{q[1][^1]:F0}  z {q[2][0]:F0}/{q[2][q[2].Length / 20]:F0}/{q[2][q[2].Length / 2]:F0}/{q[2][q[2].Length * 19 / 20]:F0}/{q[2][^1]:F0}"); } if (false) foreach (var m in ms) Console.WriteLine($"     mesh v{m.VertexCount} t{m.Indices.Length / 3} stride {m.Stride}"); }
        catch (Exception ex) { Console.WriteLine($"{nm}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').FirstOrDefault()}"); }
    }
    return 0;
}
if (args[0] == "--vgdebug")
{
    var f = args[1]; var dir = Path.GetDirectoryName(f); var stem = Path.GetFileNameWithoutExtension(f);
    var patch = Path.Combine(dir, stem + "(01).rpak");
    var pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var b = pk.Body; int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++;
        var nm = System.Text.Encoding.ASCII.GetString(b, n, e - n);
        if (!nm.Contains(args[2], StringComparison.OrdinalIgnoreCase)) continue;
        var m = ModelAsset.Read(pk, a);
        var t = typeof(ModelAsset); var fl = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        ulong so = (ulong)t.GetField("_starpakOffset", fl).GetValue(m); int studioAt = (int)t.GetField("_studioAt", fl).GetValue(m), studioEnd = (int)t.GetField("_studioEnd", fl).GetValue(m);
        Console.WriteLine($"{nm}: starpak offset {so:x}, index {so & 0xFFF}, refs {pk.StarpakRefs.Length}, studio {studioEnd - studioAt} bytes");
        var sp = new StarpakFile(new FileRA(Path.GetFullPath(Path.Combine(dir, "..", "..", pk.StarpakRefs[(int)(so & 0xFFF)].Replace('\\', '/')))));
        long off = (long)(so & ~0xFFFul); var blk = sp.ReadBlock(off);
        Console.WriteLine($"  block at {off:x}: size {sp.SizeAt(off)}, read {blk.Length}, first bytes {BitConverter.ToString(blk, 0, Math.Min(24, blk.Length))}");
        var studio = pk.Body.AsSpan(studioAt, studioEnd - studioAt);
        { var seen = new HashSet<uint>(); int hits = 0;
          for (int i = 0; i + 4 <= studio.Length; i++) { uint y = BitConverter.ToUInt32(studio.Slice(i)); if (y < 64 || y > (1u << 22) || !seen.Add(y)) continue; var buf = new byte[y]; if (Apex.Oodle.Oodle.TryDecompress(blk, buf, out int w) && w > 0) { { var sa = studio.ToArray(); var sb = new System.Text.StringBuilder(); for (int k = -6; k < 6; k++) if (i + 4 * k >= 0 && i + 4 * k + 4 <= sa.Length) sb.Append((4 * k) + ":" + BitConverter.ToUInt32(sa, i + 4 * k) + " "); Console.WriteLine("  around: " + sb); } Console.WriteLine($"  RAW {y} at {i} decompresses ({w}); head {BitConverter.ToString(buf, 0, 16)}"); try { var pm = ModelAsset.ParseVertexGroup(buf, null); Console.WriteLine($"  parsed {pm.Length} meshes"); } catch (Exception ex) { Console.WriteLine($"  parse: {ex.GetType().Name}: {ex.Message}"); for (int q = 0x20; q < 0x20 + 4 * 0x30; q += 4) Console.Write(BitConverter.ToUInt32(buf, q).ToString("x") + (q % 0x30 == 0x1c ? "\n    " : " ")); Console.WriteLine(); } if (++hits > 5) break; } }
          Console.WriteLine($"  scan: {seen.Count} distinct values, {hits} decode"); }
        int shown = 0;
        for (int i = 0; i + 8 <= studio.Length && shown < 0; i++)
        {
            uint x = BitConverter.ToUInt32(studio.Slice(i)), y = BitConverter.ToUInt32(studio.Slice(i + 4));
            if (x > 0 && y > x && y < (1u << 26) && y < 64u * x && ((x + 5 + 0xFFF) & ~0xFFFu) <= sp.SizeAt(off))
            {
                var buf = new byte[y]; bool ok = Apex.Oodle.Oodle.TryDecompress(blk, buf, out int w);
                Console.WriteLine($"  cand at {i}: comp {x} raw {y} decompress {ok} ({w}); head {BitConverter.ToString(buf, 0, Math.Min(16, buf.Length))}");
                shown++;
            }
        }
    }
    return 0;
}
if (args[0] == "--failsurvey")
{
    // --failsurvey <pak file>...: try to read the meshes of every model, count the failures by message
    foreach (var f in args.Skip(1))
    {
        var dir = Path.GetDirectoryName(f); var stem = Path.GetFileNameWithoutExtension(f);
        var cache = new Dictionary<string, StarpakFile>();
        StarpakFile Open(string rel) { var full = Path.GetFullPath(Path.Combine(dir, "..", "..", rel.Replace('\\', '/'))); if (!File.Exists(full)) return null; if (!cache.TryGetValue(full, out var s)) cache[full] = s = new StarpakFile(new FileRA(full)); return s; }
        var patch = Path.Combine(dir, stem + "(01).rpak");
        var pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
        int ok = 0, nul = 0; var errs = new Dictionary<string, (int n, string ex)>();
        foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
        {
            string nm = "?"; try { var b = pk.Body; int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++; nm = System.Text.Encoding.ASCII.GetString(b, n, e - n); } catch { }
            var swm = System.Diagnostics.Stopwatch.StartNew();
            try { var ms = ModelAsset.Read(pk, a).LoadMeshes(pk, Open); if (ms == null) nul++; else ok++; }
            catch (Exception ex) { var k = ex.GetType().Name + ": " + System.Text.RegularExpressions.Regex.Replace(ex.Message, @"\d+", "N"); errs.TryGetValue(k, out var c); errs[k] = (c.n + 1, c.ex ?? nm); Console.WriteLine($"  FAIL {k} {nm}"); }
            if (swm.ElapsedMilliseconds > 1000) Console.WriteLine($"  slow {swm.ElapsedMilliseconds} ms: {nm}");
        }
        Console.WriteLine($"{Path.GetFileName(f)}: ok {ok}, null {nul}, failed {errs.Values.Sum(v => v.n)}");
        foreach (var kv in errs.OrderByDescending(k => k.Value.n)) Console.WriteLine($"   {kv.Value.n,5}  {kv.Key}   e.g. {kv.Value.ex}");
    }
    return 0;
}
if (args[0] == "--vistamat")
{
    var dir = args[1]; var cm = RPakFile.Open(new FileRA(Path.Combine(dir, "common_mp.rpak")));
    var all = new Dictionary<ulong, string>();
    foreach (var nm in new[] { "common.rpak", "common_mp.rpak" }) { var pk0 = nm == "common_mp.rpak" ? cm : RPakFile.OpenPatched(new FileRA(Path.Combine(dir, "common(01).rpak")), l => new FileRA(Path.Combine(dir, "common" + (l == 0 ? "" : $"({l:D2})") + ".rpak"))); foreach (var a in pk0.Assets.Where(x => x.Type == "matl")) all[a.Guid] = nm; }
    int shown = 0;
    foreach (var a in cm.Assets.Where(x => x.Type == "mdl_"))
    {
        var b = cm.Body; int h = cm.Resolve(a.Head); int n = cm.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++;
        var nm = System.Text.Encoding.ASCII.GetString(b, n, e - n); if (!nm.StartsWith("mdl/vistas/") || shown++ > 3) continue;
        var m = ModelAsset.Read(cm, a); var table = m.FindMaterialTable(cm); var pm = m.FindMeshMaterials(cm, 8);
        { var st = typeof(ModelAsset).GetField("_studioAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); int sa = (int)st.GetValue(m), se = (int)typeof(ModelAsset).GetField("_studioEnd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m); var s = cm.Body.AsSpan(sa, se - sa).ToArray();
          for (int q = 0; q + 60 <= s.Length; q += 4) if (BitConverter.ToUInt16(s, q + 2) == 0 && BitConverter.ToUInt32(s, q + 4) == 0 && BitConverter.ToUInt16(s, q + 22) == 1 && BitConverter.ToUInt32(s, q + 24) == 0) { var sb = new System.Text.StringBuilder(); for (int r = 0; r < 9; r++) sb.Append($"[{BitConverter.ToUInt16(s, q + r * 20)},{BitConverter.ToUInt16(s, q + r * 20 + 2)},{BitConverter.ToUInt32(s, q + r * 20 + 4)}] "); Console.WriteLine($"  rec at {q}: {sb}"); } }
        Console.WriteLine($"{nm}: {table.Length} materials; per mesh {(pm == null ? "none" : string.Join(",", pm))}");
        foreach (var g in table) Console.WriteLine($"   {g:x} -> {(all.TryGetValue(g, out var w) ? "found in " + w : "NOT FOUND in common/common_mp")}");
    }
    return 0;
}
if (args[0] == "--bounds")
{
    var f = args[1]; var dir = Path.GetDirectoryName(f); var stem = Path.GetFileNameWithoutExtension(f);
    var patch = Path.Combine(dir, stem + "(01).rpak");
    var pk = File.Exists(patch) ? RPakFile.OpenPatched(new FileRA(patch), l => new FileRA(Path.Combine(dir, stem + (l == 0 ? "" : $"({l:D2})") + ".rpak"))) : RPakFile.Open(new FileRA(f));
    foreach (var a in pk.Assets.Where(x => x.Type == "mdl_"))
    {
        var b = pk.Body; int h = pk.Resolve(a.Head); int n = pk.Resolve(new RPakPtr(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 12))); int e = n; while (b[e] != 0 && e - n < 300) e++;
        var nm = System.Text.Encoding.ASCII.GetString(b, n, e - n); if (!nm.Contains(args[2], StringComparison.OrdinalIgnoreCase)) continue;
        var hdr = pk.GetHeader(a).ToArray(); var sb = new System.Text.StringBuilder(); for (int k = 0x28; k + 4 <= Math.Min(hdr.Length, 0x58); k += 4) sb.Append($"{k:x}:{BitConverter.ToSingle(hdr, k):G6} "); 
        var m = ModelAsset.Read(pk, a); var t = typeof(ModelAsset); var fl = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance; int sa = (int)t.GetField("_studioAt", fl).GetValue(m);
        var st = new System.Text.StringBuilder(); for (int k = 0x18; k < 0x70; k += 4) st.Append($"{k:x}:{BitConverter.ToSingle(pk.Body, sa + k):G6} ");
        Console.WriteLine($"{nm}\n  header floats: {sb}\n  studio floats: {st}");
    }
    return 0;
}
foreach (var path in args)
{
    var p = RPakFile.Parse(File.ReadAllBytes(path));
    Console.WriteLine($"{Path.GetFileName(path)}: {p.Assets.Length} assets, {p.Pages.Length} pages, {p.PointerSlots.Length} ptrs, {p.GuidSlots.Length} guid slots, starpaks [{string.Join(",", p.StarpakRefs)}]");
    foreach (var a in p.Assets.Take(10)) Console.WriteLine($"  {a.Type} v{a.Version} guid={a.Guid:x16} hdr={a.HeaderSize} head=({a.Head.Page},{a.Head.Offset}) starpak=0x{a.StarpakOffset:x}");
}
return 0;

class FileRA : Apex.Formats.IRandomAccess
{
    readonly FileStream fs; public FileRA(string path) { fs = File.OpenRead(path); }
    public long Length => fs.Length;
    public void Read(long offset, Span<byte> dst) { fs.Seek(offset, SeekOrigin.Begin); fs.ReadExactly(dst); }
}
