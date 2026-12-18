using Anwebte.Core.Soap;

namespace Anwebte.Core.Tests;

public sealed class WsdlLocationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-wsdl-loc", Guid.NewGuid().ToString("N"));
    public WsdlLocationTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "wsdl", "types"));
        File.WriteAllText(Path.Combine(_dir, "wsdl", "types", "a.xsd"), "<a/>");
        File.WriteAllText(Path.Combine(_dir, "outside.xsd"), "<secret/>");
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Wsdl_FileImport_ReadsOnlyBesideTheFile()
    {
        var load = WsdlLocations.FileLoader(Path.Combine(_dir, "wsdl"));
        Assert.Equal("<a/>", load("types/a.xsd"));
        Assert.Throws<NotSupportedException>(() => load("../outside.xsd"));
        Assert.Throws<NotSupportedException>(() => load(Path.Combine(_dir, "outside.xsd")));
        Assert.Throws<NotSupportedException>(() => load(@"\\attacker.example\share\x.xsd"));
        Assert.Throws<NotSupportedException>(() => load("//attacker.example/share/x.xsd"));
        Assert.Throws<NotSupportedException>(() => load("file:///" + Path.Combine(_dir, "wsdl", "types", "a.xsd").Replace('\\', '/')));
        Assert.Throws<NotSupportedException>(() => load("http://attacker.example/x.xsd"));
        Assert.Throws<NotSupportedException>(() => load("types/a.txt"));
    }

    [Fact]
    public void Wsdl_UrlImport_FollowsOnlyTheSameServer()
    {
        var start = new Uri("https://a.example/svc/service?wsdl");
        Assert.Equal(new Uri("https://a.example/svc/types.xsd"), WsdlLocations.Resolve(start, "types.xsd"));
        Assert.Equal(new Uri("https://a.example/other/t.xsd"), WsdlLocations.Resolve(start, "https://a.example/other/t.xsd"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "http://10.0.0.5/admin.xsd"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "http://169.254.169.254/latest"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "http://a.example/t.xsd"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "https://a.example:8443/t.xsd"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "//b.example/t.xsd"));
        Assert.Throws<NotSupportedException>(() => WsdlLocations.Resolve(start, "file:///c:/x.xsd"));
    }
}
