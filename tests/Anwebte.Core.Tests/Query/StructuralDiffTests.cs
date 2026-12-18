using System.Diagnostics;
using System.Text;
using Anwebte.Core.Query;

namespace Anwebte.Core.Tests.Query;

public class StructuralDiffTests
{
    [Fact]
    public void Diff_Json_AddedRemovedChanged()
    {
        var r = StructuralDiff.Compare("""{"id":1,"name":"Ada","tags":["a","b"],"old":true,"nested":{"x":1}}""",
                                       """{"id":1,"name":"Ada B","tags":["a","b","c"],"nested":{"x":2},"new":null}""", "json");
        Assert.Equal(DiffMode.Json, r.Mode);
        Assert.Contains(r.Entries, e => e is { Path: "$.name", Kind: DiffKind.Changed, Left: "\"Ada\"", Right: "\"Ada B\"" });
        Assert.Contains(r.Entries, e => e is { Path: "$.tags[2]", Kind: DiffKind.Added, Right: "\"c\"" });
        Assert.Contains(r.Entries, e => e is { Path: "$.old", Kind: DiffKind.Removed, Left: "true" });
        Assert.Contains(r.Entries, e => e is { Path: "$.nested.x", Kind: DiffKind.Changed });
        Assert.Contains(r.Entries, e => e is { Path: "$.new", Kind: DiffKind.Added, Right: "null" });
        Assert.DoesNotContain(r.Entries, e => e.Path == "$.id");
        Assert.Equal("2 changed, 2 added, 1 removed", r.Summary);
    }

    [Fact]
    public void Diff_IgnoredPaths()
    {
        var r = StructuralDiff.Compare("""{"id":"a1","at":"10:00","items":[{"id":1,"v":"x"},{"id":2,"v":"y"}]}""",
                                       """{"id":"b2","at":"11:00","items":[{"id":3,"v":"x"},{"id":4,"v":"z"}]}""", "json",
                                       ["$.id", "$.at", "$.items[*].id"]);
        var e = Assert.Single(r.Entries);
        Assert.Equal("$.items[1].v", e.Path);
    }

    [Fact]
    public void Diff_RecursiveIgnore()
    {
        var r = StructuralDiff.Compare("""{"a":{"updatedAt":1},"b":[{"updatedAt":2}]}""", """{"a":{"updatedAt":5},"b":[{"updatedAt":6}]}""", "json", ["$..updatedAt"]);
        Assert.Empty(r.Entries);
        Assert.Equal("No differences", r.Summary);
    }

    [Fact]
    public void Diff_Xml_ElementsAndText()
    {
        var r = StructuralDiff.Compare("<a><b>1</b><c>x</c></a>", "<a><b>2</b><d>y</d></a>", "xml");
        Assert.Equal(DiffMode.Xml, r.Mode);
        Assert.Contains(r.Entries, e => e is { Path: "/a/b", Kind: DiffKind.Changed, Left: "1", Right: "2" });
        Assert.Contains(r.Entries, e => e is { Path: "/a/c", Kind: DiffKind.Removed });
        Assert.Contains(r.Entries, e => e is { Path: "/a/d", Kind: DiffKind.Added });
    }

    [Fact]
    public void Diff_Text_Lines()
    {
        var r = StructuralDiff.Compare("one\ntwo\nthree", "one\n2\nthree\nfour", "text");
        Assert.Equal(DiffMode.Lines, r.Mode);
        Assert.Equal(["  one", "- two", "+ 2", "  three", "+ four"], r.Lines.Select(l => (l.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " }) + l.Text));
    }

    [Fact]
    public void Diff_InvalidJson_FallsBackToLines()
    {
        Assert.Equal(DiffMode.Lines, StructuralDiff.Compare("{nope", "{nope2", "json").Mode);
    }

    [Fact]
    public void Diff_Large_IsFast()
    {
        static string Big(int seed)
        {
            var sb = new StringBuilder("[");
            for (var i = 0; i < 40_000; i++) sb.Append(i == 0 ? "" : ",").Append($"{{\"id\":{i},\"name\":\"user {i}\",\"score\":{(i % 97 == 0 ? seed : i)},\"tags\":[\"a\",\"b\"]}}");
            return sb.Append(']').ToString();
        }
        var left = Big(1);
        var right = Big(2);
        Assert.True(left.Length > 2_500_000);
        StructuralDiff.Compare("[{\"a\":1}]", "[{\"a\":2}]", "json"); // warm up (JIT), so the budget measures the diff
        // The fastest of three runs: other test assemblies share the CPU, and the budget is about the diff, not the machine's load.
        DiffResult r = null!;
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 3 && best >= TimeSpan.FromSeconds(2); i++)
        {
            var sw = Stopwatch.StartNew();
            r = StructuralDiff.Compare(left, right, "json");
            sw.Stop();
            if (sw.Elapsed < best) best = sw.Elapsed;
        }
        // Under load (other test assemblies, an installer build) the absolute budget can be missed by a fast diff: then the
        // diff must still be within 15x of just parsing both documents, measured at the same moment on the same machine.
        if (best >= TimeSpan.FromSeconds(2))
        {
            var parse = TimeSpan.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                System.Text.Json.Nodes.JsonNode.Parse(left);
                System.Text.Json.Nodes.JsonNode.Parse(right);
                sw.Stop();
                if (sw.Elapsed < parse) parse = sw.Elapsed;
            }
            Assert.True(best < parse * 15, $"took {best.TotalMilliseconds} ms; parsing both took {parse.TotalMilliseconds} ms");
        }
        Assert.Equal(413, r.Entries.Count);
    }
}
