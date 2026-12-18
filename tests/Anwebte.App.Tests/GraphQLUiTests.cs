using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class GraphQLUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task GraphQL_App_FetchSchemaAndComplete()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Method = "POST", Url = "{{base}}/graphql" };
        spec.Body.Mode = BodyMode.GraphQL;
        var c = s.Store.CreateCollection("C");
        c.Variables.Add(new VariableDef("base", server.Url));
        s.Store.SaveFolder(c);
        var r = s.Store.CreateRequest(c, "Q", spec);
        var tab = new RequestTabViewModel(s, r);
        Assert.Empty(tab.Body.Complete("{ us", 4));
        Assert.Contains("Fetch", tab.Body.SchemaStatus);
        await tab.FetchSchemaAsync();
        Assert.Contains("4 types", tab.Body.SchemaStatus);
        Assert.Equal(["user", "users"], tab.Body.Complete("{ us", 4).Select(i => i.Label));
        Assert.Equal(["Query", "User"], tab.Body.SchemaTypes.Select(t => t.Name));

        // Another tab on the same endpoint has the schema at once (cached in local state, not the workspace).
        var tab2 = new RequestTabViewModel(s, r);
        Assert.Equal(["id", "name"], tab2.Body.Complete("{ user(id: 1) { ", 16).Select(i => i.Label));
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) Assert.DoesNotContain("__schema", File.ReadAllText(f));

        tab.Body.GraphQLOperation = "Q1";
        Assert.Equal("Q1", tab.ToSpec().Body.GraphQLOperation);
    }
}

public class GraphQLRenderTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task GraphQL_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Method = "POST", Url = server.Url + "/graphql" };
        spec.Body.Mode = BodyMode.GraphQL;
        spec.Body.GraphQLQuery = "query One($id: ID!) {\n  user(id: $id) {\n    id\n    name\n  }\n}";
        spec.Body.GraphQLVariables = "{ \"id\": \"42\" }";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("Users API"), "One user", spec);
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        await tab.FetchSchemaAsync();
        tab.SelectedSection = 3;
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "graphql-olive-dark.png"));
        Assert.Contains(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Avalonia.Controls.TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "User");
        w.Close();
    }
}
