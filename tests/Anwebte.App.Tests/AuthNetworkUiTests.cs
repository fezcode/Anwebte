using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Auth;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Headless.XUnit;

namespace Anwebte.App.Tests;

public class AuthNetworkUiTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;
    readonly CollectionItem _coll;

    public AuthNetworkUiTests()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        _session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        _coll = _session.Store.CreateCollection("C");
    }

    public void Dispose()
    {
        _session.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void AuthEditor_RendersFieldsForEveryType()
    {
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        foreach (var applier in AuthResolver.Appliers.Where(a => AuthResolver.DisplayOrder.Contains(a.Type)))
        {
            t.Auth.Type = applier.Type;
            Assert.Equal(applier.Fields.Select(f => f.Name), t.Auth.Rows.Select(r => r.Name));
        }
        Assert.Contains(t.Auth.Options, o => o.Type == "awsv4" && o.Label == "AWS Signature v4");
    }

    [Fact]
    public void AuthEditor_SecretFieldsMaskedAndVaulted()
    {
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        t.Auth.Type = "awsv4";
        t.Auth.Row("access_key").Value = "AKID";
        var secret = t.Auth.Row("secret_key");
        Assert.True(secret.IsSecret);
        secret.Value = "s3cr3t";
        Assert.True(secret.InVault);
        t.Save();
        var text = File.ReadAllText(_session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!));
        Assert.DoesNotContain("s3cr3t", text);
        Assert.Contains("AKID", text);
        var again = new RequestTabViewModel(_session, (RequestItem)_session.Workspace.Find(t.RelativePath)!);
        Assert.Equal("s3cr3t", again.Auth.Row("secret_key").Value);
        Assert.False(again.IsDirty);
    }

    [Fact]
    public void AuthEditor_ChoiceDefaultsApplied()
    {
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        t.Auth.Type = "digest";
        Assert.Equal("MD5", t.Auth.Row("algorithm").Value);
        Assert.Equal(["MD5", "MD5-sess", "SHA-256", "SHA-256-sess"], t.Auth.Row("algorithm").Choices);
    }

    [Fact]
    public async Task OAuth2Panel_GetsTokenAndListsIt()
    {
        await using var server = await LocalServer.StartAsync();
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        t.Auth.Type = "oauth2";
        t.Auth.Row("grant").Value = "client_credentials";
        t.Auth.Row("access_token_url").Value = server.Url + "/oauth/token";
        t.Auth.Row("client_id").Value = "client";
        t.Auth.Row("client_secret").Value = "secret";
        var panel = t.Auth.OAuth2!;
        await panel.GetNewTokenAsync(_ => Task.CompletedTask);
        var token = Assert.Single(panel.Tokens);
        Assert.Equal("default", token.Name);
        Assert.Equal("cc-token", new OAuth2TokenStore(_session.Vault).Get(t.RelativePath, "default")!.AccessToken);
        panel.Delete(token);
        Assert.Empty(panel.Tokens);
    }

    [Fact]
    public void CookieManager_EditPersists()
    {
        _session.Cookies.Store(new Uri("https://a.test/"), ["sid=1; Path=/", "theme=dark; Path=/"]);
        _session.Cookies.Store(new Uri("https://b.test/"), ["x=1; Path=/"]);
        var vm = new CookieManagerViewModel(_session);
        Assert.Equal(["a.test", "b.test"], vm.Domains.Select(d => d.Domain));
        vm.SelectedDomain = vm.Domains[0];
        Assert.Equal(["sid", "theme"], vm.Cookies.Select(c => c.Name).Order());
        vm.Cookies.Single(c => c.Name == "sid").Value = "2";
        vm.Add("lang", "en");
        Assert.Contains("sid=2", _session.Cookies.HeaderFor(new Uri("https://a.test/"))!);
        Assert.Contains("lang=en", _session.Cookies.HeaderFor(new Uri("https://a.test/"))!);
        vm.Delete(vm.Cookies.Single(c => c.Name == "theme"));
        Assert.DoesNotContain("theme", _session.Cookies.HeaderFor(new Uri("https://a.test/"))!);
        var reloaded = CookieJar.Load(Path.Combine(_session.StateDir, "cookies.piml"));
        Assert.Contains("sid=2", reloaded.HeaderFor(new Uri("https://a.test/"))!);
    }

    [Fact]
    public void CookieManager_ClearDomain()
    {
        _session.Cookies.Store(new Uri("https://a.test/"), ["sid=1; Path=/"]);
        _session.Cookies.Store(new Uri("https://b.test/"), ["x=1; Path=/"]);
        var vm = new CookieManagerViewModel(_session) ;
        vm.SelectedDomain = vm.Domains.Single(d => d.Domain == "a.test");
        vm.ClearDomain();
        Assert.Null(_session.Cookies.HeaderFor(new Uri("https://a.test/")));
        Assert.NotNull(_session.Cookies.HeaderFor(new Uri("https://b.test/")));
        Assert.Equal(["b.test"], vm.Domains.Select(d => d.Domain));
    }

    [AvaloniaFact]
    public void NetworkSettings_PersistAndBuildProfile()
    {
        var paths = new AppPaths(_dir.File("home2"));
        var s = new SettingsViewModel(new ThemeManager(), paths, new FakeProtector())
        {
            ProxyMode = ProxyMode.Custom, HttpProxy = "http://proxy:3128", ProxyBypass = "internal.test", ProxyUser = "pu", ProxyPassword = "proxy-pw-123",
            CaBundle = @"C:\certs\ca.pem",
        };
        s.AddCertificate();
        s.Certificates[0].Host = "*.corp.test";
        s.Certificates[0].Pfx = @"C:\certs\me.pfx";
        s.Certificates[0].Passphrase = "cert-pw";
        s.Save();
        var settingsText = File.ReadAllText(paths.Settings);
        Assert.DoesNotContain("proxy-pw-123", settingsText);
        Assert.DoesNotContain("cert-pw", settingsText);
        var profile = AppSettings.Load(paths).NetworkProfile(AppVault.Load(paths, new FakeProtector()));
        Assert.Equal(new ProxySettings(ProxyMode.Custom, "http://proxy:3128", null, "internal.test", "pu", "proxy-pw-123"), profile.Proxy);
        Assert.Equal(@"C:\certs\ca.pem", profile.CaBundlePath);
        Assert.Equal(new ClientCertificate("*.corp.test", @"C:\certs\me.pfx", null, null, "cert-pw"), Assert.Single(profile.ClientCertificates));
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
    }
}

public class AuthNetworkRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public void OAuth2EditorAndCookies_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var c = session.Store.CreateCollection("Payments API");
        var spec = new RequestSpec { Url = "https://api.example.com/charges" };
        spec.Auth.Type = "oauth2";
        spec.Auth.Fields["grant"] = "client_credentials";
        spec.Auth.Fields["access_token_url"] = "https://auth.example.com/oauth/token";
        spec.Auth.Fields["client_id"] = "anwebte-demo";
        var r = session.Store.CreateRequest(c, "List charges", spec);
        new OAuth2TokenStore(session.Vault).Save(r.RelativePath, "default", new OAuth2Token("t", "r", DateTimeOffset.UtcNow.AddHours(1), "Bearer", ""));
        session.Cookies.Store(new Uri("https://api.example.com/"), ["session=abc; Path=/; Secure; HttpOnly", "theme=dark; Path=/"]);
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.Collections[0].IsExpanded = true;
        var tab = vm.Open(r);
        tab.SelectedSection = 2;
        var w = new Views.MainWindow { DataContext = vm, Width = 1180, Height = 760 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "auth-oauth2-olive-dark.png"));
        vm.SidebarVm.ActivateCookies();
        var cookies = (CookieManagerViewModel)vm.Editor!;
        cookies.SelectedDomain = cookies.Domains[0];
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "cookies-olive-dark.png"));
        Assert.Equal(2, cookies.Cookies.Count);
        w.Close();
    }
}

public class ReviewFix02AppTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;
    readonly CollectionItem _coll;

    public ReviewFix02AppTests()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        _session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        _coll = _session.Store.CreateCollection("C");
    }

    public void Dispose()
    {
        _session.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task TokenPanel_BusyPort_ReportsInsteadOfThrowing()
    {
        using var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        blocker.Start();
        var port = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        t.Auth.Type = "oauth2";
        t.Auth.Row("grant").Value = "authorization_code";
        t.Auth.Row("auth_url").Value = "https://auth.example.com/authorize";
        t.Auth.Row("redirect_uri").Value = $"http://127.0.0.1:{port}/cb";
        await t.Auth.OAuth2!.GetNewTokenAsync(_ => Task.CompletedTask);
        Assert.Contains("in use", t.Auth.OAuth2.Status);
        Assert.False(t.Auth.OAuth2.Busy);
    }

    [Fact]
    public async Task TokenPanel_BrowserLaunchFailure_ReportsInsteadOfThrowing()
    {
        var t = new RequestTabViewModel(_session, _session.Store.CreateRequest(_coll, "R"));
        t.Auth.Type = "oauth2";
        t.Auth.Row("grant").Value = "authorization_code";
        t.Auth.Row("auth_url").Value = "https://auth.example.com/authorize";
        await t.Auth.OAuth2!.GetNewTokenAsync(_ => throw new System.ComponentModel.Win32Exception("no browser"));
        Assert.Contains("no browser", t.Auth.OAuth2.Status);
    }

    [Fact]
    public async Task QueryToken_NeverReachesHistory()
    {
        await using var server = await LocalServer.StartAsync();
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Auth.Type = "oauth2";
        spec.Auth.Fields["access_token"] = "{{tok}}";
        spec.Auth.Fields["add_to"] = "query";
        var env = _session.Store.CreateEnvironment("E");
        env.Variables.Add(new VariableDef("tok", "secret-token-value", Secret: true));
        _session.Store.SaveEnvironment(env);
        _session.ActiveEnvironment = env;
        var r = _session.Store.CreateRequest(_coll, "R", spec);
        var result = (await _session.SendAsync(r, r.Spec, default)).Response;
        Assert.Equal(200, result.Status);
        var history = string.Concat(Directory.GetFiles(Path.Combine(_session.StateDir, "history")).Select(File.ReadAllText));
        var decoded = string.Concat(history.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 20 && !l.Contains(' ')).Select(l =>
        {
            try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(l)); } catch (FormatException) { return ""; }
        }));
        Assert.DoesNotContain("secret-token-value", history);
        Assert.DoesNotContain("secret-token-value", decoded);
    }
}

public class ImportUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ImportFile_ShowsReportAndRebuildsSidebar()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var vm = new MainWindowViewModel(session, new ThemeManager());
        var file = _dir.File("c.postman_collection.json");
        File.WriteAllText(file, """{"info":{"name":"Imported","schema":"https://schema.getpostman.com/json/collection/v2.1.0/collection.json"},"item":[{"name":"Ping","request":{"method":"GET","url":"https://x.test/ping"}}]}""");
        var import = vm.ImportFilesAsync([file]);
        Assert.False(import.IsCompleted, "the import should run off the calling thread");
        await import;
        Assert.Equal("Imported 1 collection, 1 request.", vm.InfoText);
        Assert.Equal("Imported", Assert.Single(vm.SidebarVm.Collections).Name);
        File.WriteAllText(file, "{}");
        await vm.ImportFilesAsync([file]);
        Assert.Contains("not a Postman", vm.ErrorText);
    }
}

public class ExportUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void ExportCollection_And_CopyAsCurl()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = session.Store.CreateCollection("C");
        var spec = new RequestSpec { Method = "POST", Url = "{{base}}/x" };
        spec.Auth.Type = "bearer";
        spec.Auth.Fields["token"] = "t0k";
        var r = session.Store.CreateRequest(c, "R", spec);
        var env = session.Store.CreateEnvironment("E");
        env.Variables.Add(new VariableDef("base", "https://api.test"));
        session.Store.SaveEnvironment(env);
        session.ActiveEnvironment = env;
        var vm = new MainWindowViewModel(session, new ThemeManager());
        vm.SidebarVm.Rebuild();
        var file = _dir.File("out.json");
        vm.ExportCollection(vm.SidebarVm.Collections[0], file, includeSecrets: false);
        Assert.Equal(Core.Interop.ImportKind.PostmanCollection, Core.Interop.PostmanImporter.Detect(File.ReadAllText(file)));
        Assert.DoesNotContain("t0k", File.ReadAllText(file));
        var tab = vm.Open(r);
        var curl = tab.CopyAsCurl(Core.CodeGen.CurlShell.Bash);
        Assert.StartsWith("curl 'https://api.test/x'", curl);
        Assert.Contains("Authorization: Bearer t0k", curl);
    }
}

public class CodePanelTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void CodePanel_FollowsLanguageAndVariableToggle()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var env = session.Store.CreateEnvironment("E");
        env.Variables.Add(new VariableDef("base", "https://api.test"));
        session.Store.SaveEnvironment(env);
        session.ActiveEnvironment = env;
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = "{{base}}/x" });
        var tab = new RequestTabViewModel(session, r);
        tab.ShowCode = true;
        tab.CodeGenerator = Core.CodeGen.CodeGenerators.Get("python")!;
        Assert.Contains("url = \"https://api.test/x\"", tab.CodeText);
        tab.CodeResolveVariables = false;
        Assert.Contains("url = \"{{base}}/x\"", tab.CodeText);
        tab.Url = "{{base}}/y";
        Assert.Contains("{{base}}/y", tab.CodeText);
    }
}

public class DiffAndCompareTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ResponseDiff_AgainstPreviousResponseAndExample()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = server.Url + "/echo?v=1" });
        session.Store.SaveExample(r, new ExampleSpec { Name = "Golden", Status = 200, Body = "{\"method\":\"POST\"}", Language = "json" });
        var tab = new RequestTabViewModel(session, r);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.DoesNotContain(tab.Response!.Diff!.Sources, s => s.Label == "Previous response");
        tab.Url = server.Url + "/echo?v=2";
        await tab.SendCommand.ExecuteAsync(null);
        var diff = tab.Response!.Diff!;
        diff.SelectedSource = diff.Sources.First(s => s.Label == "Previous response");
        await diff.Settled;
        Assert.Contains(diff.Entries, e => e.Path == "$.query" && e.Kind == Core.Query.DiffKind.Changed);
        diff.IgnorePaths = "$.query";
        await diff.Settled;
        Assert.Equal("No differences", diff.Summary);
        diff.SelectedSource = diff.Sources.First(s => s.Label == "Example: Golden");
        await diff.Settled;
        Assert.Contains(diff.Entries, e => e.Path == "$.method");
    }

    [Fact]
    public async Task ResponseDiff_Typing_DoesNotBlock()
    {
        static string Big(int seed) => "[" + string.Join(",", Enumerable.Range(0, 60_000).Select(i =>
            $"{{\"id\":{i},\"name\":\"user {i}\",\"updatedAt\":\"2026-12-{(i + seed) % 28 + 1:00}\",\"tags\":[\"a\",\"b\"]}}")) + "]";
        var diff = new ResponseDiffViewModel(Big(1), "json", [new DiffSource("Previous response", Big(2), "json")]);
        Assert.NotEqual("No differences", diff.Summary);
        // Warm-up (JIT, first filter) so the timing measures typing, not first use; other tests may load the machine.
        diff.IgnorePaths = "$.none";
        await diff.Settled;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var partial in new[] { "$", "$..", "$..up", "$..updatedAt" }) diff.IgnorePaths = partial;
        Assert.True(sw.ElapsedMilliseconds < 100, $"typing took {sw.ElapsedMilliseconds} ms on the calling thread");
        await diff.Settled;
        Assert.Equal("No differences", diff.Summary);
    }

    [Fact]
    public void EnvironmentCompare_MissingAndDifferentKeys()
    {
        var root = _dir.File("ws2");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home2")), new FakeProtector(), a => a());
        var a = session.Store.CreateEnvironment("Dev");
        a.Variables.AddRange([new VariableDef("base", "http://dev"), new VariableDef("same", "1"), new VariableDef("only_dev", "x"), new VariableDef("tok", "s1", Secret: true)]);
        session.Store.SaveEnvironment(a);
        var b = session.Store.CreateEnvironment("Prod");
        b.Variables.AddRange([new VariableDef("base", "http://prod"), new VariableDef("same", "1"), new VariableDef("tok", "s2", Secret: true)]);
        session.Store.SaveEnvironment(b);
        session.Vault.Set(Core.State.SecretKeys.Env(a.Slug, "tok"), "s1");
        session.Vault.Set(Core.State.SecretKeys.Env(b.Slug, "tok"), "s2");
        var vm = new EnvironmentCompareViewModel(session);
        Assert.Equal(["Dev", "Prod"], vm.Columns);
        var rows = vm.Rows.ToDictionary(r => r.Key);
        Assert.Equal(CompareStatus.Different, rows["base"].Status);
        Assert.Equal(CompareStatus.Same, rows["same"].Status);
        Assert.Equal(CompareStatus.Missing, rows["only_dev"].Status);
        Assert.Equal(["x", "—"], rows["only_dev"].Values);
        Assert.Equal(["••••", "••••"], rows["tok"].Values);
        Assert.Equal(CompareStatus.Different, rows["tok"].Status);
        vm.OnlyDifferences = true;
        Assert.DoesNotContain(vm.Rows, r => r.Key == "same");
    }
}

public class DiffAndCompareRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public async Task DiffTabAndEnvironmentCompare_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var c = session.Store.CreateCollection("Users API");
        var r = session.Store.CreateRequest(c, "Get user", new RequestSpec { Url = "https://api.example.com/users/42" });
        var dev = session.Store.CreateEnvironment("Dev");
        dev.Variables.AddRange([new VariableDef("base", "https://dev.example.com"), new VariableDef("debug", "true")]);
        session.Store.SaveEnvironment(dev);
        var prod = session.Store.CreateEnvironment("Prod");
        prod.Variables.Add(new VariableDef("base", "https://api.example.com"));
        session.Store.SaveEnvironment(prod);
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        var result = new Anwebte.Core.Http.ResponseResult
        {
            Status = 200, Reason = "OK", Method = "GET", ResolvedUrl = r.Spec.Url,
            Body = Anwebte.Core.Http.ResponseBody.FromText("{\"id\":42,\"name\":\"Ada\",\"role\":\"admin\"}", "application/json"),
        };
        tab.Response = new ResponseViewModel(result);
        await tab.Response.LoadAsync();
        tab.Response.Diff = ResponseDiffViewModel.For(tab.Response, ("{\"id\":42,\"name\":\"Ada Byron\",\"team\":\"core\"}", "json"), [], []);
        var w = new Views.MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        w.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "Sections").SelectedIndex = 5;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "response-diff-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "$.team");
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "1 changed, 1 added, 1 removed");

        vm.SidebarVm.ActivateCompareEnvironments();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "env-compare-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "missing");
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "different");
        w.Close();
    }
}

public class SplitExamplesBulkTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open(string name)
    {
        var root = _dir.File(name);
        WorkspaceStore.Create(root, "W");
        return WorkspaceSession.Open(root, new AppPaths(_dir.File(name + "-home")), new FakeProtector(), a => a());
    }

    [Fact]
    public async Task Examples_SaveAndList()
    {
        await using var server = await LocalServer.StartAsync();
        using var session = Open("ws");
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = server.Url + "/echo?x=1" });
        var tab = new RequestTabViewModel(session, r);
        Assert.False(tab.CanSaveExample);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.True(tab.CanSaveExample);
        var saving = tab.SaveAsExampleAsync("Happy path");
        Assert.False(saving.IsCompleted, "the example should be written off the calling thread");
        var saved = (await saving)!;
        Assert.Equal("Happy path", Assert.Single(tab.Examples).Name);
        var stored = Assert.Single(session.Store.Examples(r));
        Assert.Equal(200, stored.Status);
        Assert.Equal("json", stored.Language);
        Assert.Contains("\"method\"", stored.Body);
        Assert.Contains(stored.Headers, h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(server.Url + "/echo?x=1", stored.Request!.Url);
        // Showing an example puts it in the response pane without sending.
        tab.ShowExample(saved);
        Assert.Equal("200 OK", tab.Response!.StatusText);
        Assert.True(tab.Response.IsExample);
        await tab.DeleteExampleAsync(saved);
        Assert.Empty(tab.Examples);
        Assert.Empty(session.Store.Examples(r));
    }

    [Fact]
    public async Task Examples_LargeResponse_NotOffered()
    {
        using var session = Open("ws-large");
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://x.example" });
        var tab = new RequestTabViewModel(session, r);
        tab.Response = new ResponseViewModel(new Anwebte.Core.Http.ResponseResult
        {
            Status = 200, Reason = "OK", Method = "GET", ResolvedUrl = "https://x.example",
            Body = Anwebte.Core.Http.ResponseBody.FromText(new string('a', ResponseViewModel.MaxDisplayChars + 10), "text/plain"),
        });
        await tab.Response.LoadAsync();
        Assert.True(tab.Response.IsLarge);
        Assert.False(tab.CanSaveExample);
        Assert.Null(await tab.SaveAsExampleAsync("too big"));
    }

    [Fact]
    public void BulkEdit_RoundTrip()
    {
        var t = new KeyValueTableViewModel();
        t.Load([new KeyValueRow("a", "1", true, "first"), new KeyValueRow("b", "x: y", false, null), new KeyValueRow("c", "", true, null)]);
        var changes = 0;
        t.Changed += () => changes++;
        t.IsBulk = true;
        Assert.Equal("a: 1\n// b: x: y\nc:", t.BulkText);
        t.BulkText = "a: 2\n// b: x: y\n\nd: 4\n//e:5";
        t.IsBulk = false;
        var rows = t.ToRows();
        Assert.Equal(["a", "b", "d", "e"], rows.Select(r => r.Key));
        Assert.Equal("2", rows[0].Value);
        Assert.Equal("first", rows[0].Description);
        Assert.False(rows[1].Enabled);
        Assert.Equal("x: y", rows[1].Value);
        Assert.False(rows[3].Enabled);
        Assert.Equal("5", rows[3].Value);
        Assert.True(changes > 0);
        Assert.True(t.Rows.Last().IsPlaceholder);
    }

    [AvaloniaFact]
    public void Split_TwoTabsVisible()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var session = Open("ws3");
        var c = session.Store.CreateCollection("Users API");
        var a = session.Store.CreateRequest(c, "List users", new RequestSpec { Url = "https://api.example.com/users" });
        var b = session.Store.CreateRequest(c, "Create user", new RequestSpec { Method = "POST", Url = "https://api.example.com/users" });
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var ta = vm.Open(a);
        var tb = vm.Open(b);
        vm.SplitRight(tb);
        ta.Params.Load([new KeyValueRow("page", "2"), new KeyValueRow("limit", "50", false)]);
        ta.Params.IsBulk = true;
        Assert.Equal(tb, vm.SplitTab);
        Assert.Equal(ta, vm.ActiveTab);
        var w = new Views.MainWindow { DataContext = vm, Width = 1400, Height = 760 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "split-olive-dark.png"));
        var views = w.GetVisualDescendants().OfType<Views.RequestTabView>().Where(v => v.IsEffectivelyVisible).ToList();
        Assert.Equal(2, views.Count);
        Assert.Equal([ta, tb], views.Select(v => v.DataContext));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(), t => t.Name == "BulkBox" && t.IsEffectivelyVisible && t.Text == "page: 2\n// limit: 50");
        // Activating the split tab in the strip swaps it back into the main pane.
        vm.ActiveTab = tb;
        Assert.Null(vm.SplitTab);
        vm.SplitRight(ta);
        vm.Close(ta);
        Assert.Null(vm.SplitTab);
        w.Close();
    }
}

public class PasteAndPreviewTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose()
    {
        Services.HtmlPreview.Current = Services.HtmlPreview.Default;
        _dir.Dispose();
    }

    sealed class FakePreview(bool available) : Services.IHtmlPreview
    {
        public string? Html;
        public bool ScriptsAllowed;
        public bool IsAvailable => available;
        public Control Create(string html, bool allowScripts = false)
        {
            Html = html;
            ScriptsAllowed = allowScripts;
            return new Border { Name = "FakePreview" };
        }
    }

    [AvaloniaFact]
    public async Task Visualize_Tab_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var fake = new FakePreview(true);
        Services.HtmlPreview.Current = fake;
        var vm = Html("{\"a\":1}", "application/json");
        await vm.LoadAsync();
        Assert.False(vm.CanVisualize);
        vm.Visualization = "<table><tr><td>1</td></tr></table>";
        Assert.True(vm.CanVisualize);
        Assert.Null(vm.VisualizationNote);
        var w = new Window { Content = new Views.ResponsePaneView { DataContext = vm }, Width = 900, Height = 500 };
        w.Show();
        vm.View = "visualize";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("<table><tr><td>1</td></tr></table>", fake.Html);
        Assert.True(fake.ScriptsAllowed);
        w.Close();
    }

    [Fact]
    public void Visualizer_NoNetwork_Note()
    {
        var vm = Html("{}", "application/json");
        vm.Visualization = "<script src=\"https://cdn.example/chart.js\"></script><div id=c></div>";
        Assert.Contains("network", vm.VisualizationNote);
        vm.Visualization = "<img src='//cdn.example/x.png'>";
        Assert.Contains("network", vm.VisualizationNote);
        vm.Visualization = "<img src='data:image/png;base64,AA=='>";
        Assert.Null(vm.VisualizationNote);
    }

    static ResponseViewModel Html(string body, string contentType = "text/html; charset=utf-8") => new(new Anwebte.Core.Http.ResponseResult
    {
        Status = 200, Reason = "OK", Method = "GET", ResolvedUrl = "https://example.com/",
        Body = Anwebte.Core.Http.ResponseBody.FromText(body, contentType),
    });

    [Fact]
    public async Task Preview_AvailableForHtml()
    {
        var html = Html("<html><body><h1>Hi</h1></body></html>");
        await html.LoadAsync();
        Assert.True(html.CanPreview);
        html.View = "preview";
        Assert.True(html.IsPreviewView);
        Assert.False(html.IsTextView);
        var json = Html("{\"a\":1}", "application/json");
        await json.LoadAsync();
        Assert.False(json.CanPreview);
    }

    [AvaloniaFact]
    public async Task Preview_HostShowsPreviewOrFallback()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var fake = new FakePreview(true);
        Services.HtmlPreview.Current = fake;
        var vm = Html("<h1>Hello</h1>");
        await vm.LoadAsync();
        var w = new Window { Content = new Views.ResponsePaneView { DataContext = vm }, Width = 900, Height = 500 };
        w.Show();
        vm.View = "preview";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("<h1>Hello</h1>", fake.Html);
        Assert.Contains(w.GetVisualDescendants().OfType<Border>(), b => b.Name == "FakePreview" && b.IsEffectivelyVisible);
        vm.View = "raw";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(w.GetVisualDescendants().OfType<Border>(), b => b.Name == "FakePreview");

        Services.HtmlPreview.Current = new FakePreview(false);
        vm.View = "preview";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text!.Contains("WebView2"));
        w.Close();
    }

    [Fact]
    public void Paste_HarIntoUrlBox_FillsRequest()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://old.example" });
        var tab = new RequestTabViewModel(session, r);
        tab.Url = "PATCH /v2/items/9 HTTP/1.1\nHost: api.example.com\nContent-Type: application/json\nAuthorization: Bearer t0k\n\n{\"done\":true}";
        Assert.Equal("PATCH", tab.Method);
        Assert.Equal("https://api.example.com/v2/items/9", tab.Url);
        Assert.Equal("bearer", tab.Auth.Type);
        Assert.Contains("raw HTTP request", tab.CurlNotice);
        Assert.DoesNotContain("t0k", File.ReadAllText(session.Store.FileOf(r)));
        tab.UndoCurlPaste();
        Assert.Equal("https://old.example", tab.Url);
    }
}

public class CodePanelSafetyTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void InvalidMethod_ShowsMessageInsteadOfCrashing()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = session.Store.CreateRequest(session.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://x.example" });
        var tab = new RequestTabViewModel(session, r) { Method = "GET; Start-Process calc" };
        tab.ShowCode = true;
        Assert.Contains("not a valid HTTP method", tab.CodeText);
        Assert.DoesNotContain("Start-Process calc\n", tab.CodeText.Replace("\r", ""));
        Assert.Null(tab.CopyAsCurl());
    }
}

public class BulkEditSafetyTests
{
    [Fact]
    public void BulkEdit_TypingAKeyFix_KeepsDescriptionAndFile()
    {
        var t = new KeyValueTableViewModel();
        t.LoadForm([new FormRow("avatr", "img/a.png", FormRowKind.File, true, "the picture"), new FormRow("name", "Ada", FormRowKind.Text, true, "who")]);
        t.IsBulk = true;
        // Typed one character at a time: "avatr" → "avata" → "avat" → … → "avatar".
        foreach (var k in new[] { "avat", "avata", "avatar" }) t.BulkText = $"{k}: img/a.png\nname: Ada";
        t.IsBulk = false;
        var rows = t.ToFormRows();
        Assert.Equal(("avatar", "img/a.png", FormRowKind.File, "the picture"), (rows[0].Key, rows[0].Value, rows[0].Kind, rows[0].Description));
        Assert.Equal("who", rows[1].Description);
    }

    [Fact]
    public void BulkEdit_ColonInKey_AndSpacesInValue()
    {
        var t = new KeyValueTableViewModel();
        t.Load([new KeyValueRow("filter[date:gte]", "2026"), new KeyValueRow("pad", "  two spaces  ")]);
        t.IsBulk = true;
        t.BulkText = t.BulkText + "\n";
        t.IsBulk = false;
        var rows = t.ToRows();
        Assert.Equal([("filter[date:gte]", "2026"), ("pad", "  two spaces  ")], rows.Select(r => (r.Key, r.Value)));
    }

    [Fact]
    public void BulkEdit_MultilineValue_BlocksBulkMode()
    {
        var t = new KeyValueTableViewModel();
        t.LoadForm([new FormRow("json", "{\n  \"a\": 1\n}")]);
        t.IsBulk = true;
        Assert.False(t.IsBulk);
        Assert.Contains("more than one line", t.BulkUnavailable);
        Assert.Equal("{\n  \"a\": 1\n}", t.ToFormRows()[0].Value);
    }

    [Fact]
    public void BulkEdit_LoadWhileBulk_RefreshesText()
    {
        var t = new KeyValueTableViewModel();
        t.Load([new KeyValueRow("a", "1")]);
        t.IsBulk = true;
        t.Load([new KeyValueRow("a", "1"), new KeyValueRow("b", "2")]);
        Assert.Equal("a: 1\nb: 2", t.BulkText);
        t.BulkText = "a: 1\nb: 3";
        Assert.Equal("3", t.ToRows()[1].Value);
    }
}
