using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class WorkspaceStoreTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;

    public WorkspaceStoreTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());

    public void Dispose() => _dir.Dispose();

    string Root => Path.Combine(_dir.Path, "ws");

    (Workspace ws, WorkspaceStore store) NewWorkspace()
    {
        var ws = WorkspaceStore.Create(Root, "My APIs");
        return (ws, new WorkspaceStore(ws, _vault));
    }

    [Fact]
    public void Create_WritesMarkerWithGuidId()
    {
        var (ws, _) = NewWorkspace();
        var text = File.ReadAllText(Path.Combine(Root, "anwebte.piml"));
        Assert.Contains("(anwebte) 1", text);
        Assert.Contains("(name) My APIs", text);
        Assert.Matches("^[0-9a-f]{32}$", ws.Id);
        Assert.Contains($"(id) {ws.Id}", text);
        Assert.Equal(ws.Id, WorkspaceStore.Open(Root).Id);
    }

    [Fact]
    public void Open_NotAWorkspace_Throws()
    {
        Directory.CreateDirectory(Root);
        Assert.Throws<InvalidOperationException>(() => WorkspaceStore.Open(Root));
    }

    [Fact]
    public void Open_ReadsTreeInOrderListOrder()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("Users API");
        var a = store.CreateRequest(coll, "A");
        var b = store.CreateRequest(coll, "B");
        store.CreateFolder(coll, "Admin");
        store.Move(b, coll, 0);
        File.WriteAllText(Path.Combine(Root, "collections", "users-api", "zz-manual.req.piml"), "(anwebte) 1\n(name) Manual\n(method) GET\n(url) http://x\n");
        var back = WorkspaceStore.Open(Root);
        var names = back.Collections.Single().Children.Select(c => c.Name).ToList();
        Assert.Equal(["B", "A", "Admin", "Manual"], names);
        Assert.Empty(back.Errors);
    }

    [Fact]
    public void Open_MalformedFile_RecordsErrorAndContinues()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        store.CreateRequest(coll, "Good");
        File.WriteAllText(Path.Combine(Root, "collections", "c", "bad.req.piml"), "(name) x\n\t(oops) tab\n");
        var back = WorkspaceStore.Open(Root);
        var err = Assert.Single(back.Errors);
        Assert.Equal("collections/c/bad.req.piml", err.RelativePath);
        Assert.NotNull(err.Line);
        Assert.Equal(["Good"], back.Collections[0].Children.Select(c => c.Name));
    }

    [Fact]
    public void Open_MissingSidecar_RecordsError()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        File.WriteAllText(Path.Combine(Root, "collections", "c", "r.req.piml"), "(anwebte) 1\n(name) R\n(method) GET\n(url) http://x\n(body)\n  (mode) raw\n  (raw_file) r.body.txt\n");
        var back = WorkspaceStore.Open(Root);
        Assert.Contains("r.body.txt", Assert.Single(back.Errors).Message);
    }

    [Fact]
    public void CreateRequest_UniqueSlug()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var r1 = store.CreateRequest(coll, "Get user");
        var r2 = store.CreateRequest(coll, "Get user");
        Assert.Equal("get-user", r1.Slug);
        Assert.Equal("get-user-2", r2.Slug);
        Assert.True(File.Exists(Path.Combine(Root, "collections", "c", "get-user-2.req.piml")));
        Assert.Equal("collections/c/get-user-2", r2.RelativePath);
        Assert.Same(r2, ws.Find("collections/c/get-user-2"));
    }

    [Fact]
    public void Rename_MovesFileAndUpdatesParentOrder()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var r = store.CreateRequest(coll, "Old");
        store.CreateRequest(coll, "Other");
        store.Rename(r, "New name");
        Assert.False(File.Exists(Path.Combine(Root, "collections", "c", "old.req.piml")));
        Assert.True(File.Exists(Path.Combine(Root, "collections", "c", "new-name.req.piml")));
        var back = WorkspaceStore.Open(Root);
        Assert.Equal(["New name", "Other"], back.Collections[0].Children.Select(c => c.Name));
    }

    [Fact]
    public void Rename_Folder_MovesVaultKeys()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var folder = store.CreateFolder(coll, "Admin");
        var r = store.CreateRequest(folder, "Get");
        r.Spec.Auth.Type = "bearer";
        r.Spec.Auth.Fields["token"] = "t0k";
        store.Save(r);
        store.Rename(folder, "Staff");
        Assert.Null(_vault.Get("auth/collections/c/admin/get/token"));
        Assert.Equal("t0k", _vault.Get("auth/collections/c/staff/get/token"));
    }

    [Fact]
    public void Move_BetweenFolders_UpdatesBothOrders()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var f1 = store.CreateFolder(coll, "F1");
        var f2 = store.CreateFolder(coll, "F2");
        var r = store.CreateRequest(f1, "R");
        store.CreateRequest(f2, "S");
        store.Move(r, f2, 0);
        var back = WorkspaceStore.Open(Root);
        var bf1 = (FolderItem)back.Collections[0].Children[0];
        var bf2 = (FolderItem)back.Collections[0].Children[1];
        Assert.Empty(bf1.Children);
        Assert.Equal(["R", "S"], bf2.Children.Select(c => c.Name));
    }

    [Fact]
    public void Duplicate_CopiesSpecAndVault()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var r = store.CreateRequest(coll, "R");
        r.Spec.Auth.Type = "bearer";
        r.Spec.Auth.Fields["token"] = "t0k";
        store.Save(r);
        var copy = store.Duplicate(r);
        Assert.Equal("R copy", copy.Name);
        Assert.Equal("t0k", _vault.Get(SecretKeys.Auth(copy.RelativePath, "token")));
        Assert.Equal(["R", "R copy"], coll.Children.Select(c => c.Name));
    }

    [Fact]
    public void Delete_FolderRemovesDirectory()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var f = store.CreateFolder(coll, "F");
        store.CreateRequest(f, "R");
        store.Delete(f);
        Assert.False(Directory.Exists(Path.Combine(Root, "collections", "c", "f")));
        Assert.Empty(WorkspaceStore.Open(Root).Collections[0].Children);
    }

    [Fact]
    public void SaveEnvironment_SecretValueGoesToVaultOnly()
    {
        var (ws, store) = NewWorkspace();
        var env = store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("base", "http://localhost"));
        env.Variables.Add(new VariableDef("token", "s3cret", Secret: true));
        store.SaveEnvironment(env);
        var text = File.ReadAllText(Path.Combine(Root, "environments", "local.env.piml"));
        Assert.DoesNotContain("s3cret", text);
        Assert.Equal("s3cret", _vault.Get("env/local/token"));
        var back = WorkspaceStore.Open(Root).Environments.Single();
        Assert.Equal("Local", back.Name);
        Assert.Equal(new VariableDef("token", "", Secret: true), back.Variables[1]);
        Assert.Equal(new VariableDef("base", "http://localhost"), back.Variables[0]);
    }

    [Fact]
    public void SaveEnvironment_EmptySecretKeepsVaultValue()
    {
        var (ws, store) = NewWorkspace();
        var env = store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("token", "s3cret", Secret: true));
        store.SaveEnvironment(env);
        env.Variables[0] = env.Variables[0] with { Value = "" };
        store.SaveEnvironment(env);
        Assert.Equal("s3cret", _vault.Get("env/local/token"));
    }

    [Fact]
    public void SaveGlobalsAndFolderVariables_RoundTrip()
    {
        var (ws, store) = NewWorkspace();
        ws.Globals.Add(new VariableDef("g", "1"));
        store.SaveGlobals();
        var coll = store.CreateCollection("C");
        coll.Variables.Add(new VariableDef("v", "2", Enabled: false));
        coll.Scripts.Pre = "console.log(1)";
        coll.Auth.Type = "basic";
        coll.Auth.Fields["username"] = "ada";
        store.SaveFolder(coll);
        var back = WorkspaceStore.Open(Root);
        Assert.Equal([new VariableDef("g", "1")], back.Globals);
        Assert.Equal([new VariableDef("v", "2", Enabled: false)], back.Collections[0].Variables);
        Assert.Equal("console.log(1)", back.Collections[0].Scripts.Pre);
        Assert.Equal("ada", back.Collections[0].Auth.Fields["username"]);
    }

    [Fact]
    public void Save_RemovesStaleSidecar()
    {
        var (ws, store) = NewWorkspace();
        var coll = store.CreateCollection("C");
        var r = store.CreateRequest(coll, "R");
        r.Spec.Body.Mode = BodyMode.Raw;
        r.Spec.Body.Raw = "a\r\nb";
        store.Save(r);
        var sidecar = Path.Combine(Root, "collections", "c", "r.body.json");
        Assert.True(File.Exists(sidecar));
        Assert.Equal("a\r\nb", File.ReadAllText(sidecar));
        r.Spec.Body.Raw = "plain";
        store.Save(r);
        Assert.False(File.Exists(sidecar));
        Assert.Equal("plain", WorkspaceStore.Open(Root).AllRequests().Single().Spec.Body.Raw);
    }
}

public class SlugTests
{
    [Theory]
    [InlineData("Get user", "get-user")]
    [InlineData("Ünïcode Çase", "unicode-case")]
    [InlineData("  --x--  ", "x")]
    [InlineData("", "untitled")]
    [InlineData("a.b/c\\d", "a-b-c-d")]
    [InlineData("İstanbul ışık", "istanbul-isik")]
    public void Slug_From(string name, string slug) => Assert.Equal(slug, Slug.From(name));

    [Fact]
    public void Slug_FromIsCappedAt60() => Assert.Equal(60, Slug.From(new string('a', 100)).Length);

    [Fact]
    public void Slug_Unique()
    {
        var taken = new HashSet<string> { "a", "a-2" };
        Assert.Equal("a-3", Slug.Unique("a", taken.Contains));
        Assert.Equal("b", Slug.Unique("b", taken.Contains));
    }
}
