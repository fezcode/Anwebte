using Anwebte.Core.Run;

namespace Anwebte.Core.Tests.Run;

public class DataFileTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Data_Csv_EdgeCases()
    {
        var csv = "\uFEFFname,note,n\r\nAda,\"line one\r\nline two\",1\r\n\"Grace \"\"Amazing\"\"\",\"a,b\",2\r\n\r\nLin,,3\r\n";
        var rows = DataFile.Parse(csv, "data.csv");
        Assert.Equal(3, rows.Count);
        Assert.Equal(["name", "note", "n"], rows[0].Keys);
        Assert.Equal("line one\r\nline two", rows[0]["note"]);
        Assert.Equal("Grace \"Amazing\"", rows[1]["name"]);
        Assert.Equal("a,b", rows[1]["note"]);
        Assert.Equal("", rows[2]["note"]);
    }

    [Fact]
    public void Data_Csv_RaggedRows()
    {
        var rows = DataFile.Parse("a,b\n1\n2,3,4\n", "d.csv");
        Assert.Equal("", rows[0]["b"]);
        Assert.Equal(["a", "b"], rows[1].Keys);
    }

    [Fact]
    public void Data_Csv_UnclosedQuote_ReportsWhere()
    {
        var e = Assert.Throws<DataFileException>(() => DataFile.Parse("a,b\n1,\"open\n2,3\n", "d.csv"));
        Assert.Contains("d.csv", e.Message);
        Assert.Contains("line 2", e.Message);
    }

    [Fact]
    public void Data_Json_Array()
    {
        var rows = DataFile.Parse("""[{"user":"ada","n":1,"ok":true,"none":null,"obj":{"x":1}},{"user":"grace"}]""", "d.json");
        Assert.Equal(("ada", "1", "true", "", "{\"x\":1}"), (rows[0]["user"], rows[0]["n"], rows[0]["ok"], rows[0]["none"], rows[0]["obj"]));
        Assert.Equal("grace", rows[1]["user"]);
    }

    [Theory]
    [InlineData("""{"user":"ada"}""", "array")]
    [InlineData("""[{"a":1}, 5]""", "item 2")]
    [InlineData("""[{"a":""", "not valid JSON")]
    public void Data_Json_NotArray_Error(string json, string expected)
    {
        var e = Assert.Throws<DataFileException>(() => DataFile.Parse(json, "d.json"));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void Data_File_InWorkspaceDataFolder()
    {
        var root = _dir.File("ws");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        File.WriteAllText(Path.Combine(root, "data", "users.csv"), "user\nada\n");
        Assert.Equal("ada", DataFile.Load("users.csv", root)[0]["user"]);
        Assert.Equal("ada", DataFile.Load(Path.Combine(root, "data", "users.csv"), root)[0]["user"]);
        var e = Assert.Throws<DataFileException>(() => DataFile.Load("missing.csv", root));
        Assert.Contains("missing.csv", e.Message);
        Assert.Throws<DataFileException>(() => DataFile.Load("users.txt", root));
    }
}
