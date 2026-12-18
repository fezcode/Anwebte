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
}
