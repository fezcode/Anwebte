using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class VisualizerUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Visualizer_InOutcome()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Url = server.Url + "/echo?x=1" };
        spec.Scripts.Test = "pm.visualizer.set('<p>{{method}} {{query}}</p>', pm.response.json());";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "Echo", spec);
        using var tab = new RequestTabViewModel(s, r);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal("<p>GET ?x&#x3D;1</p>", tab.Response!.Visualization);
        Assert.True(tab.Response.CanVisualize);
    }
}
