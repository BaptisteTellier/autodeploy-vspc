using System.Text;

namespace AutodeployVspc.Seed.Iso;

/// <summary>
/// Writes a small single-directory ISO 9660 image with Joliet and Rock Ridge (RRIP 1.09),
/// the same layout as <c>xorriso -as mkisofs -volid cidata -joliet -rock &lt;dir&gt;</c>,
/// which autodeploy.ps1 uses. Everything is built in memory: no temporary file holds
/// the seed secrets.
/// </summary>
public static class CidataIsoWriter
{
    private const int Sector = 2048;
    private const int PaddingSectors = 150; // mkisofs/xorriso -pad default (300 KiB)

    private const string RripId = "RRIP_1991A";
    private const string RripDescription = "THE ROCK RIDGE INTERCHANGE PROTOCOL PROVIDES SUPPORT FOR POSIX FILE SYSTEM SEMANTICS";
    private const string RripSource = "PLEASE CONTACT DISC PUBLISHER FOR SPECIFICATION SOURCE.  SEE PUBLISHER IDENTIFIER IN PRIMARY VOLUME DESCRIPTOR FOR CONTACT INFORMATION.";

    public const string DataPreparer = "AUTODEPLOY-VSPC";

    private sealed record Entry(string Name, byte[] Data, string IsoName)
    {
        public int Lba { get; set; }
    }

    public static byte[] Write(IEnumerable<KeyValuePair<string, string>> files, DateTimeOffset when, string volumeId = "cidata")
        => Write(files.Select(f => new KeyValuePair<string, byte[]>(f.Key, new UTF8Encoding(false).GetBytes(f.Value))), when, volumeId);

    public static byte[] Write(IEnumerable<KeyValuePair<string, byte[]>> files, DateTimeOffset when, string volumeId = "cidata")
    {
        when = when.ToUniversalTime();
        var entries = new List<Entry>();
        var usedIsoNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, data) in files)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64 || name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
                throw new ArgumentException($"Invalid file name '{name}'.");
            entries.Add(new Entry(name, data, UniqueLevel1Name(name, usedIsoNames)));
        }
        if (entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() != entries.Count)
            throw new ArgumentException("Duplicate file names.");

        // Fixed layout: 16 system sectors, PVD, Joliet SVD, terminator, 4 path tables, RR continuation area.
        const int pvdLba = 16, svdLba = 17, termLba = 18;
        const int lPathLba = 19, mPathLba = 20, jlPathLba = 21, jmPathLba = 22, ceLba = 23;
        var rootLba = 24;

        var primaryOrder = entries.OrderBy(e => e.IsoName, StringComparer.Ordinal).ToList();
        var jolietOrder = entries.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

        // Directory sizes do not depend on LBAs, so compute them with placeholders first.
        var primarySize = BuildPrimaryDir(primaryOrder, rootLba, 0, ceLba, when).Length;
        var jolietRootLba = rootLba + primarySize / Sector;
        var jolietSize = BuildJolietDir(jolietOrder, jolietRootLba, 0, when).Length;

        var next = jolietRootLba + jolietSize / Sector;
        foreach (var e in entries)
        {
            e.Lba = next;
            next += Math.Max(1, (e.Data.Length + Sector - 1) / Sector);
        }
        var totalSectors = next + PaddingSectors;

        var primaryDir = BuildPrimaryDir(primaryOrder, rootLba, primarySize, ceLba, when);
        var jolietDir = BuildJolietDir(jolietOrder, jolietRootLba, jolietSize, when);

        var image = new byte[(long)totalSectors * Sector];
        WriteVolumeDescriptor(image, pvdLba, joliet: false, volumeId, totalSectors, lPathLba, mPathLba, rootLba, primarySize, when);
        WriteVolumeDescriptor(image, svdLba, joliet: true, volumeId, totalSectors, jlPathLba, jmPathLba, jolietRootLba, jolietSize, when);

        var term = termLba * Sector;
        image[term] = 255;
        Encoding.ASCII.GetBytes("CD001").CopyTo(image, term + 1);
        image[term + 6] = 1;

        WritePathTable(image, lPathLba, rootLba, littleEndian: true);
        WritePathTable(image, mPathLba, rootLba, littleEndian: false);
        WritePathTable(image, jlPathLba, jolietRootLba, littleEndian: true);
        WritePathTable(image, jmPathLba, jolietRootLba, littleEndian: false);

        var er = ErEntry();
        er.CopyTo(image, ceLba * Sector);

        primaryDir.CopyTo(image, rootLba * Sector);
        jolietDir.CopyTo(image, jolietRootLba * Sector);
        foreach (var e in entries) e.Data.CopyTo(image, (long)e.Lba * Sector);

        return image;
    }

    /// <summary>Length of the ER entry stored in the continuation area.</summary>
    private static int ErLength => 8 + RripId.Length + RripDescription.Length + RripSource.Length;

    private static byte[] ErEntry()
    {
        var b = new byte[ErLength];
        b[0] = (byte)'E'; b[1] = (byte)'R'; b[2] = (byte)ErLength; b[3] = 1;
        b[4] = (byte)RripId.Length; b[5] = (byte)RripDescription.Length; b[6] = (byte)RripSource.Length; b[7] = 1;
        Encoding.ASCII.GetBytes(RripId + RripDescription + RripSource).CopyTo(b, 8);
        return b;
    }

    // ---------------------------------------------------------------- directories

    private static byte[] BuildPrimaryDir(List<Entry> entries, int selfLba, int selfSize, int ceLba, DateTimeOffset when)
    {
        var records = new List<byte[]>
        {
            // "." carries SP (SUSP present), the RR attributes and the CE pointing at the ER entry.
            DirRecord(new byte[] { 0 }, selfLba, selfSize, isDir: true, when,
                Concat(Sp(), Px(isDir: true), Tf(when), Ce(ceLba, 0, ErLength))),
            DirRecord(new byte[] { 1 }, selfLba, selfSize, isDir: true, when, Concat(Px(isDir: true), Tf(when))),
        };
        foreach (var e in entries)
        {
            records.Add(DirRecord(Encoding.ASCII.GetBytes(e.IsoName), e.Lba, e.Data.Length, isDir: false, when,
                Concat(Px(isDir: false), Tf(when), Nm(e.Name))));
        }
        return Pack(records);
    }

    private static byte[] BuildJolietDir(List<Entry> entries, int selfLba, int selfSize, DateTimeOffset when)
    {
        var records = new List<byte[]>
        {
            DirRecord(new byte[] { 0 }, selfLba, selfSize, isDir: true, when, Array.Empty<byte>()),
            DirRecord(new byte[] { 1 }, selfLba, selfSize, isDir: true, when, Array.Empty<byte>()),
        };
        foreach (var e in entries)
        {
            records.Add(DirRecord(Encoding.BigEndianUnicode.GetBytes(e.Name), e.Lba, e.Data.Length, isDir: false, when, Array.Empty<byte>()));
        }
        return Pack(records);
    }

    /// <summary>Lays records out in sectors; a record never crosses a sector boundary.</summary>
    private static byte[] Pack(List<byte[]> records)
    {
        var sectors = 1;
        var offset = 0;
        foreach (var r in records)
        {
            if (offset + r.Length > Sector) { sectors++; offset = 0; }
            offset += r.Length;
        }
        var buffer = new byte[sectors * Sector];
        var sector = 0;
        offset = 0;
        foreach (var r in records)
        {
            if (offset + r.Length > Sector) { sector++; offset = 0; }
            r.CopyTo(buffer, sector * Sector + offset);
            offset += r.Length;
        }
        return buffer;
    }

    private static byte[] DirRecord(byte[] name, int lba, int size, bool isDir, DateTimeOffset when, byte[] systemUse)
    {
        var baseLen = 33 + name.Length + (name.Length % 2 == 0 ? 1 : 0);
        var len = baseLen + systemUse.Length;
        if (len % 2 == 1) len++;
        if (len > 255) throw new InvalidOperationException("Directory record too long.");
        var r = new byte[len];
        r[0] = (byte)len;
        r[1] = 0;
        BothEndian32(r, 2, (uint)lba);
        BothEndian32(r, 10, (uint)size);
        RecordDate(when).CopyTo(r, 18);
        r[25] = (byte)(isDir ? 0x02 : 0x00);
        BothEndian16(r, 28, 1);
        r[32] = (byte)name.Length;
        name.CopyTo(r, 33);
        systemUse.CopyTo(r, baseLen);
        return r;
    }

    // ---------------------------------------------------------------- SUSP / RRIP entries

    private static byte[] Sp() => new byte[] { (byte)'S', (byte)'P', 7, 1, 0xBE, 0xEF, 0 };

    private static byte[] Px(bool isDir)
    {
        var b = new byte[36];
        b[0] = (byte)'P'; b[1] = (byte)'X'; b[2] = 36; b[3] = 1;
        BothEndian32(b, 4, isDir ? 0x41EDu /* dir 0755 */ : 0x81A4u /* file 0644 */);
        BothEndian32(b, 12, isDir ? 2u : 1u); // links
        BothEndian32(b, 20, 0); // uid
        BothEndian32(b, 28, 0); // gid
        return b;
    }

    private static byte[] Tf(DateTimeOffset when)
    {
        var b = new byte[26];
        b[0] = (byte)'T'; b[1] = (byte)'F'; b[2] = 26; b[3] = 1;
        b[4] = 0x0E; // modify, access, attributes; 7-byte format
        var d = RecordDate(when);
        d.CopyTo(b, 5); d.CopyTo(b, 12); d.CopyTo(b, 19);
        return b;
    }

    private static byte[] Ce(int lba, int offset, int length)
    {
        var b = new byte[28];
        b[0] = (byte)'C'; b[1] = (byte)'E'; b[2] = 28; b[3] = 1;
        BothEndian32(b, 4, (uint)lba);
        BothEndian32(b, 12, (uint)offset);
        BothEndian32(b, 20, (uint)length);
        return b;
    }

    private static byte[] Nm(string name)
    {
        var n = Encoding.UTF8.GetBytes(name);
        var b = new byte[5 + n.Length];
        b[0] = (byte)'N'; b[1] = (byte)'M'; b[2] = (byte)b.Length; b[3] = 1; b[4] = 0;
        n.CopyTo(b, 5);
        return b;
    }

    // ---------------------------------------------------------------- descriptors and tables

    private static void WriteVolumeDescriptor(byte[] image, int lba, bool joliet, string volumeId, int totalSectors,
        int lPath, int mPath, int rootLba, int rootSize, DateTimeOffset when)
    {
        var o = lba * Sector;
        image[o] = (byte)(joliet ? 2 : 1);
        Encoding.ASCII.GetBytes("CD001").CopyTo(image, o + 1);
        image[o + 6] = 1;

        Text(image, o + 8, 32, "", joliet);          // system identifier
        Text(image, o + 40, 32, volumeId, joliet);   // volume identifier
        BothEndian32(image, o + 80, (uint)totalSectors);
        if (joliet) { image[o + 88] = 0x25; image[o + 89] = 0x2F; image[o + 90] = 0x45; } // UCS-2 level 3
        BothEndian16(image, o + 120, 1); // volume set size
        BothEndian16(image, o + 124, 1); // volume sequence number
        BothEndian16(image, o + 128, Sector);
        BothEndian32(image, o + 132, 10); // path table size (root only)
        BitConverter.TryWriteBytes(image.AsSpan(o + 140), (uint)lPath); // little-endian on x86/x64
        if (!BitConverter.IsLittleEndian) Array.Reverse(image, o + 140, 4);
        BigEndian32(image, o + 148, (uint)mPath);
        DirRecord(new byte[] { 0 }, rootLba, rootSize, isDir: true, when, Array.Empty<byte>()).AsSpan(0, 34).CopyTo(image.AsSpan(o + 156));
        Text(image, o + 190, 128, "", joliet);             // volume set
        Text(image, o + 318, 128, "", joliet);             // publisher
        Text(image, o + 446, 128, DataPreparer, joliet);   // data preparer
        Text(image, o + 574, 128, "", joliet);             // application
        Text(image, o + 702, 37, "", joliet);              // copyright file
        Text(image, o + 739, 37, "", joliet);              // abstract file
        Text(image, o + 776, 37, "", joliet);              // bibliographic file
        VolumeDate(when).CopyTo(image, o + 813);           // creation
        VolumeDate(when).CopyTo(image, o + 830);           // modification
        VolumeDate(null).CopyTo(image, o + 847);           // expiration
        VolumeDate(null).CopyTo(image, o + 864);           // effective
        image[o + 881] = 1;                                 // file structure version
    }

    private static void WritePathTable(byte[] image, int lba, int rootLba, bool littleEndian)
    {
        var o = lba * Sector;
        image[o] = 1;     // length of directory identifier
        image[o + 1] = 0; // extended attribute record length
        if (littleEndian)
        {
            image[o + 2] = (byte)rootLba; image[o + 3] = (byte)(rootLba >> 8); image[o + 4] = (byte)(rootLba >> 16); image[o + 5] = (byte)(rootLba >> 24);
            image[o + 6] = 1; image[o + 7] = 0;
        }
        else
        {
            BigEndian32(image, o + 2, (uint)rootLba);
            image[o + 6] = 0; image[o + 7] = 1;
        }
        image[o + 8] = 0; // root identifier
    }

    /// <summary>ASCII (a/d-characters as given) or UCS-2BE text field, space padded.</summary>
    private static void Text(byte[] image, int offset, int length, string value, bool joliet)
    {
        if (joliet)
        {
            var chars = length / 2;
            var s = value.Length > chars ? value[..chars] : value.PadRight(chars);
            Encoding.BigEndianUnicode.GetBytes(s).CopyTo(image, offset);
            if (length % 2 == 1) image[offset + length - 1] = 0x20;
        }
        else
        {
            var s = value.Length > length ? value[..length] : value.PadRight(length);
            Encoding.ASCII.GetBytes(s).CopyTo(image, offset);
        }
    }

    private static byte[] RecordDate(DateTimeOffset t) => new byte[]
    {
        (byte)(t.Year - 1900), (byte)t.Month, (byte)t.Day, (byte)t.Hour, (byte)t.Minute, (byte)t.Second, 0,
    };

    private static byte[] VolumeDate(DateTimeOffset? t)
    {
        var b = new byte[17];
        var s = t is { } v ? v.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + (v.Millisecond / 10).ToString("00") : "0000000000000000";
        Encoding.ASCII.GetBytes(s).CopyTo(b, 0);
        b[16] = 0;
        return b;
    }

    // ---------------------------------------------------------------- names

    /// <summary>ISO 9660 level 1 name (8.3, upper case, '_' for other characters, ";1"), as mkisofs maps it.</summary>
    internal static string Level1Name(string name)
    {
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var ext = dot > 0 ? name[(dot + 1)..] : "";
        static string Map(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (var ch in s.ToUpperInvariant())
            {
                if (sb.Length == max) break;
                sb.Append(ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' ? ch : '_');
            }
            return sb.ToString();
        }
        return $"{Map(stem, 8)}.{Map(ext, 3)};1";
    }

    private static string UniqueLevel1Name(string name, HashSet<string> used)
    {
        var candidate = Level1Name(name);
        var n = 0;
        while (!used.Add(candidate))
        {
            n++;
            var suffix = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var dot = candidate.IndexOf('.');
            var stem = candidate[..dot];
            stem = stem[..Math.Min(stem.Length, 8 - suffix.Length)] + suffix;
            candidate = stem + candidate[dot..];
        }
        return candidate;
    }

    // ---------------------------------------------------------------- integers

    private static void BothEndian16(byte[] b, int o, int v)
    {
        b[o] = (byte)v; b[o + 1] = (byte)(v >> 8);
        b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static void BothEndian32(byte[] b, int o, uint v)
    {
        b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        BigEndian32(b, o + 4, v);
    }

    private static void BigEndian32(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
