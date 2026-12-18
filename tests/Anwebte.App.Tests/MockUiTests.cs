using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class MockUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static int FreePort() { using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); return ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }

    [Fact]
    public async Task MocksPage_AddStartServeStop()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var home = _dir.File("home");
        var port = FreePort();
        using (var s = WorkspaceSession.Open(root, new AppPaths(home), new FakeProtector(), a => a()))
        {
            var c = s.Store.CreateCollection("Pets");
            var r = s.Store.CreateRequest(c, "List", new RequestSpec { Url = "{{baseUrl}}/pets" });
            s.Store.SaveExample(r, new ExampleSpec { Name = "two", Status = 200, Body = "[1,2]", Language = "json" });
            var vm = new MocksPageViewModel(s);
            vm.NewName = "Pets mock";
            vm.NewCollection = vm.Collections.Single(x => x.Name == "Pets");
            vm.NewPort = port.ToString();
            vm.Add();
            var row = Assert.Single(vm.Mocks);
            await row.StartAsync();
            Assert.True(row.IsRunning, row.Status);
            using var http = new HttpClient();
            Assert.Equal("[1,2]", await http.GetStringAsync(row.Url + "/pets"));
            await Task.Delay(100);
            Assert.Contains(row.Calls, call => call.Path == "/pets" && call.Status == 200);
            // Leaving the page does not stop the server; a second page shows it running.
            Assert.True(new MocksPageViewModel(s).Mocks.Single().IsRunning);
            await row.StopAsync();
            Assert.False(row.IsRunning);

            // A taken port is a message, not a crash.
            using var holder = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            holder.Start();
            await row.StartAsync();
            Assert.False(row.IsRunning);
            Assert.Contains(port.ToString(), row.Status);
        }
        // The definition is machine-local state and comes back with the workspace.
        using var again = WorkspaceSession.Open(root, new AppPaths(home), new FakeProtector(), a => a());
        Assert.Equal(("Pets mock", port), (again.State.Mocks.Single().Name, again.State.Mocks.Single().Port));
    }
}
