using Avalonia.VisualTree;
using Anwebte.App.Controls;
using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.App.Views;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anwebte.App.Tests;

public class ShellLayoutTests : IDisposable
{
    static readonly Color Rule = Color.Parse("#343A2D");
    static readonly Color Signal = Color.Parse("#F2C230");
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    public static string ArtifactDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts"));

    static void Theme(AppearanceMode mode) => new ThemeManager { Mode = mode }.Apply(Application.Current!);

    MainWindow Shell(AppearanceMode mode = AppearanceMode.Dark)
    {
        Theme(mode);
        var root = _dir.File("ws");
        if (!WorkspaceStore.IsWorkspace(root)) WorkspaceStore.Create(root, "Demo APIs");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var window = new MainWindow { DataContext = new MainWindowViewModel(session, new ThemeManager { Mode = mode }), Width = 1180, Height = 720 };
        window.Show();
        return window;
    }

    static Pixel Capture(Window w)
    {
        Dispatcher();
        return new Pixel(w.CaptureRenderedFrame()!);
    }

    static void Dispatcher() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    [AvaloniaFact]
    public void TitleBar_Is40px_SidebarIs208px_StatusBarIs26px()
    {
        var w = Shell();
        var px = Capture(w);
        Assert.Contains(39, px.RowsMatching(600, Rule));
        Assert.Contains(694, px.RowsMatching(600, Rule));
        Assert.Contains(207, px.ColumnsMatching(300, Rule));
        Assert.DoesNotContain(206, px.ColumnsMatching(300, Rule));
        w.Close();
    }

    [AvaloniaFact]
    public void TitleBar_HasWordmarkAndSignalButton()
    {
        var w = Shell();
        var px = Capture(w);
        // The "+ New" signal button starts 16 px right of the sidebar, 28 px tall, centered in the 40 px title bar.
        var signalCols = px.ColumnsMatching(20, Signal).Where(x => x > 208).ToList();
        Assert.NotEmpty(signalCols);
        Assert.InRange(signalCols.Min(), 222, 226);
        var signalRows = px.RowsMatching(signalCols.Min() + 4, Signal).ToList();
        Assert.InRange(signalRows.Count, 26, 28);
        w.Close();
    }

    static (Window w, Pixel px) Host(Control content, int width = 400, int height = 200)
    {
        Theme(AppearanceMode.Dark);
        var w = new Window { Width = width, Height = height, Content = content, Background = new SolidColorBrush(Color.Parse("#23271F")) };
        w.Show();
        Dispatcher();
        var frame = w.CaptureRenderedFrame()!;
        Directory.CreateDirectory(ArtifactDir);
        frame.Save(Path.Combine(ArtifactDir, $"host-{content.GetType().Name}-{string.Join("-", content.Classes)}.png"));
        return (w, new Pixel(frame));
    }

    [AvaloniaFact]
    public void SelectedNavRow_HasSignalMarker3x14()
    {
        var list = new ListBox { Classes = { "nav" }, ItemsSource = new[] { "All", "Downloading", "Failed" }, SelectedIndex = 1, Width = 192, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var (w, px) = Host(list);
        var markerCols = Enumerable.Range(0, 60).Where(x => px.RowsMatching(x, Signal).Any()).ToList();
        Assert.Equal(3, markerCols.Count);
        var markerRows = px.RowsMatching(markerCols[1], Signal, tolerance: 16).ToList();
        Assert.Equal(14, markerRows.Count);
        // Second 30 px row (with 1 px margins) is centered on y = 8 + 32 + 16.
        Assert.InRange((markerRows.Min() + markerRows.Max()) / 2.0, 54, 58);
        w.Close();
    }

    [AvaloniaFact]
    public void ListRow_Is36pxWithRule()
    {
        var list = new ListBox { Classes = { "rows" }, ItemsSource = new[] { "", "", "" }, SelectedIndex = 0, VerticalAlignment = VerticalAlignment.Top };
        var (w, px) = Host(list);
        var rules = px.RowsMatching(200, Rule).ToList();
        Assert.Equal([35, 71, 107], rules.Take(3));
        Assert.Equal(35, px.RowsMatching(1, Signal).Count());
        Assert.Equal([0, 1, 2], px.ColumnsMatching(10, Signal));
        w.Close();
    }

    [AvaloniaFact]
    public void MethodTag_Is40x18_Centered()
    {
        var tag = new MethodTag { Method = "GET", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10) };
        var (w, _) = Host(tag);
        Assert.Equal(new Size(40, 18), tag.Bounds.Size);
        Assert.Equal("GET", tag.Label);
        Assert.Equal("DEL", new MethodTag { Method = "DELETE" }.Label);
        Assert.Equal("OPT", new MethodTag { Method = "OPTIONS" }.Label);
        w.Close();
    }

    [AvaloniaFact]
    public void Snapshot_WritesPngForReview()
    {
        foreach (var mode in new[] { AppearanceMode.Dark, AppearanceMode.Light })
        {
            var w = Shell(mode);
            Dispatcher();
            var frame = w.CaptureRenderedFrame()!;
            var path = Path.Combine(ArtifactDir, $"shell-olive-{mode.ToString().ToLowerInvariant()}.png");
            Directory.CreateDirectory(ArtifactDir);
            frame.Save(path);
            Assert.True(File.Exists(path));
            w.Close();
        }
    }
}

public class SidebarRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public void Sidebar_RendersTreeWithTags_AndSnapshot()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "Demo APIs");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var c = session.Store.CreateCollection("Users API");
        session.Store.CreateRequest(c, "List users");
        session.Store.CreateRequest(c, "Create user", new Anwebte.Core.Model.RequestSpec { Method = "POST" });
        session.Store.CreateRequest(c, "Delete user", new Anwebte.Core.Model.RequestSpec { Method = "DELETE" });
        session.ActiveEnvironment = session.Store.CreateEnvironment("Local");
        session.Store.CreateEnvironment("Staging");
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.Collections[0].IsExpanded = true;
        vm.SidebarVm.Selected = vm.SidebarVm.Collections[0].Children[0];
        var w = new MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        Directory.CreateDirectory(ShellLayoutTests.ArtifactDir);
        frame.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "sidebar-olive-dark.png"));
        var tags = w.GetVisualDescendants().OfType<MethodTag>().Where(t => t.IsVisible).Select(t => t.Label).ToList();
        Assert.Equal(["GET", "POST", "DEL"], tags);
        w.Close();
    }
}

public class EditorRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public void Editor_RendersRequest_AndSnapshot()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "Demo APIs");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var env = session.Store.CreateEnvironment("Local");
        env.Variables.Add(new Anwebte.Core.Model.VariableDef("base", "https://api.example.com"));
        session.Store.SaveEnvironment(env);
        session.ActiveEnvironment = env;
        var c = session.Store.CreateCollection("Users API");
        var spec = new Anwebte.Core.Model.RequestSpec { Url = "{{base}}/users/:id?include=profile" };
        spec.Params.Add(new Anwebte.Core.Model.KeyValueRow("include", "profile", true, "Expand nested objects"));
        spec.PathVariables.Add(new Anwebte.Core.Model.KeyValueRow("id", "42"));
        spec.Headers.Add(new Anwebte.Core.Model.KeyValueRow("Accept", "application/json"));
        var r = session.Store.CreateRequest(c, "Get user", spec);
        session.Store.CreateRequest(c, "Create user", new Anwebte.Core.Model.RequestSpec { Method = "POST" });
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.Collections[0].IsExpanded = true;
        vm.Open(r);
        var w = new MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "editor-olive-dark.png"));
        var px = new Pixel(frame);
        var signal = Color.Parse("#F2C230");
        var underline = Enumerable.Range(140, 30).Where(y => Enumerable.Range(222, 50).Any(x => Pixel.Near(px.At(x, y), signal, 10))).ToList();
        Assert.Equal(2, underline.Count);
        var url = w.GetVisualDescendants().OfType<CodeEditor>().First(e => e.SingleLine);
        Assert.Equal("{{base}}/users/:id?include=profile", url.Text);
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "Expand nested objects");
        w.Close();
    }
}

public class ResponseRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public async Task Response_Renders_AndSnapshot()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "Demo APIs");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var c = session.Store.CreateCollection("Users API");
        var spec = new Anwebte.Core.Model.RequestSpec { Url = "https://api.example.com/users/42?include=profile" };
        var r = session.Store.CreateRequest(c, "Get user", spec);
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.Collections[0].IsExpanded = true;
        var tab = vm.Open(r);
        var body = Anwebte.Core.Http.ResponseBody.FromText("{\"id\":42,\"name\":\"Ada Byron\",\"email\":\"ada@example.com\",\"active\":true,\"profile\":{\"role\":\"admin\",\"since\":\"2024-03-11\"}}", "application/json; charset=utf-8");
        var result = new Anwebte.Core.Http.ResponseResult
        {
            Status = 200, Reason = "OK", Body = body, HttpVersion = new Version(2, 0), Method = "GET", ResolvedUrl = spec.Url,
            Headers = [new("Content-Type", "application/json; charset=utf-8")],
            Timings = new Anwebte.Core.Http.Timings(TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(7), TimeSpan.FromMilliseconds(12),
                TimeSpan.FromMilliseconds(58), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(84)),
        };
        tab.Response = new ResponseViewModel(result);
        await tab.Response.LoadAsync();
        var w = new MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "response-olive-dark.png"));
        var editor = w.GetVisualDescendants().OfType<CodeEditor>().Single(e => e.IsReadOnly && e.IsVisible);
        Assert.StartsWith("{\n  \"id\": 42,", editor.Text);
        w.Close();
    }
}

public class SettingsAndEnvRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    (MainWindow w, MainWindowViewModel vm) Window()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "Demo APIs");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var env = session.Store.CreateEnvironment("Local");
        env.Variables.Add(new Anwebte.Core.Model.VariableDef("base", "https://api.example.com"));
        env.Variables.Add(new Anwebte.Core.Model.VariableDef("token", "s3cret", Secret: true));
        session.Store.SaveEnvironment(env);
        session.ActiveEnvironment = env;
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        var w = new MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        return (w, vm);
    }

    [AvaloniaFact]
    public void SettingsOverlay_Renders()
    {
        var (w, _) = Window();
        w.OpenSettings();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "settings-olive-dark.png"));
        Assert.True(w.FindControl<SettingsOverlay>("SettingsLayer")!.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void EnvironmentPage_Renders_SecretMasked()
    {
        var (w, vm) = Window();
        vm.OpenEnvironment(vm.Session.Workspace.Environments[0]);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "environment-olive-dark.png"));
        var secretBox = w.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "s3cret");
        Assert.Equal('•', secretBox.PasswordChar);
        w.Close();
    }
}
