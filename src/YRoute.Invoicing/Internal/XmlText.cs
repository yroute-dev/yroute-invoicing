using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace YRoute.Invoicing.Internal;

internal static class XmlText
{
    public static XElement Parse(byte[] xml)
    {
        // Invoices come from strangers: no DTD, no external entities.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(xml), settings);
        return XDocument.Load(reader).Root!;
    }

    public static byte[] Write(XElement root)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
            new XDocument(root).Save(writer);
        return stream.ToArray();
    }

    /// <summary>Adds an element with text, or nothing if there is no text.</summary>
    public static void Put(this XElement parent, XName name, string? text, XName? attribute = null, string? attributeValue = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var element = new XElement(name, Allowed(text));
        if (attribute is not null && !string.IsNullOrWhiteSpace(attributeValue)) element.SetAttributeValue(attribute, attributeValue);
        parent.Add(element);
    }

    /// <summary>Adds a container, unless <paramref name="fill"/> leaves it empty.</summary>
    public static void Group(this XElement parent, XName name, Action<XElement> fill)
    {
        var element = new XElement(name);
        fill(element);
        if (element.HasElements) parent.Add(element);
    }

    /// <summary>Drops characters XML 1.0 cannot carry; they turn up in text taken from PDFs.</summary>
    private static string Allowed(string text) =>
        text.All(XmlConvert.IsXmlChar)
            ? text
            : string.Concat(text.EnumerateRunes().Where(r => !r.IsBmp || XmlConvert.IsXmlChar((char)r.Value)));
}
