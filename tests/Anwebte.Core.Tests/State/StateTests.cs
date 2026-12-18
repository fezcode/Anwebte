using System.Net;
using System.Text;
using Anwebte.Core.Model;
using Anwebte.Core.State;

namespace Anwebte.Core.Tests.State;

public class StateTests
{
    [Fact]
    public void Vault_RoundTripsThroughProtector()
    {
        using var dir = new TempDir();
        var file = dir.File("vault.bin");
        var vault = SecretVault.Load(file, new FakeProtector());
        vault.Set("env/local/token", "s3cret\nwith newline #and hash");
        vault.Save();
        var again = SecretVault.Load(file, new FakeProtector());
        Assert.Equal("s3cret\nwith newline #and hash", again.Get("env/local/token"));
        Assert.Contains("env/local/token", again.Keys);
        again.Set("env/local/token", null);
        Assert.Null(again.Get("env/local/token"));
    }

    [Fact]
    public void Vault_FileDoesNotContainPlaintext()
    {
        using var dir = new TempDir();
        var file = dir.File("vault.bin");
        var vault = SecretVault.Load(file, new DpapiProtector());
        vault.Set("k", "s3cret-value");
        vault.Save();
        var bytes = File.ReadAllBytes(file);
        Assert.DoesNotContain("s3cret-value", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("s3cret-value", Encoding.Unicode.GetString(bytes));
        Assert.Equal("s3cret-value", SecretVault.Load(file, new DpapiProtector()).Get("k"));
    }

    [Fact]
    public void Vault_CorruptFile_LoadsEmptyAndKeepsBackup()
    {
        using var dir = new TempDir();
        var file = dir.File("vault.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4, 5]);
        var vault = SecretVault.Load(file, new DpapiProtector());
        Assert.Empty(vault.Keys);
        Assert.True(File.Exists(file + ".bad"));
    }

    [Fact]
    public void SecretKeys_Shapes()
    {
        Assert.Equal("env/local/token", SecretKeys.Env("local", "token"));
        Assert.Equal("globals/k", SecretKeys.Global("k"));
        Assert.Equal("vars/collections/users-api/k", SecretKeys.Var("collections/users-api", "k"));
        Assert.Equal("auth/collections/users-api/get-user/token", SecretKeys.Auth("collections/users-api/get-user", "token"));
    }

    [Fact]
    public void AppPaths_UsesAnwebteHomeOverride()
    {
        using var dir = new TempDir();
        var old = Environment.GetEnvironmentVariable("ANWEBTE_HOME");
        try
        {
            Environment.SetEnvironmentVariable("ANWEBTE_HOME", dir.Path);
            var paths = AppPaths.FromEnvironment();
            Assert.Equal(dir.Path, paths.Root);
            Assert.Equal(Path.Combine(dir.Path, "workspaces", "abc"), paths.WorkspaceState("abc"));
            Assert.True(Directory.Exists(paths.WorkspaceState("abc")));
            Assert.Equal(Path.Combine(dir.Path, "settings.piml"), paths.Settings);
        }
        finally { Environment.SetEnvironmentVariable("ANWEBTE_HOME", old); }
    }

    [Fact]
    public void AppPaths_DefaultIsAppDataFezcode()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "fezcode", "Anwebte");
        Assert.Equal(expected, AppPaths.DefaultRoot());
    }

    [Fact]
    public void LocalState_RoundTrip()
    {
        using var dir = new TempDir();
        var s = new LocalState { Environment = "local", ActiveTab = "collections/a/get" };
        s.Current["env:local"] = new() { ["token"] = "abc #1", ["n"] = "42" };
        s.Tabs.Add("collections/a/get");
        s.Tabs.Add("collections/a/post");
        s.Save(dir.Path);
        var back = LocalState.Load(dir.Path);
        Assert.Equivalent(s, back, strict: true);
    }

    [Fact]
    public void LocalState_MissingFile_IsEmpty()
    {
        using var dir = new TempDir();
        var s = LocalState.Load(dir.Path);
        Assert.Null(s.Environment);
        Assert.Empty(s.Tabs);
    }

    [Fact]
    public void History_AddAndSearchAcrossDays()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(dir.Path);
        var req = new RequestSpec { Name = "Get user", Url = "http://a.test/users/1" };
        store.Add(new HistoryEntry(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero), "GET", "http://a.test/users/1", 200, 12.5, 100, null, req, "{\"id\":1}"));
        store.Add(new HistoryEntry(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), "POST", "http://b.test/orders", 500, 3, 0, null, req, null));
        Assert.Equal(2, store.Days().Count);
        Assert.Single(store.Day(new DateOnly(2026, 12, 17)));
        var found = store.Search("orders");
        Assert.Single(found);
        Assert.Equal("POST", found[0].Method);
        var first = store.Day(new DateOnly(2026, 12, 17))[0];
        Assert.Equal("http://a.test/users/1", first.Request.Url);
        Assert.Equal("{\"id\":1}", first.BodyHead);
        Assert.Equal(12.5, first.TotalMs);
    }

    [Fact]
    public void History_BodyHeadCappedAt256KB()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(dir.Path);
        var big = new string('x', 300 * 1024);
        store.Add(new HistoryEntry(DateTimeOffset.Now, "GET", "http://a.test", 200, 1, big.Length, null, new RequestSpec(), big));
        var e = store.Day(DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime))[0];
        Assert.Equal(256 * 1024, e.BodyHead!.Length);
    }

    [Fact]
    public void CookieJar_StoresAndScopesByDomainAndPath()
    {
        var jar = new CookieJar();
        jar.Store(new Uri("http://a.test/api/login"), ["sid=1; Path=/api", "theme=dark"]);
        Assert.Contains("sid=1", jar.HeaderFor(new Uri("http://a.test/api/x")));
        Assert.DoesNotContain("sid=1", jar.HeaderFor(new Uri("http://a.test/other")) ?? "");
        Assert.Null(jar.HeaderFor(new Uri("http://b.test/api/x")));
        jar.Delete("a.test", "sid");
        Assert.DoesNotContain("sid=1", jar.HeaderFor(new Uri("http://a.test/api/x")) ?? "");
    }

    [Fact]
    public void CookieJar_PersistsAcrossLoad()
    {
        using var dir = new TempDir();
        var jar = new CookieJar();
        jar.Store(new Uri("https://a.test/"), ["sid=abc; Secure; HttpOnly; Max-Age=3600"]);
        jar.Save(dir.File("cookies.piml"));
        var back = CookieJar.Load(dir.File("cookies.piml"));
        var c = Assert.Single(back.All());
        Assert.Equal("sid", c.Name);
        Assert.True(c.Secure);
        Assert.True(c.HttpOnly);
        Assert.Equal("sid=abc", back.HeaderFor(new Uri("https://a.test/")));
    }
}

public class HistorySidecarTests
{
    [Fact]
    public void History_KeepsUnrepresentableBody()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(dir.Path);
        var req = new RequestSpec { Name = "n" };
        req.Body.Mode = BodyMode.Raw;
        req.Body.Raw = "a\r\nb ";
        store.Add(new HistoryEntry(DateTimeOffset.Now, "POST", "http://a.test", 200, 1, 0, null, req, null));
        var e = store.Day(DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime))[0];
        Assert.Equal("a\r\nb ", e.Request.Body.Raw);
    }
}
