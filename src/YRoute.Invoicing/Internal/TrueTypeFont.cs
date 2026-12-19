using System.Buffers.Binary;

namespace YRoute.Invoicing.Internal;

/// <summary>As much of a TrueType font as embedding it into a PDF needs: glyph lookup, widths and a subset.</summary>
internal sealed class TrueTypeFont
{
    private static readonly string[] Embedded = ["cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep"];

    private readonly byte[] _data;
    private readonly Dictionary<string, (int Offset, int Length)> _tables = [];
    private readonly Dictionary<int, int> _glyphs = [];
    private readonly int _unitsPerEm;
    private readonly int _metricCount;
    private readonly bool _longOffsets;

    public TrueTypeFont(byte[] data)
    {
        _data = data;
        for (var i = 0; i < U16(4); i++)
        {
            var entry = 12 + 16 * i;
            _tables[System.Text.Encoding.ASCII.GetString(data, entry, 4)] = (I32(entry + 8), I32(entry + 12));
        }
        var (head, hhea) = (_tables["head"].Offset, _tables["hhea"].Offset);
        _unitsPerEm = U16(head + 18);
        _longOffsets = U16(head + 50) == 1;
        BoundingBox = [Scale(I16(head + 36)), Scale(I16(head + 38)), Scale(I16(head + 40)), Scale(I16(head + 42))];
        Ascent = Scale(I16(hhea + 4));
        Descent = Scale(I16(hhea + 6));
        _metricCount = U16(hhea + 34);
        GlyphCount = U16(_tables["maxp"].Offset + 4);
        ReadCharacterMap();
    }

    public int GlyphCount { get; }
    public int[] BoundingBox { get; }
    public int Ascent { get; }
    public int Descent { get; }

    /// <summary>The glyph of a character; 0 if the font has none.</summary>
    public int Glyph(int codePoint) => _glyphs.GetValueOrDefault(codePoint);

    /// <summary>Width in 1/1000 of the font size.</summary>
    public int Width(int glyph) => Scale(U16(_tables["hmtx"].Offset + 4 * Math.Min(glyph, _metricCount - 1)));

    /// <summary>
    /// The font with the outlines of the given glyphs only. Glyph numbers stay the same, so no mapping is needed; the
    /// empty entries nearly vanish when the PDF stream is compressed.
    /// </summary>
    public byte[] Subset(IEnumerable<int> glyphs)
    {
        var keep = new HashSet<int> { 0 };
        var open = new Stack<int>(glyphs);
        while (open.TryPop(out var glyph))
        {
            if (!keep.Add(glyph)) continue;
            foreach (var part in Components(glyph)) open.Push(part);
        }

        var outlines = new MemoryStream();
        var offsets = new byte[4 * (GlyphCount + 1)];
        for (var glyph = 0; glyph <= GlyphCount; glyph++)
        {
            BinaryPrimitives.WriteInt32BigEndian(offsets.AsSpan(4 * glyph), (int)outlines.Length);
            if (glyph == GlyphCount || !keep.Contains(glyph)) continue;
            var (start, length) = Outline(glyph);
            outlines.Write(_data, start, length);
            while (outlines.Length % 4 != 0) outlines.WriteByte(0);
        }

        var head = Table("head");
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1); // long offsets
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(8), 0);
        var tables = Embedded.Where(_tables.ContainsKey)
            .Select(t => (Tag: t, Data: t switch { "glyf" => outlines.ToArray(), "loca" => offsets, "head" => head, _ => Table(t) })).ToList();

        var result = new MemoryStream();
        void Write16(int v) { result.WriteByte((byte)(v >> 8)); result.WriteByte((byte)v); }
        void Write32(uint v) { Write16((int)(v >> 16)); Write16((int)(v & 0xFFFF)); }
        var power = (int)Math.Log2(tables.Count);
        Write32(0x00010000);
        Write16(tables.Count);
        Write16(16 << power);
        Write16(power);
        Write16(16 * tables.Count - (16 << power));
        var position = 12 + 16 * tables.Count;
        foreach (var (tag, data) in tables)
        {
            result.Write(System.Text.Encoding.ASCII.GetBytes(tag));
            Write32(Checksum(data));
            Write32((uint)position);
            Write32((uint)data.Length);
            position += (data.Length + 3) & ~3;
        }
        foreach (var (_, data) in tables)
        {
            result.Write(data);
            while (result.Length % 4 != 0) result.WriteByte(0);
        }
        var bytes = result.ToArray();
        var headAt = 12 + 16 * tables.Count + tables.TakeWhile(t => t.Tag != "head").Sum(t => (t.Data.Length + 3) & ~3);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(headAt + 8), 0xB1B0AFBA - Checksum(bytes));
        return bytes;
    }

    private void ReadCharacterMap()
    {
        var cmap = _tables["cmap"].Offset;
        var subtables = Enumerable.Range(0, U16(cmap + 2))
            .Select(i => cmap + I32(cmap + 4 + 8 * i + 4)).ToLookup(at => U16(at));
        if (subtables[12].FirstOrDefault() is var full and > 0)
        {
            for (var i = 0; i < I32(full + 12); i++)
            {
                var group = full + 16 + 12 * i;
                for (int c = I32(group), glyph = I32(group + 8); c <= I32(group + 4); c++, glyph++) _glyphs[c] = glyph;
            }
            return;
        }
        var at = subtables[4].First();
        var segments = U16(at + 6) / 2;
        for (var i = 0; i < segments; i++)
        {
            int end = U16(at + 14 + 2 * i), start = U16(at + 16 + 2 * (segments + i)), delta = U16(at + 16 + 2 * (2 * segments + i));
            var rangeAt = at + 16 + 2 * (3 * segments + i);
            var range = U16(rangeAt);
            for (var c = start; c <= end && c != 0xFFFF; c++)
            {
                var glyph = range == 0 ? c : U16(rangeAt + range + 2 * (c - start));
                if (glyph != 0) _glyphs[c] = (glyph + delta) & 0xFFFF;
            }
        }
    }

    private (int Start, int Length) Outline(int glyph)
    {
        var loca = _tables["loca"].Offset;
        int At(int i) => _longOffsets ? I32(loca + 4 * i) : 2 * U16(loca + 2 * i);
        return (_tables["glyf"].Offset + At(glyph), At(glyph + 1) - At(glyph));
    }

    /// <summary>Accented letters are often built from a letter and an accent glyph.</summary>
    private IEnumerable<int> Components(int glyph)
    {
        var (at, length) = Outline(glyph);
        if (length == 0 || I16(at) >= 0) yield break;
        at += 10;
        int flags;
        do
        {
            flags = U16(at);
            yield return U16(at + 2);
            at += 4 + ((flags & 0x1) != 0 ? 4 : 2) + ((flags & 0x8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
        } while ((flags & 0x20) != 0);
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i++) unchecked { sum += (uint)data[i] << (24 - 8 * (i % 4)); }
        return sum;
    }

    private byte[] Table(string tag) => _data.AsSpan(_tables[tag].Offset, _tables[tag].Length).ToArray();
    private int Scale(int units) => (int)Math.Round(units * 1000.0 / _unitsPerEm);
    private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at));
    private int I16(int at) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(at));
    private int I32(int at) => BinaryPrimitives.ReadInt32BigEndian(_data.AsSpan(at));
}
