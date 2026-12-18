using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class SocketUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static Func<string>? Describe;

    static async Task Until(Func<bool> c, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(Describe?.Invoke()); await Task.Delay(20); }
    }

    [Fact]
    public async Task WebSocketTab_ConnectSendReceive()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = server.Url.Replace("http://", "ws://") + "/ws" };
        spec.Headers.Add(new KeyValueRow("X-Test", "{{who}}"));
        spec.Scripts.Test = "pm.test('got ' + pm.message.direction, () => pm.expect(pm.message.data).to.be.a('string'));";
        var c = s.Store.CreateCollection("C");
        c.Variables.Add(new VariableDef("who", "ada"));
        s.Store.SaveFolder(c);
        var r = s.Store.CreateRequest(c, "Chat", spec);
        using var tab = new RequestTabViewModel(s, r);
        Describe = () => tab.Socket.Status + " | " + string.Join(" | ", tab.Socket.Messages.Select(m => m.Direction + ":" + m.Type + ":" + m.Data)) + " | tests " + tab.Socket.Tests.Count;
        Assert.True(tab.IsStreaming);
        Assert.Equal("WebSocket", tab.KindChoice.Label);
        await tab.Socket.ConnectAsync();
        Assert.True(tab.Socket.IsConnected);
        try { await Until(() => tab.Socket.Messages.Any(m => m.Data.Contains("\"welcome\":\"ada\""))); }
        catch (TimeoutException) { Assert.Fail(tab.Socket.Status + " | " + string.Join(" | ", tab.Socket.Messages.Select(m => m.Type + ":" + m.Data))); }
        tab.Socket.Composer = "hello";
        await tab.Socket.SendAsync();
        await Until(() => tab.Socket.Messages.Count(m => m.Data == "hello") == 2);
        await Until(() => tab.Socket.Tests.Count >= 2);
        Assert.All(tab.Socket.Tests, t => Assert.True(t.Passed, t.Error));
        tab.Socket.SaveComposer("Greeting");
        Assert.Equal("Greeting", Assert.Single(tab.ToSpec().Socket.Messages).Name);
        Assert.True(tab.IsDirty);
        await tab.Socket.DisconnectAsync();
        Assert.False(tab.Socket.IsConnected);
        Assert.Contains(tab.Socket.Messages, m => m.Type == "close");
        Assert.True(tab.Save());
        Assert.Contains("(kind) websocket", File.ReadAllText(s.Store.FileOf(r)));
    }

    [Fact]
    public async Task WebSocketTab_ConnectFailure_ShowsError()
    {
        var root = _dir.File("ws2");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home2")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "Chat", new RequestSpec { Kind = RequestKinds.WebSocket, Url = "ws://127.0.0.1:1/x" });
        using var tab = new RequestTabViewModel(s, r);
        await tab.Socket.ConnectAsync();
        Assert.False(tab.Socket.IsConnected);
        Assert.Contains("127.0.0.1:1", tab.Socket.Status);
    }
}

public class SocketRenderTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task WebSocket_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = server.Url.Replace("http://", "ws://") + "/ws" };
        spec.Socket.Messages.Add(new SavedMessage("Join room", "{ \"join\": \"general\" }"));
        spec.Scripts.Test = "pm.test('message is JSON', () => pm.message.json());";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("Chat"), "Live chat", spec);
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        tab.SelectedSection = 7;
        await tab.Socket.ConnectAsync();
        tab.Socket.UseSaved(spec.Socket.Messages[0]);
        await tab.Socket.SendAsync();
        await Task.Delay(400);
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "websocket-olive-dark.png"));
        Assert.Contains(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.Button>(), b => b.IsEffectivelyVisible && (b.Content as string) == "Disconnect");
        await tab.Socket.DisconnectAsync();
        w.Close();
    }
}
