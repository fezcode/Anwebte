using System.Collections.Concurrent;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class WorkspaceWatcherTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceStore _store;
    readonly WorkspaceWatcher _watcher;
    readonly BlockingCollection<IReadOnlyList<WorkspaceChange>> _batches = new();

    public WorkspaceWatcherTests()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        _store = new WorkspaceStore(ws, SecretVault.Load(_dir.File("v.bin"), new FakeProtector()));
        var coll = _store.CreateCollection("C");
        _store.CreateRequest(coll, "R");
        Thread.Sleep(400);
        _watcher = new WorkspaceWatcher(ws, _store);
        _watcher.Changed += b => _batches.Add(b);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _dir.Dispose();
    }

    IReadOnlyList<WorkspaceChange>? Next(int ms = 3000) => _batches.TryTake(out var b, ms) ? b : null;

    string ReqFile => Path.Combine(_store.Workspace.Root, "collections", "c", "r.req.piml");

    [Fact]
    public void ExternalEdit_RaisesChanged()
    {
        File.AppendAllText(ReqFile, "(description) edited outside\n");
        var batch = Next();
        Assert.NotNull(batch);
        Assert.Contains(batch!, c => c.Kind == WorkspaceChangeKind.Changed && c.RelativePath == "collections/c/r.req.piml");
    }

    [Fact]
    public void OwnSave_IsIgnored()
    {
        var r = _store.Workspace.AllRequests().Single();
        r.Spec.Url = "http://changed";
        _store.Save(r);
        Assert.Null(Next(1500));
    }

    [Fact]
    public void ManyFiles_RaisesSingleStructureChanged()
    {
        var dir = Path.Combine(_store.Workspace.Root, "collections", "c");
        for (var i = 0; i < 30; i++) File.WriteAllText(Path.Combine(dir, $"x{i}.req.piml"), "(name) x\n");
        var batch = Next();
        Assert.NotNull(batch);
        var change = Assert.Single(batch!);
        Assert.Equal(WorkspaceChangeKind.StructureChanged, change.Kind);
    }

    [Fact]
    public void DeletedFile_RaisesRemoved()
    {
        File.Delete(ReqFile);
        var batch = Next();
        Assert.NotNull(batch);
        Assert.Contains(batch!, c => c.Kind == WorkspaceChangeKind.Removed && c.RelativePath == "collections/c/r.req.piml");
    }

    [Fact]
    public void TempAndGitFiles_AreIgnored()
    {
        Directory.CreateDirectory(Path.Combine(_store.Workspace.Root, ".git"));
        File.WriteAllText(Path.Combine(_store.Workspace.Root, ".git", "index"), "x");
        File.WriteAllText(ReqFile + ".tmp", "x");
        Assert.Null(Next(1500));
    }
}
