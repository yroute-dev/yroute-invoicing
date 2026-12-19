using System.Globalization;
using System.Xml.Linq;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Edifact;

/// <summary>
/// EDIFACT as XML, the way EDI gateways export it: one element per segment (<c>S_BGM</c>), composite (<c>C_C002</c>)
/// and data element (<c>D_1001</c>), with segment groups (<c>G_Group_2</c>) around them. Repetitions get a suffix
/// (<c>D_4440_2</c>). Only the notation differs, so both notations share the reader and the writer of the message.
/// </summary>
internal static class EdifactXmlSyntax
{
    /// <summary>Elements of each segment in D.96A, in order; composites with their components in brackets.</summary>
    private static readonly Dictionary<string, (string Code, string[] Components)[]> Directory = new[]
    {
        "UNB S001(0001,0002) S002(0004,0007,0008) S003(0010,0007,0014) S004(0017,0019) 0020 S005(0022,0025) 0026 0029 0031 0032 0035",
        "UNH 0062 S009(0065,0052,0054,0051,0057) 0068",
        "BGM C002(1001,1131,3055,1000) 1004 1225 4343",
        "DTM C507(2005,2380,2379)",
        "FTX 4451 4453 C107(4441,1131,3055) C108(4440,4440,4440,4440,4440) 3453",
        "RFF C506(1153,1154,1156,4000)",
        "NAD 3035 C082(3039,1131,3055) C058(3124,3124,3124,3124,3124) C080(3036,3036,3036,3036,3036,3045) C059(3042,3042,3042) 3164 3229 3251 3207",
        "FII 3035 C078(3194,3192,3192,6345) C088(3433,1131,3055,3434,1131,3055,3432,3436) 3207",
        "CTA 3139 C056(3413,3412)",
        "COM C076(3148,3155)",
        "TAX 5283 C241(5153,1131,3055,5152) C533(5289,1131,3055) 5286 C243(5279,1131,3055,5278,5280,1131,3055) 5305 3446",
        "CUX C504(6347,6345,6343,6348) C504(6347,6345,6343,6348) 5402",
        "PAT 4279 C110(4277,1131,3055,4276,4276) C112(2475,2009,2151,2152)",
        "PCD C501(5245,5482,5249,1131,3055)",
        "TOD 4055 4215 C100(4053,1131,3055,4052,4052)",
        "ALC 5463 C552(1230,5189) 4471 1227 C214(7161,1131,3055,7160,7160)",
        "LIN 1082 1229 C212(7140,7143,1131,3055) C829(5495,1082) 1222 7083",
        "PIA 4347 C212(7140,7143,1131,3055) C212(7140,7143,1131,3055) C212(7140,7143,1131,3055)",
        "IMD 7077 7081 C273(7009,1131,3055,7008,7008,3453)",
        "QTY C186(6063,6060,6411)",
        "PRI C509(5125,5118,5375,5387,5284,6411) 5213",
        "MOA C516(5025,5004,6345,6343,4405)",
        "UNS 0081",
        "UNT 0074 0062",
        "UNZ 0036 0020",
    }.ToDictionary(line => line[..3], line => line[4..].Split(' ').Select(ParseElement).ToArray());

    private static (string, string[]) ParseElement(string text) =>
        text.IndexOf('(') is var open and > 0 ? (text[..open], text[(open + 1)..^1].Split(',')) : (text, []);

    public static IReadOnlyList<Segment> Parse(byte[] xml)
    {
        var segments = new List<Segment>();
        foreach (var element in XmlText.Parse(xml).DescendantsAndSelf())
        {
            var name = element.Name.LocalName;
            if (name == "Message" && !element.Elements().Any(e => e.Name.LocalName == "S_UNH"))
                segments.Add(new Segment("UNH", [[], [(string?)element.Attribute("type") ?? ""]]));
            if (!name.StartsWith("S_", StringComparison.Ordinal) || !Directory.TryGetValue(name[2..], out var layout)) continue;

            var elements = layout.Select(l => new string[Math.Max(1, l.Components.Length)]).ToArray();
            foreach (var e in elements) Array.Fill(e, "");
            foreach (var (child, position) in Place(element, layout.Select(l => l.Code).ToArray()))
            {
                if (layout[position].Components.Length == 0) elements[position][0] = child.Value;
                else foreach (var (leaf, index) in Place(child, layout[position].Components)) elements[position][index] = leaf.Value;
            }
            segments.Add(new Segment(name[2..], elements));
        }
        return segments;
    }

    /// <summary>Finds the position of each child: the n-th "D_4440" is the n-th 4440 of the layout.</summary>
    private static IEnumerable<(XElement, int)> Place(XElement parent, string[] codes)
    {
        var seen = new Dictionary<string, int>();
        foreach (var child in parent.Elements())
        {
            var parts = child.Name.LocalName.Split('_'); // D, 4440[, 2]
            if (parts.Length < 2) continue;
            var occurrence = parts.Length > 2 && int.TryParse(parts[2], CultureInfo.InvariantCulture, out var n)
                ? n : seen.GetValueOrDefault(parts[1]) + 1;
            seen[parts[1]] = occurrence;
            var position = Enumerable.Range(0, codes.Length).Where(i => codes[i] == parts[1]).Skip(occurrence - 1).DefaultIfEmpty(-1).First();
            if (position >= 0) yield return (child, position);
        }
    }

    public static byte[] Write(IReadOnlyList<Segment> segments)
    {
        var root = new XElement("Interchange");
        var message = root;
        var groups = new Groups(root);
        foreach (var segment in segments)
        {
            if (segment.Tag == "UNH")
            {
                message = new XElement("Message", new XAttribute("type", segment[1, 0] ?? "INVOIC"),
                    new XAttribute("release", segment[1, 2] ?? "96A"), new XAttribute("version", segment[1, 1] ?? "D"));
                root.Add(message);
                groups = new Groups(message);
            }
            (segment.Tag is "UNB" or "UNZ" ? root : groups.ParentOf(segment.Tag)).Add(ToXml(segment));
        }
        return XmlText.Write(root);
    }

    private static XElement ToXml(Segment segment)
    {
        var result = new XElement("S_" + segment.Tag);
        var layout = Directory[segment.Tag];
        var names = Names(layout.Select(l => l.Code).ToArray());
        for (var i = 0; i < layout.Length; i++)
        {
            if (layout[i].Components is not { Length: > 0 } components)
            {
                result.Put("D_" + names[i], segment.Raw(i, 0));
                continue;
            }
            var leaves = Names(components);
            result.Group("C_" + names[i], c =>
            {
                for (var j = 0; j < components.Length; j++) c.Put("D_" + leaves[j], segment.Raw(i, j));
            });
        }
        return result;
    }

    private static string[] Names(string[] codes) =>
        codes.Select((code, i) => codes.Take(i).Count(c => c == code) is var n and > 0 ? $"{code}_{n + 1}" : code).ToArray();

    /// <summary>Puts each segment into its segment group of INVOIC D.96A.</summary>
    private sealed class Groups
    {
        private enum Area { Header, Reference, Party, Terms, Allowance, Line, LineReference, LineTax, LineAllowance, Summary, SummaryTax }

        private readonly XElement _message;
        private Area _area = Area.Header;
        private XElement _outer;
        private XElement _inner;

        public Groups(XElement message) => _message = _outer = _inner = message;

        public XElement ParentOf(string tag)
        {
            var inLine = _area is Area.Line or Area.LineReference or Area.LineTax or Area.LineAllowance;
            switch (tag)
            {
                case "UNS" or "UNT": _area = Area.Summary; return _outer = _inner = _message;
                case "LIN": return Open(Area.Line, 25);
                case "NAD": return Open(Area.Party, 2);
                case "CUX": return Open(Area.Header, 7);
                case "PAT": return Open(Area.Terms, 8);
                case "TOD": return Open(Area.Header, 12);
                case "ALC": return inLine ? Nest(Area.LineAllowance, 38) : Open(Area.Allowance, 15);
                case "TAX": return inLine ? Nest(Area.LineTax, 33) : _area is Area.Summary or Area.SummaryTax ? Open(Area.SummaryTax, 50) : Open(Area.Header, 6);
                case "RFF": return inLine ? Nest(Area.LineReference, 29) : _area == Area.Party ? Nest(Area.Party, 3) : Open(Area.Reference, 1);
                case "CTA": return Nest(Area.Party, 5);
                case "COM" or "DTM": return _inner;
                case "PRI": return Nest(Area.Line, 28);
                case "PCD" when _area is Area.Allowance or Area.LineAllowance: return Sub(_area == Area.Allowance ? 18 : 40);
                case "PCD": return _inner;
                case "MOA":
                    return _area switch
                    {
                        Area.Allowance => Sub(19),
                        Area.LineAllowance => Sub(41),
                        Area.LineTax or Area.SummaryTax => _inner,
                        Area.Summary => Sub(48, _message),
                        _ => Sub(26, _outer),
                    };
                default: return _outer;
            }
        }

        /// <summary>A new group directly below the message.</summary>
        private XElement Open(Area area, int number)
        {
            _area = area;
            return _outer = _inner = Sub(number, _message);
        }

        /// <summary>A new group inside the current line or party.</summary>
        private XElement Nest(Area area, int number)
        {
            _area = area;
            return _inner = Sub(number, _outer);
        }

        private XElement Sub(int number, XElement? parent = null)
        {
            var group = new XElement("G_Group_" + number.ToString(CultureInfo.InvariantCulture));
            (parent ?? _inner).Add(group);
            return group;
        }
    }
}
