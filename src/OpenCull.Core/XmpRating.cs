using System.Globalization;
using System.Text;
using System.Xml;

namespace OpenCull.Core;

/// <summary>Rating serialization; unrelated XMP properties retain their XML meaning.</summary>
public static class XmpRating
{
    public const string Namespace = "http://ns.adobe.com/xap/1.0/";
    private const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    public static int Read(byte[] original)
    {
        var (_, _, property) = Parse(original);
        return int.TryParse(property?.InnerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            && value is >= 1 and <= 5 ? value : 0;
    }

    public static byte[] Update(byte[]? original, int rating)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rating);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rating, 5);
        // Zero means preserve, as explicitly chosen by the user. It must not create a sidecar.
        if (rating == 0) { return original?.ToArray() ?? []; }
        var (document, description, existing) = Parse(original);
        var value = rating.ToString(CultureInfo.InvariantCulture);
        if (existing != null) { existing.InnerText = value; }
        else
        {
            var property = document.CreateElement("xmp", "Rating", Namespace);
            property.InnerText = value;
            description.AppendChild(property);
        }
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = document.FirstChild is not XmlDeclaration, CloseOutput = false }))
        { document.Save(writer); }
        return output.ToArray();
    }

    private static (XmlDocument Document, XmlElement Description, XmlNode? Rating) Parse(byte[]? original)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        if (original is { Length: > 0 })
        {
            using var stream = new MemoryStream(original, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 });
            document.Load(reader);
        }
        else if (original is not null) { throw new InvalidDataException(UiText.Get("XMP vide : fichier conservé.")); }
        else { document.LoadXml("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='" + Rdf + "'><rdf:Description rdf:about=''/></rdf:RDF></x:xmpmeta>"); }
        var graphs = document.GetElementsByTagName("RDF", Rdf).Cast<XmlElement>().ToArray();
        if (graphs.Length != 1) { throw new InvalidDataException(UiText.Get("Structure XMP ambiguë ou non prise en charge.")); }
        var descriptions = graphs[0].ChildNodes.OfType<XmlElement>()
            .Where(element => element.NamespaceURI == Rdf && element.LocalName == "Description" && element.GetAttribute("about", Rdf) == "").ToArray();
        if (descriptions.Length == 0) { throw new InvalidDataException(UiText.Get("Sujet XMP non pris en charge.")); }
        var properties = descriptions.SelectMany(description => description.Attributes.Cast<XmlAttribute>()
            .Where(attribute => attribute.NamespaceURI == Namespace && attribute.LocalName == "Rating").Cast<XmlNode>()
            .Concat(description.ChildNodes.OfType<XmlElement>().Where(element => element.NamespaceURI == Namespace && element.LocalName == "Rating"))).ToArray();
        if (properties.Length > 1) { throw new InvalidDataException(UiText.Get("Notes XMP multiples : fichier conservé.")); }
        var existing = properties.SingleOrDefault();
        if (existing?.ChildNodes.OfType<XmlElement>().Any() == true)
        { throw new InvalidDataException(UiText.Get("Note XMP structurée non prise en charge.")); }
        return (document, descriptions[0], existing);
    }
}
