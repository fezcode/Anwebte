using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Run;

public class SnapshotTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static ResponseResult R(string body, int status = 200, string type = "application/json") => new()
    {
        Status = status, Reason = "OK", Headers = [new("Content-Type", type)], Body = ResponseBody.FromText(body, type),
    };

    [Fact]
    public void Snapshot_ApproveThenMatch()
    {
        var snap = SnapshotFiles.From(R("""{"id":1,"name":"Ada"}"""), []);
        var back = SnapshotFiles.Read(SnapshotFiles.Write(snap));
        Assert.Equal((200, "json", """{"id":1,"name":"Ada"}"""), (back.Status, back.Language, back.Body));
        var ok = SnapshotCheck.Evaluate(back, R("""{"name":"Ada","id":1}"""));
        Assert.True(ok.Passed, ok.Error);
        Assert.Equal(("response matches snapshot", "snapshot"), (ok.Name, ok.Source));
    }

    [Fact]
    public void Snapshot_IgnoredPaths()
    {
        var snap = SnapshotFiles.From(R("""{"id":1,"updatedAt":"2026-01-01","items":[{"ts":1,"v":"a"}]}"""), ["$.updatedAt", "$..ts"]);
        var back = SnapshotFiles.Read(SnapshotFiles.Write(snap));
        Assert.Equal(["$.updatedAt", "$..ts"], back.Ignore);
        Assert.True(SnapshotCheck.Evaluate(back, R("""{"id":1,"updatedAt":"2026-12-18","items":[{"ts":99,"v":"a"}]}""")).Passed);
    }

    [Fact]
    public void Snapshot_Mismatch_ShowsDiffSummary()
    {
        var snap = SnapshotFiles.From(R("""{"id":1,"name":"Ada","role":"admin"}"""), []);
        var r = SnapshotCheck.Evaluate(snap, R("""{"id":2,"name":"Ada","extra":true}"""));
        Assert.False(r.Passed);
        Assert.Contains("1 changed, 1 added, 1 removed", r.Error);
        Assert.Contains("$.id: was 1, now 2", r.Error);
        var status = SnapshotCheck.Evaluate(snap, R("""{"id":1,"name":"Ada","role":"admin"}""", 500));
        Assert.Contains("status 500 now, 200 in the snapshot", status.Error);
    }

    [Fact]
    public void Snapshot_ContentTypeChanged()
    {
        var snap = SnapshotFiles.From(R("""{"id":1}"""), []);
        var r = SnapshotCheck.Evaluate(snap, R("<html><body>Server error</body></html>", 200, "text/html"));
        Assert.False(r.Passed);
        Assert.Contains("html now", r.Error);
        Assert.Contains("json in the snapshot", r.Error);
    }

    [Fact]
    public void Snapshot_StoredBesideRequest_MovesAndDeletesWithIt()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, SecretVault.Load(_dir.File("v.bin"), new FakeProtector()));
        var c = store.CreateCollection("C");
        var r = store.CreateRequest(c, "Get user", new RequestSpec { Url = "https://x.example" });
        Assert.Null(store.LoadSnapshot(r));
        store.SaveSnapshot(r, SnapshotFiles.From(R("{}"), []));
        Assert.True(File.Exists(store.SnapshotFileOf(r)));
        Assert.EndsWith("get-user.snap.piml", store.SnapshotFileOf(r));
        Assert.Single(WorkspaceStore.Open(ws.Root).Collections[0].Children);
        store.Rename(r, "Fetch user");
        Assert.EndsWith("fetch-user.snap.piml", store.SnapshotFileOf(r));
        Assert.NotNull(store.LoadSnapshot(r));
        store.Delete(r);
        Assert.Empty(Directory.GetFiles(store.DirOf(c), "*.snap.piml"));
    }
}
