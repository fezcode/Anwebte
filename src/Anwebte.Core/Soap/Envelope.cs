using System.Xml;
using System.Xml.Linq;

namespace Anwebte.Core.Soap;

public enum SoapVersion { Soap11, Soap12 }

/// <summary>What a SOAP request keeps besides its envelope: the SOAP version and action.</summary>
public sealed class SoapSpec
{
    public SoapVersion Version { get; set; } = SoapVersion.Soap11;
    public string Action { get; set; } = "";
    public SoapSpec Clone() => new() { Version = Version, Action = Action };
}

public static class Envelope
{
    public const string Ns11 = "http://schemas.xmlsoap.org/soap/envelope/";
    public const string Ns12 = "http://www.w3.org/2003/05/soap-envelope";

    public static string NamespaceOf(SoapVersion v) => v == SoapVersion.Soap12 ? Ns12 : Ns11;

    /// <summary>The body XML inside an envelope of the given version, indented.</summary>
    public static string Wrap(string bodyXml, SoapVersion version)
    {
        XNamespace soap = NamespaceOf(version);
        var body = new XElement(soap + "Body");
        try { body.Add(XElement.Parse(bodyXml)); }
        catch (XmlException) { body.Add(new XText(bodyXml)); }
        var env = new XElement(soap + "Envelope", new XAttribute(XNamespace.Xmlns + "soap", soap.NamespaceName), new XElement(soap + "Header"), body);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + env;
    }

    public static string ContentType(SoapVersion version, string action) => version == SoapVersion.Soap12
        ? "application/soap+xml; charset=utf-8" + (action.Length > 0 ? $"; action=\"{action}\"" : "")
        : "text/xml; charset=utf-8";
}

/// <summary>Finds a SOAP Fault in a response body: (code, reason), or null when there is none.</summary>
public static class SoapFault
{
    public static (string Code, string Reason)? TryRead(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Load(XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })); }
        catch (XmlException) { return null; }
        var fault = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault" && e.Name.NamespaceName is Envelope.Ns11 or Envelope.Ns12);
        if (fault is null) return null;
        if (fault.Name.NamespaceName == Envelope.Ns12)
        {
            XNamespace s = Envelope.Ns12;
            return ((string?)fault.Element(s + "Code")?.Element(s + "Value") ?? "", (string?)fault.Element(s + "Reason")?.Elements(s + "Text").FirstOrDefault() ?? "");
        }
        return ((string?)fault.Element("faultcode") ?? "", (string?)fault.Element("faultstring") ?? "");
    }
}
