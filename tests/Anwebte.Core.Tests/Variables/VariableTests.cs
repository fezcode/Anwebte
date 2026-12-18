using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Variables;

public class VariableTests
{
    static VariableScopes Scopes(params (VariableScope scope, string key, string value)[] vars)
    {
        var s = new VariableScopes();
        foreach (var (scope, key, value) in vars) s.Of(scope)[key] = value;
        return s;
    }

    [Fact]
    public void Resolve_Precedence()
    {
        var s = Scopes((VariableScope.Global, "x", "g"), (VariableScope.Collection, "x", "c"),
            (VariableScope.Environment, "x", "e"), (VariableScope.Data, "x", "d"), (VariableScope.Local, "x", "l"));
        Assert.Equal("l", VariableResolver.Resolve("{{x}}", s).Text);
        s.Local.Remove("x");
        Assert.Equal("d", VariableResolver.Resolve("{{x}}", s).Text);
        s.Data.Remove("x");
        Assert.Equal("e", VariableResolver.Resolve("{{x}}", s).Text);
        s.Environment.Remove("x");
        Assert.Equal("c", VariableResolver.Resolve("{{x}}", s).Text);
        s.Collection.Remove("x");
        Assert.Equal("g", VariableResolver.Resolve("{{x}}", s).Text);
    }

    [Fact]
    public void Resolve_Undefined_StaysLiteral()
    {
        var r = VariableResolver.Resolve("x{{nope}}y", new VariableScopes());
        Assert.Equal("x{{nope}}y", r.Text);
        Assert.True(r.HasUnresolved);
        Assert.Equal("nope", Assert.Single(r.Uses).Name);
    }

    [Fact]
    public void Resolve_Nested()
    {
        var s = Scopes((VariableScope.Environment, "a", "{{b}}/x"), (VariableScope.Environment, "b", "1"));
        Assert.Equal("1/x", VariableResolver.Resolve("{{a}}", s).Text);
        var self = Scopes((VariableScope.Environment, "a", "{{a}}"));
        var r = VariableResolver.Resolve("{{a}}", self);
        Assert.Equal("{{a}}", r.Text);
    }

    [Fact]
    public void Resolve_Dynamic()
    {
        var s = new VariableScopes();
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", VariableResolver.Resolve("{{$guid}}", s).Text);
        var ts = long.Parse(VariableResolver.Resolve("{{$timestamp}}", s).Text);
        Assert.InRange(ts, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5);
        Assert.Contains("@", VariableResolver.Resolve("{{$randomEmail}}", s).Text);
        Assert.True(int.TryParse(VariableResolver.Resolve("{{$randomInt}}", s).Text, out var n) && n is >= 0 and <= 1000);
        Assert.NotEqual(VariableResolver.Resolve("{{$guid}}", s).Text, VariableResolver.Resolve("{{$guid}}", s).Text);
    }

    [Fact]
    public void Resolve_UserVariableShadowsDynamicName()
    {
        var s = Scopes((VariableScope.Environment, "$guid", "fixed"));
        Assert.Equal("fixed", VariableResolver.Resolve("{{$guid}}", s).Text);
    }

    [Fact]
    public void Scan_ReportsPositionsAndSources()
    {
        var s = Scopes((VariableScope.Environment, "base", "http://x"));
        var uses = VariableResolver.Scan("{{base}}/u/{{id}}", s);
        Assert.Equal(2, uses.Count);
        Assert.Equal(new VariableUse("base", "http://x", VariableScope.Environment, 0, 8), uses[0]);
        Assert.Equal(new VariableUse("id", null, null, 11, 6), uses[1]);
    }

    [Fact]
    public void Build_CurrentOverridesInitial_SecretFromVault()
    {
        using var dir = new TempDir();
        var vault = SecretVault.Load(dir.File("v.bin"), new FakeProtector());
        var ws = WorkspaceStore.Create(dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, vault);
        var coll = store.CreateCollection("C");
        var req = store.CreateRequest(coll, "R");
        var env = store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("base", "http://initial"));
        env.Variables.Add(new VariableDef("token", "s3cret", Secret: true));
        env.Variables.Add(new VariableDef("off", "x", Enabled: false));
        store.SaveEnvironment(env);
        ws.Globals.Add(new VariableDef("g", "1"));
        var state = new LocalState();
        state.Current["env:local"] = new() { ["base"] = "http://current" };
        var envFromDisk = WorkspaceStore.Open(ws.Root).Environments[0];
        var scopes = VariableScopes.Build(ws, req, envFromDisk, state, vault);
        Assert.Equal("http://current", scopes.Environment["base"]);
        Assert.Equal("s3cret", scopes.Environment["token"]);
        Assert.False(scopes.Environment.ContainsKey("off"));
        Assert.Equal("1", scopes.Global["g"]);
    }

    [Fact]
    public void Build_FolderVariablesOverrideCollection()
    {
        using var dir = new TempDir();
        var vault = SecretVault.Load(dir.File("v.bin"), new FakeProtector());
        var ws = WorkspaceStore.Create(dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, vault);
        var coll = store.CreateCollection("C");
        coll.Variables.Add(new VariableDef("v", "coll"));
        coll.Variables.Add(new VariableDef("only", "c"));
        var folder = store.CreateFolder(coll, "F");
        folder.Variables.Add(new VariableDef("v", "folder"));
        var req = store.CreateRequest(folder, "R");
        var scopes = VariableScopes.Build(ws, req, null, new LocalState(), vault);
        Assert.Equal("folder", scopes.Collection["v"]);
        Assert.Equal("c", scopes.Collection["only"]);
    }
}

public class DynamicVariableCoverageTests
{
    public static IEnumerable<object[]> AllNames() => DynamicVariables.Names.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(AllNames))]
    public void EveryDynamicVariable_ProducesAValue(string name)
    {
        Assert.True(DynamicVariables.TryGet(name, out var v));
        Assert.False(string.IsNullOrEmpty(v));
    }
}
