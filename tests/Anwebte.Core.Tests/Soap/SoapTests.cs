using System.Xml.Linq;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Soap;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Soap;

public class SoapTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Soap", "fixtures", name);

    [Fact]
    public void Soap_Envelope11And12()
    {
        var e11 = XDocument.Parse(Envelope.Wrap("<tns:Add xmlns:tns=\"http://tempuri.org/\"><tns:intA>1</tns:intA></tns:Add>", SoapVersion.Soap11));
        Assert.Equal("http://schemas.xmlsoap.org/soap/envelope/", e11.Root!.Name.NamespaceName);
        Assert.Equal("Add", e11.Root.Elements().Single(e => e.Name.LocalName == "Body").Elements().Single().Name.LocalName);
        var e12 = XDocument.Parse(Envelope.Wrap("<x/>", SoapVersion.Soap12));
        Assert.Equal("http://www.w3.org/2003/05/soap-envelope", e12.Root!.Name.NamespaceName);

        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        RequestSpec Soap(SoapVersion v)
        {
            var spec = new RequestSpec { Kind = RequestKinds.Soap, Method = "POST", Url = "https://x.example/svc" };
            spec.Soap.Version = v;
            spec.Soap.Action = "http://tempuri.org/Add";
            spec.Body.Mode = BodyMode.Raw;
            spec.Body.Language = RawLanguage.Xml;
            spec.Body.Raw = Envelope.Wrap("<x/>", v);
            return spec;
        }
        var p11 = RequestPreparer.Prepare(new RequestContext(Soap(SoapVersion.Soap11), new AuthSpec { Type = "none" }, "", new VariableScopes(), vault, _dir.Path)).Message;
        Assert.Equal("text/xml; charset=utf-8", p11.Content!.Headers.ContentType!.ToString());
        Assert.Equal("\"http://tempuri.org/Add\"", p11.Headers.GetValues("SOAPAction").Single());
        var p12 = RequestPreparer.Prepare(new RequestContext(Soap(SoapVersion.Soap12), new AuthSpec { Type = "none" }, "", new VariableScopes(), vault, _dir.Path)).Message;
        Assert.Equal("application/soap+xml; charset=utf-8; action=\"http://tempuri.org/Add\"", p12.Content!.Headers.ContentType!.ToString());
        Assert.False(p12.Headers.Contains("SOAPAction"));

        var spec = Soap(SoapVersion.Soap12);
        var written = RequestFileCodec.Write(spec, "s");
        var back = RequestFileCodec.Read(written.Text, name => written.Sidecars.GetValueOrDefault(name));
        Assert.Equal((SoapVersion.Soap12, "http://tempuri.org/Add"), (back.Soap.Version, back.Soap.Action));
    }

    [Fact]
    public void Wsdl_Import_Calculator()
    {
        var result = WsdlImporter.Read(File.ReadAllText(Fixture("calculator.wsdl")), null);
        var service = Assert.Single(result.Services);
        Assert.Equal("Calculator", service.Name);
        Assert.Equal(["CalculatorSoap", "CalculatorSoap12"], service.Ports.Select(p => p.Name));
        var add = service.Ports[0].Operations.Single(o => o.Name == "Add");
        Assert.Equal(("http://tempuri.org/Add", SoapVersion.Soap11, "http://www.example.com/calculator.asmx"), (add.Action, service.Ports[0].Version, service.Ports[0].Address));
        var body = XElement.Parse(add.SampleBody);
        Assert.Equal(XName.Get("Add", "http://tempuri.org/"), body.Name);
        Assert.Equal(["intA", "intB"], body.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("0", body.Elements().First().Value);
        Assert.Equal("http://tempuri.org/", body.Elements().First().Name.NamespaceName);
        var sub = XElement.Parse(service.Ports[1].Operations.Single(o => o.Name == "Subtract").SampleBody);
        Assert.Equal("?", sub.Element(XName.Get("note", "http://tempuri.org/"))!.Element(XName.Get("text", "http://tempuri.org/"))!.Value);
        Assert.Equal(SoapVersion.Soap12, service.Ports[1].Version);

        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, SecretVault.Load(_dir.File("v2.bin"), new FakeProtector()));
        var report = WsdlImporter.Import(result, store);
        Assert.Equal((1, 4), (report.Collections, report.Requests));
        var c = WorkspaceStore.Open(ws.Root).Collections.Single();
        Assert.Equal("Calculator", c.Name);
        var req = c.Children.OfType<FolderItem>().First().Children.OfType<RequestItem>().First();
        Assert.Equal((RequestKinds.Soap, "POST", "http://www.example.com/calculator.asmx"), (req.Spec.Kind, req.Spec.Method, req.Spec.Url));
        Assert.Contains("<soap:Body>", req.Spec.Body.Raw.Replace("soap11:", "soap:"));
    }

    [Fact]
    public void Wsdl_Import_Variants()
    {
        var path = Fixture("main.wsdl");
        var result = WsdlImporter.Read(File.ReadAllText(path), rel => File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, rel)));
        Assert.Equal(["Admin", "Shop"], result.Services.Select(s => s.Name).OrderBy(x => x));
        var shop = result.Services.Single(s => s.Name == "Shop");
        var op = Assert.Single(Assert.Single(shop.Ports).Operations);
        Assert.Equal("urn:shop#GetPrice", op.Action);
        var body = XElement.Parse(op.SampleBody);
        Assert.Equal(XName.Get("GetPrice", "urn:shop"), body.Name);
        Assert.Equal(["sku", "qty"], body.Elements().Select(e => e.Name.LocalName));
        Assert.Contains(result.Notes, n => n.Contains("ShopHttp") && n.Contains("not SOAP"));

        var broken = WsdlImporter.Read(File.ReadAllText(path), _ => throw new FileNotFoundException("parts/abstract.wsdl"));
        Assert.Contains(broken.Notes, n => n.Contains("abstract.wsdl"));
        Assert.Throws<FormatException>(() => WsdlImporter.Read("<notwsdl/>", null));
        Assert.Throws<FormatException>(() => WsdlImporter.Read("<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY x \"y\">]><definitions/>", null));
    }

    [Fact]
    public void Soap_Fault_ShownAsError()
    {
        const string f11 = """<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><s:Fault><faultcode>s:Client</faultcode><faultstring>Bad intA</faultstring></s:Fault></s:Body></s:Envelope>""";
        const string f12 = """<env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope"><env:Body><env:Fault><env:Code><env:Value>env:Sender</env:Value></env:Code><env:Reason><env:Text xml:lang="en">Missing intB</env:Text></env:Reason></env:Fault></env:Body></env:Envelope>""";
        Assert.Equal(("s:Client", "Bad intA"), SoapFault.TryRead(f11));
        Assert.Equal(("env:Sender", "Missing intB"), SoapFault.TryRead(f12));
        Assert.Null(SoapFault.TryRead("<a/>"));
        Assert.Null(SoapFault.TryRead("not xml"));
    }
}
