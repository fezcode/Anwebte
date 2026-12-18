using System.Diagnostics;
using System.Runtime.CompilerServices;
using Anwebte.Core.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Anwebte.Core.Tests.CodeGen;

public class CodeGenTests
{
    static string GoldenDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "golden");

    static readonly KeyValuePair<string, string>[] Headers =
    [
        new("Authorization", "Bearer t0k"), new("X-Quote", "it's \"q\" $HOME #{x} \\ end"),
    ];

    public static RenderedRequest Sample(string mode) => mode switch
    {
        "none" => new("GET", "https://api.example.com/users?q=a%20b&x='1'", Headers, RenderedBodyKind.None, "", [], [], null),
        "raw" => new("POST", "https://api.example.com/users", [.. Headers, new("Content-Type", "application/json")], RenderedBodyKind.Text,
            "{\n  \"name\": \"it's \\\"Ada\\\"\",\n  \"price\": \"$5\"\n}", [], [], null),
        "urlencoded" => new("POST", "https://api.example.com/login", [.. Headers, new("Content-Type", "application/x-www-form-urlencoded")],
            RenderedBodyKind.UrlEncoded, "", [new("user", "ada"), new("note", "a & b = c")], [], null),
        "formdata" => new("PUT", "https://api.example.com/avatar", [.. Headers], RenderedBodyKind.Form, "", [],
            [new FormPart("name", "Ada Byron", false), new FormPart("file", "data/a b.png", true)], null),
        "binary" => new("POST", "https://api.example.com/upload", [.. Headers, new("Content-Type", "application/octet-stream")], RenderedBodyKind.File,
            "", [], [], "data/blob.bin"),
        _ => throw new ArgumentException(mode),
    };

    public static IEnumerable<object[]> Cases() =>
        from g in CodeGenerators.All
        from m in new[] { "none", "raw", "urlencoded", "formdata", "binary" }
        select new object[] { g.Id, m };

    [Theory]
    [MemberData(nameof(Cases))]
    public void CodeGen_GoldenFiles(string id, string mode)
    {
        var code = CodeGenerators.Get(id)!.Generate(Sample(mode)).Replace("\r\n", "\n");
        var file = Path.Combine(GoldenDir(), $"{id}-{mode}.txt");
        if (Environment.GetEnvironmentVariable("ANWEBTE_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(GoldenDir());
            File.WriteAllText(file, code);
        }
        Assert.True(File.Exists(file), $"Missing golden file {file}; run with ANWEBTE_UPDATE_GOLDEN=1 and review it.");
        Assert.Equal(File.ReadAllText(file).Replace("\r\n", "\n"), code);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void CodeGen_ParsesWithLanguageTools(string id, string mode)
    {
        var code = CodeGenerators.Get(id)!.Generate(Sample(mode));
        switch (id)
        {
            case "csharp":
                var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
                Assert.Empty(tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
                break;
            case "python": Check("python", "py", code, f => $"-c \"import ast,sys; ast.parse(open(sys.argv[1], encoding='utf-8').read())\" \"{f}\""); break;
            case "go": Check("gofmt", "go", code, f => $"-e \"{f}\""); break;
            case "fetch" or "axios" or "node": Check("node", "mjs", code, f => $"--check \"{f}\""); break;
            case "powershell":
                Check("powershell", "ps1", code, f =>
                    $"-NoProfile -Command \"$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile('{f}',[ref]$null,[ref]$e); if ($e.Count) {{ $e | % {{ $_.Message }}; exit 1 }}\"");
                break;
            case "curl" or "wget" or "httpie":
                // Git's bash, not WSL's (which cannot see Windows paths).
                var gitBash = @"C:\Program Files\Git\bin\bash.exe";
                if (File.Exists(gitBash)) Check(gitBash, "sh", code, f => $"-n \"{f}\"");
                break;
        }
    }

    static void Check(string tool, string ext, string code, Func<string, string> args)
    {
        var file = Path.Combine(Path.GetTempPath(), $"anwebte-codegen-{Guid.NewGuid():N}.{ext}");
        File.WriteAllText(file, code);
        try
        {
            ProcessStartInfo psi;
            try
            {
                psi = new ProcessStartInfo(tool, args(file.Replace('\\', '/'))) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi)!;
                var err = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                Assert.True(p.ExitCode == 0, $"{tool} rejected the code:\n{err}\n---\n{code}");
            }
            catch (System.ComponentModel.Win32Exception) { /* tool not installed: golden files still cover it */ }
        }
        finally { File.Delete(file); }
    }
}
