using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.App.Views;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

namespace Anwebte.App.Tests;

/// <summary>
/// Makes docs/images/screenshot-main.png from a staged demo workspace under C:\Users\Public\Documents
/// (no personal paths in the picture). Runs only with ANWEBTE_SCREENSHOT=1.
/// </summary>
public class ReadmeScreenshotTests
{
    [AvaloniaFact]
    public async Task Readme_Screenshot()
    {
        if (Environment.GetEnvironmentVariable("ANWEBTE_SCREENSHOT") != "1") return;
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = @"C:\Users\Public\Documents\Anwebte-demo";
        if (Directory.Exists(root)) Directory.Delete(root, true);
        using var home = new TempDir();
        try
        {
            WorkspaceStore.Create(root, "Demo APIs");
            var session = WorkspaceSession.Open(root, new AppPaths(home.Path), new FakeProtector());
            var env = session.Store.CreateEnvironment("local");
            env.Variables.Add(new VariableDef("base", "https://api.example.com"));
            session.Store.SaveEnvironment(env);
            session.ActiveEnvironment = env;
            session.Store.CreateEnvironment("staging");
            var billing = session.Store.CreateCollection("Billing API");
            session.Store.CreateRequest(billing, "List invoices");
            session.Store.CreateRequest(billing, "Charge card", new RequestSpec { Method = "POST" });
            var users = session.Store.CreateCollection("Users API");
            session.Store.CreateRequest(users, "List users", new RequestSpec { Url = "{{base}}/users" });
            var spec = new RequestSpec { Url = "{{base}}/users/:id?include=profile" };
            spec.Params.Add(new KeyValueRow("include", "profile", true, "Expand nested objects"));
            spec.PathVariables.Add(new KeyValueRow("id", "42"));
            spec.Headers.Add(new KeyValueRow("Accept", "application/json"));
            var get = session.Store.CreateRequest(users, "Get user", spec);
            session.Store.CreateRequest(users, "Create user", new RequestSpec { Method = "POST" });
            session.Store.CreateRequest(users, "Set roles", new RequestSpec { Method = "PUT" });
            session.Store.CreateRequest(users, "Delete user", new RequestSpec { Method = "DELETE" });
            var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
            vm.SidebarVm.Rebuild();
            vm.SidebarVm.Collections[1].IsExpanded = true;
            var tab = vm.Open(get);
            vm.Open(users.Children.OfType<RequestItem>().First(r => r.Name == "Create user"));
            vm.ActiveTab = tab;
            var result = new ResponseResult
            {
                Status = 200, Reason = "OK", HttpVersion = new Version(2, 0), Method = "GET", ResolvedUrl = "https://api.example.com/users/42?include=profile",
                Body = ResponseBody.FromText("{\"id\":42,\"name\":\"Ada Byron\",\"email\":\"ada@example.com\",\"active\":true,\"profile\":{\"role\":\"admin\",\"since\":\"2024-03-11\"}}", "application/json"),
                Headers = [new("Content-Type", "application/json")],
                Timings = new Timings(TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(7), TimeSpan.FromMilliseconds(12),
                    TimeSpan.FromMilliseconds(58), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(84)),
            };
            tab.Response = new ResponseViewModel(result);
            await tab.Response.LoadAsync();
            var w = new MainWindow { DataContext = vm, Width = 1180, Height = 740 };
            w.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var path = Path.GetFullPath(Path.Combine(ShellLayoutTests.ArtifactDir, "..", "docs", "images", "screenshot-main.png"));
            w.CaptureRenderedFrame()!.Save(path);
            w.Close();
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Makes docs/images/screenshot-flows.png: a flow after a run. Runs only with ANWEBTE_SCREENSHOT=1.</summary>
    [AvaloniaFact]
    public async Task Readme_FlowsScreenshot()
    {
        if (Environment.GetEnvironmentVariable("ANWEBTE_SCREENSHOT") != "1") return;
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
        var root = @"C:\Users\Public\Documents\Anwebte-demo-flows";
        if (Directory.Exists(root)) Directory.Delete(root, true);
        using var home = new TempDir();
        await using var server = await LocalServer.StartAsync();
        try
        {
            WorkspaceStore.Create(root, "Demo APIs");
            var session = WorkspaceSession.Open(root, new AppPaths(home.Path), new FakeProtector(), a => a());
            var shop = session.Store.CreateCollection("Shop API");
            var login = session.Store.CreateRequest(shop, "Log in", new RequestSpec { Method = "POST", Url = server.Url + "/echo?user={{user}}" });
            var orders = session.Store.CreateRequest(shop, "List orders", new RequestSpec { Url = server.Url + "/echo?orders=recent" });
            var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
            vm.SidebarVm.Rebuild();
            vm.OpenFlows();
            var page = (FlowsPageViewModel)vm.Editor!;
            page.NewName = "Nightly cleanup";
            page.NewFlow();
            page.NewName = "Checkout smoke test";
            page.NewFlow();
            var e = page.Editor!;
            var start = e.Nodes.Single();
            start.Expression = "{ \"user\": \"ada\" }";
            var a = e.AddRequestNode(e.Requests.Single(r => r.Path == login.RelativePath));
            e.Selected = a;
            e.SelectedInputs = "user = value.user";
            var b = e.AddRequestNode(e.Requests.Single(r => r.Path == orders.RelativePath));
            var check = e.AddNode(Core.Flows.FlowNodeKind.If);
            check.Title = "Signed in?";
            check.Expression = "value.status === 200";
            var keep = e.AddNode(Core.Flows.FlowNodeKind.Set);
            keep.Variable = "orders";
            keep.Expression = "value.body";
            var done = e.AddNode(Core.Flows.FlowNodeKind.Output);
            done.Title = "Orders";
            var none = e.AddNode(Core.Flows.FlowNodeKind.Output);
            none.Title = "Signed out";
            e.Connect(start, "out", a);
            e.Connect(a, "success", check);
            e.Connect(check, "true", b);
            e.Connect(check, "false", none);
            e.Connect(b, "success", keep);
            e.Connect(keep, "out", done);
            // Laid out along the wiring, as a person would.
            foreach (var (n, x, y) in new[] { (start, 30.0, 30.0), (a, 250.0, 30.0), (check, 470.0, 30.0), (b, 30.0, 190.0), (keep, 250.0, 190.0), (done, 470.0, 190.0), (none, 470.0, 330.0) })
            {
                n.X = x;
                n.Y = y;
            }
            e.Save();
            await e.RunAsync();
            e.Selected = check;
            var w = new MainWindow { DataContext = vm, Width = 1440, Height = 800 };
            w.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var path = Path.GetFullPath(Path.Combine(ShellLayoutTests.ArtifactDir, "..", "docs", "images", "screenshot-flows.png"));
            w.CaptureRenderedFrame()!.Save(path);
            w.Close();
            session.Dispose();
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
