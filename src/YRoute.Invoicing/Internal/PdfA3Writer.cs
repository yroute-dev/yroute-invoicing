using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace YRoute.Invoicing.Internal;

/// <summary>
/// Writes a PDF/A-3b with text, lines and one embedded ZUGFeRD / Factur-X file. Small on purpose: it knows two embedded
/// fonts and one calibrated gray, which needs no ICC profile. Coordinates are in points from the top left corner.
/// </summary>
internal sealed class PdfA3Writer
{
    public const double Width = 595.28, Height = 841.89;

    private static readonly Lazy<TrueTypeFont> RegularFont = new(() => Load("NotoSans-Regular.ttf"));
    private static readonly Lazy<TrueTypeFont> BoldFont = new(() => Load("NotoSans-Bold.ttf"));

    private readonly List<StringBuilder> _pages = [];
    private readonly SortedDictionary<int, int>[] _used = [[], []]; // glyph -> character, per font

    public int PageCount => _pages.Count;

    public void AddPage() => _pages.Add(new StringBuilder("/CS0 cs 0 sc /CS0 CS 0 SC 0.5 w\n"));

    public static double Measure(string text, double size, bool bold = false) =>
        Glyphs(text, bold).Sum(g => Font(bold).Width(g.Glyph)) * size / 1000;

    // page counts from 0; by default it is the last one.
    public void Text(double x, double y, string text, double size, bool bold = false, bool right = false, int? page = null)
    {
        if (text.Length == 0) return;
        if (right) x -= Measure(text, size, bold);
        var hex = new StringBuilder();
        foreach (var (glyph, character) in Glyphs(text, bold))
        {
            _used[bold ? 1 : 0].TryAdd(glyph, character);
            hex.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
        }
        _pages[page ?? ^1].Append(Inv($"BT /F{(bold ? 2 : 1)} {size:0.##} Tf {x:0.##} {Height - y:0.##} Td <{hex}> Tj ET\n"));
    }

    public void Line(double x1, double x2, double y) =>
        _pages[^1].Append(Inv($"{x1:0.##} {Height - y:0.##} m {x2:0.##} {Height - y:0.##} l S\n"));

    public byte[] Build(string title, string author, byte[] xml, DateTimeOffset now)
    {
        // Fixed object numbers first, then five objects per font and two per page.
        const int catalog = 1, pages = 2, metadata = 3, fileSpec = 4, file = 5, fonts = 6;
        var firstPage = fonts + 10;
        var objects = new SortedDictionary<int, byte[]>();
        var pdfDate = $"D:{now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}{now.ToString("zzz", CultureInfo.InvariantCulture).Replace(':', '\'')}'";

        objects[catalog] = Ascii($"<< /Type /Catalog /Pages {pages} 0 R /Metadata {metadata} 0 R /AF [{fileSpec} 0 R] /PageMode /UseAttachments " +
            $"/Lang (de-DE) /ViewerPreferences << /DisplayDocTitle true >> /Names << /EmbeddedFiles << /Names [(factur-x.xml) {fileSpec} 0 R] >> >> >>");
        objects[pages] = Ascii($"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(' ', _pages.Select((_, i) => $"{firstPage + 2 * i} 0 R"))}] >>");
        objects[metadata] = Stream("/Type /Metadata /Subtype /XML", Encoding.UTF8.GetBytes(Xmp(title, author, now)), compress: false);
        objects[fileSpec] = Ascii("<< /Type /Filespec /F (factur-x.xml) /UF (factur-x.xml) /AFRelationship /Alternative " +
            $"/Desc (ZUGFeRD / Factur-X invoice) /EF << /F {file} 0 R /UF {file} 0 R >> >>");
        objects[file] = Stream($"/Type /EmbeddedFile /Subtype /text#2Fxml /Params << /Size {xml.Length} /ModDate ({pdfDate}) >>", xml);
        AddFont(objects, fonts, "NotoSans-Regular", bold: false);
        AddFont(objects, fonts + 5, "NotoSans-Bold", bold: true);
        for (var i = 0; i < _pages.Count; i++)
        {
            objects[firstPage + 2 * i] = Ascii(Inv($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 {Width} {Height}] /Contents {firstPage + 2 * i + 1} 0 R ") +
                $"/Resources << /Font << /F1 {fonts} 0 R /F2 {fonts + 5} 0 R >> " +
                "/ColorSpace << /CS0 [/CalGray << /WhitePoint [0.9505 1 1.089] /Gamma 2.2 >>] >> >> >>");
            objects[firstPage + 2 * i + 1] = Stream("", Ascii(_pages[i].ToString()));
        }

        var result = new MemoryStream();
        result.Write([.. "%PDF-1.7\n%"u8, 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        var offsets = new List<long>();
        foreach (var (number, content) in objects)
        {
            offsets.Add(result.Length);
            result.Write([.. Ascii($"{number} 0 obj\n"), .. content, .. "\nendobj\n"u8]);
        }
        var id = Convert.ToHexString(SHA256.HashData(result.ToArray())[..16]);
        var xref = result.Length;
        result.Write(Ascii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n" + string.Concat(offsets.Select(o => $"{o:D10} 00000 n \n")) +
            $"trailer\n<< /Size {offsets.Count + 1} /Root {catalog} 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xref}\n%%EOF\n"));
        return result.ToArray();
    }

    private void AddFont(SortedDictionary<int, byte[]> objects, int at, string name, bool bold)
    {
        var (font, used) = (Font(bold), _used[bold ? 1 : 0]);
        name = (bold ? "YRINVB+" : "YRINVR+") + name;
        objects[at] = Ascii($"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{at + 1} 0 R] /ToUnicode {at + 4} 0 R >>");
        objects[at + 1] = Ascii($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor {at + 2} 0 R /CIDToGIDMap /Identity /DW 1000 /W [{string.Join(' ', used.Keys.Select(g => $"{g} [{font.Width(g)}]"))}] >>");
        objects[at + 2] = Ascii($"<< /Type /FontDescriptor /FontName /{name} /Flags 32 /FontBBox [{string.Join(' ', font.BoundingBox)}] /ItalicAngle 0 " +
            $"/Ascent {font.Ascent} /Descent {font.Descent} /CapHeight 714 /StemV {(bold ? 140 : 80)} /FontFile2 {at + 3} 0 R >>");
        var subset = font.Subset(used.Keys);
        objects[at + 3] = Stream($"/Length1 {subset.Length}", subset);
        var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var chunk in used.Chunk(100))
        {
            map.Append(Inv($"{chunk.Length} beginbfchar\n"));
            foreach (var (glyph, character) in chunk)
                map.Append(Inv($"<{glyph:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(character)))}>\n"));
            map.Append("endbfchar\n");
        }
        objects[at + 4] = Stream("", Ascii(map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend").ToString()));
    }

    private static string Xmp(string title, string author, DateTimeOffset now)
    {
        var date = now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        static string Property(string name, string text) =>
            $"""<rdf:li rdf:parseType="Resource"><pdfaProperty:name>{name}</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>{text}</pdfaProperty:description></rdf:li>""";
        return $"""
            <?xpacket begin="{'\uFEFF'}" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/"><pdfaid:part>3</pdfaid:part><pdfaid:conformance>B</pdfaid:conformance></rdf:Description>
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:format>application/pdf</dc:format><dc:title><rdf:Alt><rdf:li xml:lang="x-default">{SecurityElement.Escape(title)}</rdf:li></rdf:Alt></dc:title><dc:creator><rdf:Seq><rdf:li>{SecurityElement.Escape(author)}</rdf:li></rdf:Seq></dc:creator></rdf:Description>
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:pdf="http://ns.adobe.com/pdf/1.3/"><xmp:CreatorTool>YRoute.Invoicing</xmp:CreatorTool><xmp:CreateDate>{date}</xmp:CreateDate><xmp:ModifyDate>{date}</xmp:ModifyDate><pdf:Producer>YRoute.Invoicing</pdf:Producer></rdf:Description>
            <rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#"><fx:DocumentType>INVOICE</fx:DocumentType><fx:DocumentFileName>factur-x.xml</fx:DocumentFileName><fx:Version>1.0</fx:Version><fx:ConformanceLevel>EN 16931</fx:ConformanceLevel></rdf:Description>
            <rdf:Description rdf:about="" xmlns:pdfaExtension="http://www.aiim.org/pdfa/ns/extension/" xmlns:pdfaSchema="http://www.aiim.org/pdfa/ns/schema#" xmlns:pdfaProperty="http://www.aiim.org/pdfa/ns/property#"><pdfaExtension:schemas><rdf:Bag><rdf:li rdf:parseType="Resource"><pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema><pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI><pdfaSchema:prefix>fx</pdfaSchema:prefix><pdfaSchema:property><rdf:Seq>{Property("DocumentFileName", "name of the embedded XML invoice file")}{Property("DocumentType", "INVOICE")}{Property("Version", "version of the Factur-X XML schema")}{Property("ConformanceLevel", "conformance level of the embedded Factur-X data")}</rdf:Seq></pdfaSchema:property></rdf:li></rdf:Bag></pdfaExtension:schemas></rdf:Description>
            </rdf:RDF></x:xmpmeta>
            <?xpacket end="w"?>
            """;
    }

    /// <summary>PDF/A forbids the "missing glyph" box, so characters the font lacks become a question mark.</summary>
    private static IEnumerable<(int Glyph, int Character)> Glyphs(string text, bool bold)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var c = System.Text.Rune.IsControl(rune) ? ' ' : rune.Value;
            var glyph = Font(bold).Glyph(c);
            yield return glyph != 0 ? (glyph, c) : (Font(bold).Glyph('?'), '?');
        }
    }

    private static byte[] Stream(string entries, byte[] data, bool compress = true)
    {
        if (compress)
        {
            using var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
            data = packed.ToArray();
            entries += " /Filter /FlateDecode";
        }
        return [.. Ascii($"<< {entries} /Length {data.Length} >>\nstream\n"), .. data, .. "\nendstream"u8];
    }

    private static TrueTypeFont Font(bool bold) => (bold ? BoldFont : RegularFont).Value;

    private static TrueTypeFont Load(string name)
    {
        using var stream = typeof(PdfA3Writer).Assembly.GetManifestResourceStream(name)!;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return new TrueTypeFont(data);
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
