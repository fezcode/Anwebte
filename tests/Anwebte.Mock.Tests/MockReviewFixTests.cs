using System.Net;
using System.Net.Sockets;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Mock.Tests;

public sealed class MockReviewFixTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-mock-fix", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }
    static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    [Fact]
    public async Task Fix_C4_PathSecrets_Masked_PerCall()
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(Path.Combine(_dir, "ws"), "W"), SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var c = store.CreateCollection("C");
        var mask = new Anwebte.Core.Run.SecretMask();
        await using var server = new MockServer(new MockDef("m", c.Slug, FreePort()), () => MockCandidate.FromCollection(c, store), () => mask);
        await server.StartAsync();
        mask.Add("k3y-added-later");   // a secret added while the mock runs is masked too
        using var http = new HttpClient();
        await http.GetAsync(server.Url + "/x?api_key=k3y-added-later");
        Assert.DoesNotContain("k3y-added-later", Assert.Single(server.Log.Snapshot()).Path);
    }
}
