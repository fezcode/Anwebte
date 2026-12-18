using System.Xml;
using System.Xml.Linq;
using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Soap;

public sealed record WsdlOperation(string Name, string Action, string SampleBody, string Style);
public sealed record WsdlPort(string Name, string Address, SoapVersion Version, IReadOnlyList<WsdlOperation> Operations);
public sealed record WsdlService(string Name, IReadOnlyList<WsdlPort> Ports);
public sealed record WsdlResult(IReadOnlyList<WsdlService> Services, IReadOnlyList<string> Notes);

/// <summary>
/// Reads WSDL 1.1 (SOAP 1.1 and 1.2 bindings, document and rpc style, wsdl:import and xsd:import/include through the
/// loader) into services, ports and operations with a sample body built from the schema. What it cannot use is noted.
/// </summary>
public static class WsdlImporter
{
    static readonly XNamespace Wsdl = "http://schemas.xmlsoap.org/wsdl/";
    static readonly XNamespace Soap11 = "http://schemas.xmlsoap.org/wsdl/soap/";
    static readonly XNamespace Soap12 = "http://schemas.xmlsoap.org/wsdl/soap12/";
    static readonly XNamespace Xsd = "http://www.w3.org/2001/XMLSchema";

    static XDocument Load(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException e) { throw new FormatException("This is not readable XML: " + e.Message, e); }
    }

    sealed class Model
    {
        public readonly Dictionary<XName, XElement> Messages = new(), PortTypes = new(), Bindings = new(), Elements = new(), Types = new();
        public readonly List<XElement> Services = new();
        public readonly Dictionary<XElement, (string Tns, bool Qualified)> SchemaOf = new();
        public readonly List<string> Notes = new();
        public readonly HashSet<string> Seen = new(StringComparer.OrdinalIgnoreCase);
    }

    public static WsdlResult Read(string text, Func<string, string>? load)
    {
        var doc = Load(text);
        if (doc.Root?.Name != Wsdl + "definitions") throw new FormatException("This XML is not a WSDL 1.1 document (no wsdl:definitions).");
        var m = new Model();
        Collect(doc.Root, m, load);

        var services = new List<WsdlService>();
        foreach (var svc in m.Services)
        {
            var ports = new List<WsdlPort>();
            foreach (var port in svc.Elements(Wsdl + "port"))
            {
                var portName = (string?)port.Attribute("name") ?? "port";
                var bindingName = Resolve(port, (string?)port.Attribute("binding"));
                if (bindingName is null || !m.Bindings.TryGetValue(bindingName, out var binding)) { m.Notes.Add($"Port {portName}: its binding was not found."); continue; }
                var version = binding.Element(Soap12 + "binding") is not null ? SoapVersion.Soap12 : binding.Element(Soap11 + "binding") is not null ? SoapVersion.Soap11 : (SoapVersion?)null;
                if (version is not { } v) { m.Notes.Add($"Port {portName} uses a binding that is not SOAP (for example HTTP GET/POST); it was skipped."); continue; }
                XNamespace sns = v == SoapVersion.Soap12 ? Soap12 : Soap11;
                var address = (string?)port.Element(sns + "address")?.Attribute("location") ?? "";
                var bindingStyle = (string?)binding.Element(sns + "binding")?.Attribute("style") ?? "document";
                var portTypeName = Resolve(binding, (string?)binding.Attribute("type"));
                m.PortTypes.TryGetValue(portTypeName ?? Wsdl + "none", out var portType);
                var ops = new List<WsdlOperation>();
                foreach (var bop in binding.Elements(Wsdl + "operation"))
                {
                    var opName = (string?)bop.Attribute("name") ?? "operation";
                    var soapOp = bop.Element(sns + "operation");
                    var action = (string?)soapOp?.Attribute("soapAction") ?? "";
                    var style = (string?)soapOp?.Attribute("style") ?? bindingStyle;
                    var pop = portType?.Elements(Wsdl + "operation").FirstOrDefault(o => (string?)o.Attribute("name") == opName);
                    var inputMsg = pop?.Element(Wsdl + "input") is { } input ? Resolve(input, (string?)input.Attribute("message")) : null;
                    XElement? message = inputMsg is not null && m.Messages.TryGetValue(inputMsg, out var mm) ? mm : null;
                    string sample;
                    try { sample = Sample(m, message, style, opName, bop, sns, doc.Root); }
                    catch (Exception e) when (e is XmlException or ArgumentException) { m.Notes.Add($"{opName}: no sample body ({e.Message})."); sample = $"<{XmlConvert.EncodeLocalName(opName)}/>"; }
                    ops.Add(new WsdlOperation(opName, action, sample, style));
                }
                ports.Add(new WsdlPort(portName, address, v, ops));
            }
            if (ports.Count > 0) services.Add(new WsdlService((string?)svc.Attribute("name") ?? "Service", ports));
        }
        return new WsdlResult(services, m.Notes);
    }

    static XName? Resolve(XElement context, string? qname)
    {
        if (string.IsNullOrEmpty(qname)) return null;
        var colon = qname.IndexOf(':');
        var prefix = colon < 0 ? "" : qname[..colon];
        var local = colon < 0 ? qname : qname[(colon + 1)..];
        var ns = colon < 0 ? context.GetDefaultNamespace() : context.GetNamespaceOfPrefix(prefix);
        return (ns ?? XNamespace.None) + local;
    }

    static void Collect(XElement definitions, Model m, Func<string, string>? load)
    {
        var tns = (string?)definitions.Attribute("targetNamespace") ?? "";
        XName Name(XElement e) => XName.Get((string?)e.Attribute("name") ?? "", tns);
        foreach (var e in definitions.Elements(Wsdl + "message")) m.Messages[Name(e)] = e;
        foreach (var e in definitions.Elements(Wsdl + "portType")) m.PortTypes[Name(e)] = e;
        foreach (var e in definitions.Elements(Wsdl + "binding")) m.Bindings[Name(e)] = e;
        m.Services.AddRange(definitions.Elements(Wsdl + "service"));
        foreach (var schema in definitions.Element(Wsdl + "types")?.Elements(Xsd + "schema") ?? []) CollectSchema(schema, m, load);
        foreach (var imp in definitions.Elements(Wsdl + "import"))
        {
            var location = (string?)imp.Attribute("location");
            if (string.IsNullOrEmpty(location) || !m.Seen.Add(location)) continue;
            if (Fetch(location, m, load) is { } text)
            {
                try
                {
                    var d = Load(text).Root;
                    if (d?.Name == Wsdl + "definitions") Collect(d, m, load);
                    else if (d?.Name == Xsd + "schema") CollectSchema(d, m, load);
                }
                catch (FormatException e) { m.Notes.Add($"{location}: {e.Message}"); }
            }
        }
    }

    static void CollectSchema(XElement schema, Model m, Func<string, string>? load)
    {
        var tns = (string?)schema.Attribute("targetNamespace") ?? "";
        var qualified = (string?)schema.Attribute("elementFormDefault") == "qualified";
        foreach (var e in schema.Elements(Xsd + "element")) { m.Elements[XName.Get((string?)e.Attribute("name") ?? "", tns)] = e; m.SchemaOf[e] = (tns, qualified); }
        foreach (var t in schema.Elements(Xsd + "complexType")) { m.Types[XName.Get((string?)t.Attribute("name") ?? "", tns)] = t; m.SchemaOf[t] = (tns, qualified); }
        foreach (var inc in schema.Elements().Where(e => e.Name == Xsd + "import" || e.Name == Xsd + "include"))
        {
            var location = (string?)inc.Attribute("schemaLocation");
            if (string.IsNullOrEmpty(location) || !m.Seen.Add(location)) continue;
            if (Fetch(location, m, load) is { } text)
            {
                try { if (Load(text).Root is { } s && s.Name == Xsd + "schema") CollectSchema(s, m, load); }
                catch (FormatException e) { m.Notes.Add($"{location}: {e.Message}"); }
            }
        }
    }

    static string? Fetch(string location, Model m, Func<string, string>? load)
    {
        if (load is null) { m.Notes.Add($"{location} was not read (imports need the WSDL's own folder)."); return null; }
        try { return load(location); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            m.Notes.Add($"{location} could not be read: {e.Message}");
            return null;
        }
    }

    static string Sample(Model m, XElement? message, string style, string opName, XElement bindingOp, XNamespace sns, XElement root)
    {
        var parts = message?.Elements(Wsdl + "part").ToList() ?? [];
        if (style == "rpc")
        {
            var ns = (string?)bindingOp.Element(Wsdl + "input")?.Element(sns + "body")?.Attribute("namespace") ?? (string?)root.Attribute("targetNamespace") ?? "";
            var wrapper = new XElement(XName.Get(opName, ns));
            foreach (var p in parts) wrapper.Add(new XElement((string?)p.Attribute("name") ?? "part", Placeholder(Resolve(p, (string?)p.Attribute("type")))));
            return wrapper.ToString();
        }
        var part = parts.FirstOrDefault();
        var elementName = part is null ? null : Resolve(part, (string?)part.Attribute("element"));
        if (elementName is null || !m.Elements.TryGetValue(elementName, out var element)) return new XElement(XName.Get(opName, elementName?.NamespaceName ?? "")).ToString();
        return Build(m, element, elementName, 0).ToString();
    }

    static XElement Build(Model m, XElement decl, XName name, int depth)
    {
        var e = new XElement(name);
        if (depth > 6) return e;
        var complex = decl.Element(Xsd + "complexType");
        var typeName = Resolve(decl, (string?)decl.Attribute("type"));
        if (complex is null && typeName is not null && m.Types.TryGetValue(typeName, out var named)) complex = named;
        if (complex is null) { e.Value = Placeholder(typeName); return e; }
        var (tns, qualified) = m.SchemaOf.TryGetValue(complex, out var info) ? info : m.SchemaOf.GetValueOrDefault(decl);
        foreach (var child in complex.Descendants(Xsd + "element").Where(c => c.Ancestors(Xsd + "complexType").First() == complex))
        {
            if ((string?)child.Attribute("ref") is { } r && Resolve(child, r) is { } refName && m.Elements.TryGetValue(refName, out var refEl))
            {
                e.Add(Build(m, refEl, refName, depth + 1));
                continue;
            }
            var childName = XName.Get((string?)child.Attribute("name") ?? "item", qualified ? tns : "");
            e.Add(Build(m, child, childName, depth + 1));
        }
        return e;
    }

    static string Placeholder(XName? type) => type?.LocalName switch
    {
        "int" or "integer" or "long" or "short" or "byte" or "decimal" or "double" or "float" or "unsignedInt" or "unsignedLong" or "nonNegativeInteger" => "0",
        "boolean" => "false",
        "dateTime" => "2026-01-01T00:00:00Z",
        "date" => "2026-01-01",
        _ => "?",
    };

    /// <summary>One collection per service, one folder per port, one SOAP request per operation (envelope ready to edit).</summary>
    public static ImportReport Import(WsdlResult result, WorkspaceStore store)
    {
        var report = new ImportReport();
        foreach (var service in result.Services)
        {
            var collection = store.CreateCollection(service.Name);
            report.Collections++;
            foreach (var port in service.Ports)
            {
                var folder = store.CreateFolder(collection, port.Name + (port.Version == SoapVersion.Soap12 ? " (SOAP 1.2)" : ""));
                report.Folders++;
                foreach (var op in port.Operations)
                {
                    var spec = new RequestSpec { Name = op.Name, Kind = RequestKinds.Soap, Method = "POST", Url = port.Address };
                    spec.Soap.Version = port.Version;
                    spec.Soap.Action = op.Action;
                    spec.Body.Mode = BodyMode.Raw;
                    spec.Body.Language = RawLanguage.Xml;
                    spec.Body.Raw = Envelope.Wrap(op.SampleBody, port.Version);
                    store.CreateRequest(folder, op.Name, spec);
                    report.Requests++;
                }
            }
        }
        report.Warnings.AddRange(result.Notes);
        return report;
    }
}
