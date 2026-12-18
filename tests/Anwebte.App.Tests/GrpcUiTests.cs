using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Protocols.Tests;

namespace Anwebte.App.Tests;

public class GrpcUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static async Task Until(Func<bool> c, Func<string>? describe = null, int ms = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(describe?.Invoke()); await Task.Delay(20); }
    }

    (WorkspaceSession S, RequestItem R) Open(string url)
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Shop");
        c.Variables.Add(new VariableDef("itemId", "9"));
        s.Store.SaveFolder(c);
        return (s, s.Store.CreateRequest(c, "Catalog", new RequestSpec { Kind = RequestKinds.Grpc, Url = url }));
    }

    [Fact]
    public async Task GrpcTab_PickMethod_SendUnary()
    {
        await using var server = await GrpcServer.StartAsync();
        var (s, r) = Open(server.Url);
        using var _s = s;
        using var tab = new RequestTabViewModel(s, r);
        Assert.True(tab.IsGrpc);
        Assert.Equal("gRPC", tab.TabTag);
        await tab.LoadGrpcMethodsAsync();
        Assert.Contains(tab.GrpcMethods, m => m.Display == "shop.Catalog/GetItem" && m.Kind == "unary");
        Assert.Contains(tab.GrpcMethods, m => m.Display == "shop.Catalog/Chat" && m.IsStreaming);
        tab.SelectedGrpcMethod = tab.GrpcMethods.First(m => m.Name == "GetItem");
        Assert.False(tab.IsStreaming);
        tab.FillGrpcTemplate();
        Assert.Contains("\"id\"", tab.Body.Raw);
        tab.Body.Raw = "{ \"id\": {{itemId}} }";
        tab.Headers.Load([new KeyValueRow("x-user", "ada")]);
        tab.TestScript = "pm.test('name', () => pm.expect(pm.response.json().name).to.equal('item 9 for ada')); pm.test('code', () => pm.expect(pm.response.code).to.equal(0));";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal("OK 0", tab.Response!.StatusText);
        Assert.Equal("ok", tab.Response.StatusClass);
        Assert.Equal(2, tab.Response.Tests.Count);
        Assert.All(tab.Response.Tests, t => Assert.True(t.Passed, t.Error));
        Assert.Contains("item 9 for ada", tab.Response.RawText);

        tab.SelectedGrpcMethod = tab.GrpcMethods.First(m => m.Name == "Fail");
        tab.Body.Raw = "{ \"code\": 5, \"message\": \"gone\" }";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal("NOT_FOUND 5", tab.Response!.StatusText);
        Assert.Equal("client_error", tab.Response.StatusClass);
        Assert.Contains("gone", tab.Response.RawText);

        // A body that does not fit the method's input is an error naming the field; nothing is sent.
        tab.Body.Raw = "{ \"code\": \"five\" }";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal("Error", tab.Response!.StatusText);
        Assert.Contains("code", tab.Response.ErrorText);

        Assert.True(tab.Save());
        var file = File.ReadAllText(s.Store.FileOf(r));
        Assert.Contains("(kind) grpc", file);
        Assert.Contains("shop.Catalog", file);
        Assert.Contains("Fail", file);
        Assert.Contains("grpcurl", tab.GrpcurlCommand());
    }

    [Fact]
    public async Task GrpcTab_Streaming_UsesMessagesPane()
    {
        await using var server = await GrpcServer.StartAsync();
        var (s, r) = Open(server.Url);
        using var _s = s;
        using var tab = new RequestTabViewModel(s, r);
        await tab.LoadGrpcMethodsAsync();
        tab.SelectedGrpcMethod = tab.GrpcMethods.First(m => m.Name == "ListItems");
        Assert.True(tab.IsStreaming);
        tab.Body.Raw = "{ \"count\": 2 }";
        await tab.Socket.ConnectAsync();
        string Describe() => tab.Socket.Status + " | " + string.Join(" | ", tab.Socket.Messages.Select(m => m.Direction + ":" + m.Type + ":" + m.Data));
        await Until(() => tab.Socket.Messages.Count(m => m.Direction == "in") == 2 && tab.Socket.Status.Contains("OK"), Describe);

        tab.SelectedGrpcMethod = tab.GrpcMethods.First(m => m.Name == "Chat");
        tab.Body.Raw = "";
        await tab.Socket.ConnectAsync();
        Assert.True(tab.Socket.IsConnected, Describe());
        tab.Socket.Composer = "{ \"text\": \"yo\" }";
        await tab.Socket.SendAsync();
        await Until(() => tab.Socket.Messages.Any(m => m.Direction == "in" && m.Data.Contains("echo: yo")), Describe);
        await tab.Socket.DisconnectAsync();
        await Until(() => !tab.Socket.IsConnected, Describe);
    }

    [Fact]
    public async Task GrpcTab_NoReflection_ShowsNote()
    {
        var (s, r) = Open("http://127.0.0.1:1");
        using var _s = s;
        using var tab = new RequestTabViewModel(s, r);
        await tab.LoadGrpcMethodsAsync();
        Assert.Empty(tab.GrpcMethods);
        Assert.Contains("127.0.0.1:1", tab.GrpcStatus);
    }
}

public class ProtoImportUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ImportFiles_Proto_GuessesImportFolder()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var protos = Path.Combine(AppContext.BaseDirectory, "Protos");
        var copy = Path.Combine(root, "protos");
        foreach (var f in Directory.GetFiles(protos, "*.proto", SearchOption.AllDirectories))
        {
            var t = Path.Combine(copy, Path.GetRelativePath(protos, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t);
        }
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        // catalog.proto imports "shop/shapes.proto": the import folder is protos, two levels above the file.
        await vm.ImportFilesAsync([Path.Combine(copy, "shop", "catalog.proto")]);
        Assert.True(vm.ErrorText is null or "", vm.ErrorText);
        // Read back from disk: the session reloads its workspace object when the file watcher notices the import.
        var onDisk = WorkspaceStore.Open(root);
        var c = onDisk.Collections.SingleOrDefault(x => x.Name == "shop.Catalog");
        Assert.True(c is not null, vm.InfoText + " | " + string.Join(", ", onDisk.Collections.Select(x => x.Name)));
        var get = c.Children.OfType<RequestItem>().Single(r => r.Name == "GetItem");
        Assert.Equal(["protos"], get.Spec.Grpc.ImportDirs);
        Assert.Contains("6 requests", vm.InfoText);
    }
}

public class GrpcRenderTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task GrpcTab_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await GrpcServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("Shop"), "Get item", new RequestSpec { Kind = RequestKinds.Grpc, Url = server.Url });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        await tab.LoadGrpcMethodsAsync();
        tab.SelectedGrpcMethod = tab.GrpcMethods.First(m => m.Name == "GetItem");
        tab.Body.Raw = "{ \"id\": 7 }";
        await tab.SendCommand.ExecuteAsync(null);
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "grpc-olive-dark.png"));
        var texts = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("OK 0", texts);
        w.Close();
    }
}
