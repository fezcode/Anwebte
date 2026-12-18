using Anwebte.Core.Flows;

namespace Anwebte.Core.Tests.Flows;

public class FlowFilesTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static FlowDef Sample()
    {
        var f = new FlowDef { Name = "Login then orders" };
        f.Nodes.Add(new FlowNode { Id = "start", Kind = FlowNodeKind.Start, Title = "Start", X = 40, Y = 60, Expression = "{\"user\":\"ada\"}" });
        f.Nodes.Add(new FlowNode { Id = "login", Kind = FlowNodeKind.Request, Title = "Log in", X = 260, Y = 60, Request = "collections/shop/login.req.piml",
            Inputs = { ["user"] = "value.user" } });
        f.Nodes.Add(new FlowNode { Id = "ok", Kind = FlowNodeKind.If, Title = "Token?", X = 480, Y = 60, Expression = "value.body.token != null" });
        f.Nodes.Add(new FlowNode { Id = "wait", Kind = FlowNodeKind.Delay, Title = "Wait", X = 480, Y = 200, DelayMs = 250 });
        f.Nodes.Add(new FlowNode { Id = "keep", Kind = FlowNodeKind.Set, Title = "Keep", X = 700, Y = 60, Variable = "token", Expression = "value.body.token" });
        f.Nodes.Add(new FlowNode { Id = "out", Kind = FlowNodeKind.Output, Title = "Result", X = 900, Y = 60 });
        f.Edges.AddRange([new FlowEdge("start", "out", "login"), new FlowEdge("login", "success", "ok"), new FlowEdge("ok", "true", "keep"),
            new FlowEdge("ok", "false", "wait"), new FlowEdge("keep", "out", "out")]);
        return f;
    }

    [Fact]
    public void FlowFiles_RoundTrip()
    {
        var files = new FlowFiles(_dir.Path);
        var f = Sample();
        var slug = files.Save(f);
        Assert.True(File.Exists(Path.Combine(_dir.Path, "flows", slug + ".flow.piml")));
        var back = files.Load(slug)!;
        Assert.Equal(f.Name, back.Name);
        Assert.Equal(f.Nodes.Select(n => (n.Id, n.Kind, n.Title, n.X, n.Y, n.Request, n.Expression, n.Variable, n.DelayMs)),
            back.Nodes.Select(n => (n.Id, n.Kind, n.Title, n.X, n.Y, n.Request, n.Expression, n.Variable, n.DelayMs)));
        Assert.Equal("value.user", back.Nodes[1].Inputs["user"]);
        Assert.Equal(f.Edges, back.Edges);
        Assert.Equal([(slug, "Login then orders")], files.List().Select(x => (x.Slug, x.Name)));
        // Saving again under the same slug replaces it; deleting removes it.
        back.Name = "Renamed";
        files.Save(back, slug);
        Assert.Equal("Renamed", files.Load(slug)!.Name);
        files.Delete(slug);
        Assert.Empty(files.List());
    }

    [Fact]
    public void FlowFiles_Tolerant()
    {
        var dir = Path.Combine(_dir.Path, "flows");
        Directory.CreateDirectory(dir);
        static Piml.PimlObject Node(string id, string kind) => new() { { "id", new Piml.PimlString(id) }, { "kind", new Piml.PimlString(kind) } };
        static Piml.PimlObject Edge(string from, string to) => new() { { "from", new Piml.PimlString(from) }, { "port", new Piml.PimlString("out") }, { "to", new Piml.PimlString(to) } };
        var root = new Piml.PimlObject
        {
            { "anwebte", 1 }, { "name", new Piml.PimlString("Hand made") },
            { "nodes", new Piml.PimlArray { Node("a", "start"), Node("b", "teleport"), Node("a", "output"), Node("c", "output") } },
            { "edges", new Piml.PimlArray { Edge("a", "c"), Edge("a", "nowhere") } },
        };
        File.WriteAllText(Path.Combine(dir, "hand.flow.piml"), Piml.Piml.Write(root));
        File.WriteAllText(Path.Combine(dir, "broken.flow.piml"), "(nodes\n  > not piml");
        var f = new FlowFiles(_dir.Path).Load("hand")!;
        Assert.Equal(["a", "c"], f.Nodes.Select(n => n.Id));
        Assert.Single(f.Edges);
        Assert.Contains(f.Notes, n => n.Contains("teleport"));
        Assert.Contains(f.Notes, n => n.Contains("nowhere"));
        Assert.Contains(f.Notes, n => n.Contains("twice"));
        Assert.Null(new FlowFiles(_dir.Path).Load("../escape"));
        // A file that does not parse is listed with its error instead of hiding the others.
        var listed = new FlowFiles(_dir.Path).List();
        Assert.Contains(listed, x => x.Slug == "hand" && x.Error is null);
        Assert.Contains(listed, x => x.Slug == "broken" && x.Error is not null);
    }
}
