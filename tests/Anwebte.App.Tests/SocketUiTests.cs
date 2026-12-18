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
        // The socket adds messages from its own thread here (tests dispatch inline): a read that races an add is tried again.
        static bool Try(Func<bool> c) { try { return c(); } catch (InvalidOperationException) { return false; } }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!Try(c)) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(Describe?.Invoke()); await Task.Delay(20); }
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

public class SocketPaneLimitTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static async Task Until(Func<bool> c, int ms = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Posts run inline on pool threads here (the UI thread in the app): a check that meets a refresh in progress looks again.
        bool Check() { try { return c(); } catch (InvalidOperationException) { return false; } }
        while (!Check()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(20); }
    }

    (WorkspaceSession S, RequestTabViewModel Tab) Open(string url, string? script = null)
    {
        var root = _dir.File("ws" + Guid.NewGuid().ToString("N")[..6]);
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home" + Guid.NewGuid().ToString("N")[..6])), new FakeProtector(), a => a());
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = url };
        if (script is not null) spec.Scripts.Test = script;
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "Chat", spec);
        return (s, new RequestTabViewModel(s, r));
    }

    [Fact]
    public async Task WebSocketTab_Flood_IsBatchedAndCapped()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, tab) = Open(server.Url.Replace("http://", "ws://") + "/ws", "pm.test('n', () => {});");
        using var _s = s;
        using var _t = tab;
        var changes = 0;
        tab.Socket.Messages.CollectionChanged += (_, _) => changes++;
        await tab.Socket.ConnectAsync();
        tab.Socket.Composer = "flood:30000";
        await tab.Socket.SendAsync();
        await Until(() => tab.Socket.Messages.Any(m => m.Data == "m29999"), 60_000);
        await Task.Delay(300);
        Assert.True(tab.Socket.Messages.Count <= 10_000, $"{tab.Socket.Messages.Count} rows");
        Assert.True(changes < 1000, $"{changes} change notifications for 30000 messages");
        // 1000 on-message scripts, one after another: slow when other test assemblies load the machine.
        await Until(() => tab.Socket.Tests.Count >= SocketPaneViewModel.MaxTestRows, 60_000);
        await Task.Delay(500);
        Assert.True(tab.Socket.Tests.Count <= SocketPaneViewModel.MaxTestRows, $"{tab.Socket.Tests.Count} test rows");
        await tab.Socket.DisconnectAsync();
    }

    [Fact]
    public async Task WebSocketTab_SilentServer_DisconnectCancelsConnect()
    {
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var held = new List<System.Net.Sockets.TcpClient>();
        _ = Task.Run(async () => { try { while (true) { var cl = await silent.AcceptTcpClientAsync(); lock (held) held.Add(cl); } } catch (Exception) { } });
        var (s, tab) = Open($"ws://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}/x");
        using var _s = s;
        using var _t = tab;
        var connect = tab.Socket.ConnectAsync();
        await Until(() => tab.Socket.IsConnecting, 3000);
        await Task.Delay(200);
        await tab.Socket.DisconnectAsync();
        Assert.True(await Task.WhenAny(connect, Task.Delay(3000)) == connect, "Disconnect did not stop the connect");
        Assert.False(tab.Socket.IsConnected);
        Assert.False(tab.Socket.IsConnecting);

        // Closing the tab while connecting ends the connect too.
        var again = tab.Socket.ConnectAsync();
        await Until(() => tab.Socket.IsConnecting, 3000);
        tab.Socket.Dispose();
        Assert.True(await Task.WhenAny(again, Task.Delay(3000)) == again, "Dispose did not stop the connect");
        Assert.False(tab.Socket.IsConnected);
    }

    [Fact]
    public async Task WebSocketTab_Reconnect_ShowsOnlyTheNewConnection()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, tab) = Open(server.Url.Replace("http://", "ws://") + "/ws");
        using var _s = s;
        using var _t = tab;
        await tab.Socket.ConnectAsync();
        await Until(() => tab.Socket.Messages.Any(m => m.Data.Contains("welcome")));
        await tab.Socket.DisconnectAsync();
        await tab.Socket.ConnectAsync();
        await Until(() => tab.Socket.Messages.Any(m => m.Data.Contains("welcome")));
        await Task.Delay(300);
        Assert.True(tab.Socket.Messages.Count(m => m.Type == "open") == 1, string.Join(" | ", tab.Socket.Messages.Select(m => m.Direction + ":" + m.Type + ":" + m.Data)));
        Assert.DoesNotContain(tab.Socket.Messages, m => m.Type == "close");
        await tab.Socket.DisconnectAsync();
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
