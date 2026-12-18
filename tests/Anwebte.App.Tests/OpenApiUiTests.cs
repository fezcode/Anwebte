using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class OpenApiUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task OpenApi_SyncAndExport_FromTheSidebar()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var api = Path.Combine(root, "api.yaml");
        File.WriteAllText(api, "openapi: 3.0.0\ninfo: { title: Tiny, version: '1' }\npaths:\n  /a:\n    get: { operationId: a, responses: { '200': { description: ok } } }\n");
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        await vm.ImportFilesAsync([api]);
        vm.SidebarVm.Rebuild();
        var node = vm.SidebarVm.Collections.Single(c => c.Name == "Tiny");
        Assert.True(node.IsOpenApiLinked);

        File.AppendAllText(api, "  /b:\n    get: { operationId: b, responses: { '200': { description: ok } } }\n");
        await vm.SyncOpenApiAsync(node);
        Assert.Contains("1 added", vm.InfoText);
        Assert.Contains(WorkspaceStore.Open(root).Collections.Single().Descendants().OfType<RequestItem>(), r => r.Spec.Operation == "GET /b");

        var target = _dir.File("out.json");
        await vm.ExportOpenApiAsync(vm.SidebarVm.Collections.Single(c => c.Name == "Tiny"), target);
        Assert.Contains("\"/b\"", File.ReadAllText(target));

        var docs = _dir.File("docs.html");
        await vm.GenerateDocsAsync(vm.SidebarVm.Collections.Single(c => c.Name == "Tiny"), docs);
        Assert.Contains("<title>Tiny</title>", File.ReadAllText(docs));
    }
}
