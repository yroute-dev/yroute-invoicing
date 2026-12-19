using System.Text;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Edifact;

/// <summary>One segment: elements, each with its components. Values are unescaped.</summary>
internal sealed record Segment(string Tag, IReadOnlyList<IReadOnlyList<string>> Elements)
{
    public string? this[int element, int component = 0] => Text.Clean(Raw(element, component));

    /// <summary>The value with its spaces: long texts are cut in the middle of a word or right before a space.</summary>
    public string Raw(int element, int component) =>
        element < Elements.Count && component < Elements[element].Count ? Elements[element][component] : "";
}

/// <summary>The classic text syntax of EDIFACT (ISO 9735).</summary>
internal static class EdifactSyntax
{
    public static IReadOnlyList<Segment> Parse(ReadOnlySpan<byte> bytes)
    {
        var text = Decode(bytes).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        var (component, element, release, terminator) = (':', '+', '?', '\'');
        var i = 0;
        if (text.StartsWith("UNA", StringComparison.Ordinal) && text.Length > 9)
        {
            (component, element, release, terminator) = (text[3], text[4], text[6], text[8]);
            i = 9;
        }

        // Everything is split in one pass, so that a released character is never taken for a separator later on.
        var segments = new List<Segment>();
        var elements = new List<IReadOnlyList<string>>();
        var components = new List<string>();
        var value = new StringBuilder();

        void EndComponent() { components.Add(value.ToString()); value.Clear(); }
        void EndElement() { EndComponent(); elements.Add(components); components = []; }
        void EndSegment()
        {
            EndElement();
            var tag = elements[0][0].Trim();
            if (tag.Length > 0) segments.Add(new Segment(tag, elements.Skip(1).ToList()));
            elements = [];
        }

        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (c == release && release != ' ' && i + 1 < text.Length) value.Append(text[++i]);
            else if (c == terminator) EndSegment();
            else if (c == element) EndElement();
            else if (c == component) EndComponent();
            else if (c is not ('\r' or '\n')) value.Append(c);
        }
        EndSegment();
        return segments;
    }

    public static byte[] Write(IReadOnlyList<Segment> segments)
    {
        var latin1 = segments.All(s => s.Elements.All(e => e.All(v => v.All(ch => ch < 0x80 || ch is >= '\u00A0' and <= '\u00FF'))));
        var text = new StringBuilder("UNA:+.? '\r\n");
        foreach (var segment in segments)
        {
            text.Append(segment.Tag);
            // UNOC is ISO 8859-1 and understood everywhere; only text outside of it needs UNOY (UTF-8, syntax version 4).
            var elements = segment.Tag == "UNB" && !latin1 ? [["UNOY", "4"], .. segment.Elements.Skip(1)] : segment.Elements;
            foreach (var element in Trimmed(elements, e => e.All(string.IsNullOrEmpty)))
                text.Append('+').AppendJoin(':', Trimmed(element, string.IsNullOrEmpty).Select(Escape));
            text.Append("'\r\n");
        }
        return (latin1 ? Encoding.Latin1 : new UTF8Encoding(false)).GetBytes(text.ToString());
    }

    private static IEnumerable<T> Trimmed<T>(IReadOnlyList<T> items, Func<T, bool> isEmpty)
    {
        var count = items.Count;
        while (count > 0 && isEmpty(items[count - 1])) count--;
        return items.Take(count);
    }

    private static string Escape(string value) =>
        value.Replace("?", "??").Replace("+", "?+").Replace(":", "?:").Replace("'", "?'").ReplaceLineEndings(" ");

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        // Many senders declare UNOC but send UTF-8. Latin-1 text is practically never valid UTF-8 by accident.
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { }

        var head = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, 64)]);
        var codePage = new[] { ("UNOD", 28592), ("UNOE", 28595), ("UNOF", 28597) }.FirstOrDefault(x => head.Contains(x.Item1)).Item2;
        return (codePage == 0 ? Encoding.Latin1 : CodePagesEncodingProvider.Instance.GetEncoding(codePage)!).GetString(bytes);
    }
}
