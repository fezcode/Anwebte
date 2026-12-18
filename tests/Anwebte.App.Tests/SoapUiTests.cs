using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class SoapUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    const string Wsdl = """
        <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
          <wsdl:import namespace="urn:t" location="types/abstract.wsdl"/>
          <wsdl:binding name="B" type="tns:P"><soap:binding style="rpc"/><wsdl:operation name="Ping"><soap:operation soapAction="urn:t#Ping"/></wsdl:operation></wsdl:binding>
          <wsdl:service name="Pinger"><wsdl:port name="PingerSoap" binding="tns:B"><soap:address location="ADDRESS"/></wsdl:port></wsdl:service>
        </wsdl:definitions>
        """;
    const string Abstract = """
        <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:tns="urn:t" targetNamespace="urn:t">
          <wsdl:message name="PingIn"><wsdl:part name="text" type="xsd:string"/></wsdl:message>
          <wsdl:portType name="P"><wsdl:operation name="Ping"><wsdl:input message="tns:PingIn"/></wsdl:operation></wsdl:portType>
        </wsdl:definitions>
        """;

    [Fact]
    public async Task Soap_ImportWsdl_SendShowsFault()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var vm = new MainWindowViewModel(s, new ThemeManager());
        Directory.CreateDirectory(_dir.File("wsdl/types"));
        File.WriteAllText(_dir.File("wsdl/pinger.wsdl"), Wsdl.Replace("ADDRESS", server.Url + "/soap"));
        File.WriteAllText(_dir.File("wsdl/types/abstract.wsdl"), Abstract);
        await vm.ImportFilesAsync([_dir.File("wsdl/pinger.wsdl")]);
        Assert.Contains("1 request", vm.InfoText);
        var r = s.Workspace.Collections.Single().Children.OfType<FolderItem>().Single().Children.OfType<RequestItem>().Single();
        var tab = vm.Open(r);
        Assert.Equal("SOAP", tab.KindChoice.Label);
        Assert.Equal("urn:t#Ping", tab.SoapAction);
        Assert.False(tab.SoapVersion12);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal(500, tab.Response!.Result.Status);
        Assert.Equal("SOAP Fault s:Client: action was \"urn:t#Ping\"", tab.Response.SoapFaultText);
    }

    [Fact]
    public void Soap_SwitchingKind_GivesAnEnvelope()
    {
        var root = _dir.File("ws2");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home2")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://x.example/svc" });
        using var tab = new RequestTabViewModel(s, r);
        tab.KindChoice = RequestTabViewModel.KindChoices.Single(k => k.Label == "SOAP");
        Assert.Equal("POST", tab.Method);
        Assert.Equal(BodyMode.Raw, tab.Body.Mode);
        Assert.Contains("http://schemas.xmlsoap.org/soap/envelope/", tab.Body.Raw);
        tab.SoapVersion12 = true;
        tab.SoapAction = "urn:x";
        var spec = tab.ToSpec();
        Assert.Equal((Core.Soap.SoapVersion.Soap12, "urn:x"), (spec.Soap.Version, spec.Soap.Action));
    }
}
