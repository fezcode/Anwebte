using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.ViewModels;

public static class WorkspaceFactory
{
    /// <summary>
    /// A new workspace with a small "Getting started" collection and a "sample" environment. Nothing is sent until
    /// the user presses Send.
    /// </summary>
    public static Workspace CreateWithSample(string root, string name, ISecretProtector protector, AppPaths paths)
    {
        var ws = WorkspaceStore.Create(root, name);
        var vault = SecretVault.Load(Path.Combine(paths.WorkspaceState(ws.Id), "vault.bin"), protector);
        var store = new WorkspaceStore(ws, vault);
        var coll = store.CreateCollection("Getting started");
        coll.Description = "A first request to try. Requests live as .piml files in this folder; commit them with your code.";
        store.SaveFolder(coll);
        var spec = new RequestSpec { Method = "GET", Url = "{{base}}/get" };
        spec.Headers.Add(new KeyValueRow("Accept", "application/json"));
        store.CreateRequest(coll, "Get example", spec);
        var env = store.CreateEnvironment("sample");
        env.Variables.Add(new VariableDef("base", "https://httpbin.org"));
        store.SaveEnvironment(env);
        var state = new LocalState { Environment = env.Slug };
        state.Save(paths.WorkspaceState(ws.Id));
        return ws;
    }
}
