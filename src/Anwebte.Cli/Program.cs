using Anwebte.Protocols;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Scripting;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Cli;

/// <summary>
/// <c>anwebte-cli run</c>: runs a workspace collection with the app's engine, for CI and scheduled tasks. It never reads the
/// app's vault or local state: it starts from initial values, and secrets come from ANWEBTE_SECRET_&lt;NAME&gt; or --secrets.
/// Exit codes: 0 everything passed, 1 a test or request failed, 2 the command or the workspace is wrong.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "", StringComparer.OrdinalIgnoreCase);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        return await Run(args, Console.Out, Console.Error, env, cts.Token);
    }

    sealed class UsageException(string message) : Exception(message);

    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    const string Help = """
        ANWEBTE command line

          anwebte-cli run <workspace> --collection <name> [options]
          anwebte-cli docs <workspace> --collection <name> --out <file.html>
          anwebte-cli mock <workspace> --collection <name> --port <n> [--delay <ms>]

        run: runs a collection of a workspace folder: its scripts, tests, assertions and captures, as the app does.
        docs: writes the collection's API documentation as one self-contained HTML file (no secret values).
        mock: serves the collection's saved examples on 127.0.0.1:<port> until Ctrl+C.

        Options
          --collection <name>        Collection name or folder name (required)
          --folder <path>            Only this folder of the collection, e.g. "admin/users"
          --exclude-folder <name>    Leave a folder out (may repeat)
          --environment <name>       Environment to use
          --iterations <n>           Times to run (default: rows in --data, else 1)
          --data <file>              CSV or JSON data, one row per iteration (looked up in <workspace>/data too)
          --delay <ms>               Pause between requests
          --bail                     Stop at the first failed test or request
          --reporters <list>         cli, json, junit, html (default: cli)
          --out <dir>                Where reports go (default: ./anwebte-reports)
          --secrets <file.piml>      Secret variable values: (secrets) then (name) value
          --insecure                 Do not verify TLS certificates
          --timeout <ms>             Request timeout
          --verbose                  Print script console output
          --version, --help

        Secrets: a variable marked secret, say "token", is read from ANWEBTE_SECRET_TOKEN or the --secrets file.
        Secret values never appear in the output or the reports.

        Exit codes: 0 all passed, 1 a test or request failed, 2 the command or workspace is wrong.
        """;

    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error, IReadOnlyDictionary<string, string> env, CancellationToken ct = default)
    {
        var temp = Path.Combine(Path.GetTempPath(), "anwebte-cli", Guid.NewGuid().ToString("N"));
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h" or "help") { output.WriteLine(Help); return args.Length == 0 ? 2 : 0; }
            if (args[0] is "--version" or "-v") { output.WriteLine(Version); return 0; }
            if (args[0] == "docs") return Docs(args[1..], output);
            if (args[0] == "mock") return await Mock(args[1..], output, ct);
            if (args[0] != "run") throw new UsageException($"Unknown command \"{args[0]}\". Run anwebte-cli --help.");
            var o = Options.Parse(args[1..]);
            return await RunCollection(o, output, env, temp, ct);
        }
        catch (Exception e) when (e is UsageException or DataFileException or Piml.PimlException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine("anwebte-cli: " + e.Message);
            return 2;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    sealed record Options(string Workspace, string Collection, string? Folder, List<string> Exclude, string? Environment, int? Iterations,
        string? Data, int Delay, bool Bail, HashSet<string> Reporters, string Out, string? Secrets, bool Insecure, int? Timeout, bool Verbose)
    {
        public static Options Parse(string[] a)
        {
            string? workspace = null, collection = null, folder = null, environment = null, data = null, secrets = null;
            string outDir = "anwebte-reports";
            int? iterations = null, timeout = null;
            int delay = 0;
            bool bail = false, insecure = false, verbose = false;
            var exclude = new List<string>();
            var reporters = new HashSet<string>(["cli"], StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < a.Length; i++)
            {
                string Value() => i + 1 < a.Length ? a[++i] : throw new UsageException($"{a[i]} needs a value.");
                int Number(string name)
                {
                    var v = Value();
                    return int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new UsageException($"{name} takes a whole number, not \"{v}\".");
                }
                switch (a[i])
                {
                    case "--collection": collection = Value(); break;
                    case "--folder": folder = Value(); break;
                    case "--exclude-folder": exclude.Add(Value()); break;
                    case "--environment" or "-e": environment = Value(); break;
                    case "--iterations" or "-n": iterations = Number("--iterations"); break;
                    case "--data" or "-d": data = Value(); break;
                    case "--delay": delay = Number("--delay"); break;
                    case "--bail": bail = true; break;
                    case "--reporters" or "-r":
                        reporters = new HashSet<string>(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
                        foreach (var r in reporters) if (r is not ("cli" or "json" or "junit" or "html")) throw new UsageException($"Unknown reporter \"{r}\": use cli, json, junit or html.");
                        break;
                    case "--out": outDir = Value(); break;
                    case "--secrets": secrets = Value(); break;
                    case "--insecure" or "-k": insecure = true; break;
                    case "--timeout": timeout = Number("--timeout"); break;
                    case "--verbose": verbose = true; break;
                    default:
                        if (a[i].StartsWith('-')) throw new UsageException($"Unknown option {a[i]}. Run anwebte-cli --help.");
                        if (workspace is not null) throw new UsageException($"Unexpected \"{a[i]}\": the workspace is already \"{workspace}\".");
                        workspace = a[i];
                        break;
                }
            }
            if (workspace is null) throw new UsageException("Give the workspace folder: anwebte-cli run <workspace> --collection <name>.");
            if (collection is null) throw new UsageException("Give the collection to run with --collection <name>.");
            return new Options(workspace, collection, folder, exclude, environment, iterations, data, delay, bail, reporters, outDir, secrets, insecure, timeout, verbose);
        }
    }

    sealed class IdentityProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain;
        public byte[] Unprotect(byte[] cipher) => cipher;
    }

    static string Normalize(string name) => new(name.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    static async Task<int> Mock(string[] a, TextWriter output, CancellationToken ct)
    {
        string? workspace = null, collectionName = null;
        int? port = null;
        var delay = 0;
        for (var i = 0; i < a.Length; i++)
        {
            string Value() => i + 1 < a.Length ? a[++i] : throw new UsageException($"{a[i]} needs a value.");
            int Number(string name)
            {
                var v = Value();
                return int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new UsageException($"{name} takes a whole number, not \"{v}\".");
            }
            switch (a[i])
            {
                case "--collection": collectionName = Value(); break;
                case "--port": port = Number("--port"); break;
                case "--delay": delay = Number("--delay"); break;
                default:
                    if (a[i].StartsWith('-') || workspace is not null) throw new UsageException($"Unknown option \"{a[i]}\".");
                    workspace = a[i];
                    break;
            }
        }
        if (workspace is null || collectionName is null || port is not (> 0 and < 65536)) throw new UsageException("mock needs <workspace>, --collection and --port (1-65535).");
        var root = Path.GetFullPath(workspace);
        if (!File.Exists(Path.Combine(root, "anwebte.piml"))) throw new UsageException($"\"{workspace}\" is not an ANWEBTE workspace (no anwebte.piml there).");
        var ws = WorkspaceStore.Open(root);
        var collection = ws.Collections.FirstOrDefault(c => string.Equals(c.Name, collectionName, StringComparison.OrdinalIgnoreCase) || c.Slug == collectionName)
            ?? throw new UsageException($"There is no collection \"{collectionName}\". Collections: {string.Join(", ", ws.Collections.Select(c => c.Name))}.");
        var vault = SecretVault.Load(Path.Combine(Path.GetTempPath(), "anwebte-cli-mock-" + Guid.NewGuid().ToString("N") + ".bin"), new IdentityProtector());
        var store = new WorkspaceStore(ws, vault);
        await using var server = new Anwebte.Mock.MockServer(new MockDef(collection.Name, collection.Slug, port.Value, Math.Clamp(delay, 0, 600_000)),
            () => Anwebte.Mock.MockCandidate.FromCollection(collection, store));
        try { await server.StartAsync(); }
        catch (Anwebte.Mock.MockException e) { throw new UsageException(e.Message); }
        server.Log.Added += c => output.WriteLine($"{c.At:HH:mm:ss} {c.Method} {c.Path} -> {c.Status} {c.Matched ?? "(no match)"}");
        output.WriteLine($"Mocking {collection.Name} on {server.Url} (Ctrl+C to stop)");
        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) { }
        output.WriteLine("Stopped.");
        return 0;
    }

    static int Docs(string[] a, TextWriter output)
    {
        string? workspace = null, collectionName = null, outFile = null;
        for (var i = 0; i < a.Length; i++)
        {
            string Value() => i + 1 < a.Length ? a[++i] : throw new UsageException($"{a[i]} needs a value.");
            switch (a[i])
            {
                case "--collection": collectionName = Value(); break;
                case "--out": outFile = Value(); break;
                default:
                    if (a[i].StartsWith('-') || workspace is not null) throw new UsageException($"Unknown option \"{a[i]}\".");
                    workspace = a[i];
                    break;
            }
        }
        if (workspace is null || collectionName is null || outFile is null) throw new UsageException("docs needs <workspace>, --collection and --out.");
        var root = Path.GetFullPath(workspace);
        if (!File.Exists(Path.Combine(root, "anwebte.piml"))) throw new UsageException($"\"{workspace}\" is not an ANWEBTE workspace (no anwebte.piml there).");
        var ws = WorkspaceStore.Open(root);
        var collection = ws.Collections.FirstOrDefault(c => string.Equals(c.Name, collectionName, StringComparison.OrdinalIgnoreCase) || c.Slug == collectionName)
            ?? throw new UsageException($"There is no collection \"{collectionName}\". Collections: {string.Join(", ", ws.Collections.Select(c => c.Name))}.");
        // The docs never read secrets: an empty, throwaway vault.
        var vault = SecretVault.Load(Path.Combine(Path.GetTempPath(), "anwebte-cli-docs-" + Guid.NewGuid().ToString("N") + ".bin"), new IdentityProtector());
        var html = Anwebte.Core.Docs.DocsGenerator.Generate(collection, new WorkspaceStore(ws, vault));
        var full = Path.GetFullPath(outFile);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, html);
        output.WriteLine($"Wrote the documentation of {collection.Name} to {full}");
        return 0;
    }

    static async Task<int> RunCollection(Options o, TextWriter output, IReadOnlyDictionary<string, string> env, string temp, CancellationToken ct)
    {
        var root = Path.GetFullPath(o.Workspace);
        if (!File.Exists(Path.Combine(root, "anwebte.piml"))) throw new UsageException($"\"{o.Workspace}\" is not an ANWEBTE workspace (no anwebte.piml there).");
        var ws = WorkspaceStore.Open(root);

        var collection = ws.Collections.FirstOrDefault(c => string.Equals(c.Name, o.Collection, StringComparison.OrdinalIgnoreCase) || c.Slug == o.Collection)
            ?? throw new UsageException($"There is no collection \"{o.Collection}\". Collections: {string.Join(", ", ws.Collections.Select(c => c.Name))}.");
        FolderItem start = collection;
        if (!string.IsNullOrEmpty(o.Folder))
            start = ws.Find(collection.RelativePath + "/" + o.Folder.Trim('/')) as FolderItem
                ?? throw new UsageException($"There is no folder \"{o.Folder}\" in \"{collection.Name}\".");
        var requests = Requests(start, o.Exclude).ToList();
        if (requests.Count == 0) throw new UsageException("There are no requests to run.");

        EnvironmentDef? environment = null;
        if (o.Environment is not null)
            environment = ws.Environments.FirstOrDefault(e => string.Equals(e.Name, o.Environment, StringComparison.OrdinalIgnoreCase) || e.Slug == o.Environment)
                ?? throw new UsageException($"There is no environment \"{o.Environment}\". Environments: {string.Join(", ", ws.Environments.Select(e => e.Name))}.");

        List<IReadOnlyDictionary<string, string>>? data = null;
        if (o.Data is not null) data = File.Exists(o.Data) ? DataFile.Load(Path.GetFullPath(o.Data), null) : DataFile.Load(o.Data, root);

        // Secrets: a fresh, temporary vault filled from the environment and the --secrets file; never the app's vault.
        Directory.CreateDirectory(temp);
        var vault = SecretVault.Load(Path.Combine(temp, "vault.bin"), new IdentityProtector());
        var fromFile = o.Secrets is null ? new Dictionary<string, string>() : ReadSecrets(o.Secrets);
        var mask = new SecretMask();
        var secretKeys = new HashSet<string>(StringComparer.Ordinal);
        string? SecretFor(string key)
        {
            var n = Normalize(key);
            var value = env.TryGetValue("ANWEBTE_SECRET_" + n, out var v) ? v : fromFile.TryGetValue(n, out var f) ? f : null;
            mask.Add(value);
            return value;
        }
        var missing = new List<string>();
        void Fill(IEnumerable<VariableDef> defs, Func<string, string> vaultKey)
        {
            foreach (var d in defs.Where(d => d.Secret && d.Enabled))
            {
                secretKeys.Add(d.Key);
                if (SecretFor(d.Key) is { } v) vault.Set(vaultKey(d.Key), v); else missing.Add(d.Key);
            }
        }
        Fill(ws.Globals, SecretKeys.Global);
        if (environment is not null) Fill(environment.Variables, k => SecretKeys.Env(environment.Slug, k));
        foreach (var f in ws.AllItems().OfType<FolderItem>()) Fill(f.Variables, k => SecretKeys.Var(f.RelativePath, k));

        foreach (var r in requests)
        {
            if (o.Insecure) r.Spec.Settings.VerifyTls = false;
            if (o.Timeout is { } t) r.Spec.Settings.TimeoutMs = t;
        }

        string Mask(string s) => mask.Mask(s);
        void Say(string line = "") => output.WriteLine(Mask(line));

        Say($"ANWEBTE {Version} · {collection.Name}{(start != collection ? " / " + start.Name : "")}{(environment is null ? "" : " · environment " + environment.Name)}");
        foreach (var m in missing.Distinct()) Say($"  note: no value for the secret variable \"{m}\" (set ANWEBTE_SECRET_{Normalize(m)} or use --secrets)");

        var jar = new CookieJar();
        var store = new WorkspaceStore(ws, vault);
        var engine = new HttpEngine(jar, Path.Combine(temp, "bodies"));
        var scripts = new JintScriptEngine();
        var grpc = new Anwebte.Protocols.Grpc.GrpcResolver(root);
        var pipeline = new SendPipeline(scripts, engine, vault, jar, root, store.LoadSnapshot, new Anwebte.Protocols.Grpc.GrpcSender(engine, vault, root, grpc), new ContractCheck(root));
        // A value a script gives a secret-declared variable during the run is a secret too.
        var runner = new CollectionRunner(pipeline, ws, new LocalState(), vault,
            onChange: c => { if (secretKeys.Contains(c.Key)) mask.Add(c.Value); },
            streams: new StreamStepRunner(engine, scripts, vault, jar, root, grpc));
        var iterations = o.Iterations ?? (data is { Count: > 0 } ? data.Count : 1);
        var cli = o.Reporters.Contains("cli");
        var lastIteration = -1;
        var progress = new SyncProgress(step =>
        {
            if (!cli) return;
            if (iterations > 1 && step.Iteration != lastIteration) { Say($"\niteration {step.Iteration + 1}/{iterations}"); lastIteration = step.Iteration; }
            var status = step.Skipped ? "skipped" : step.Error ?? $"{step.Status} {step.Reason}".Trim();
            Say($"→ {step.Name}");
            Say($"  {step.Method} {step.Url} [{status}, {Size(step.Bytes)}, {step.Ms:0} ms]");
            if (o.Verbose) foreach (var c in step.Console) Say($"  │ {c.Level,-5} {c.Text}");
            foreach (var t in step.Tests)
            {
                Say($"  {(t.Skipped ? "SKIP" : t.Passed ? "PASS" : "FAIL")}  {t.Name}");
                if (!t.Passed && !t.Skipped && t.Error is not null) Say($"        {t.Error}");
            }
        });

        var result = await runner.RunAsync(new RunOptions(requests.Select(r => r.RelativePath).ToList(), iterations, o.Delay, o.Bail,
            KeepVariableValues: false, data, Environment: environment), progress, ct);

        Say();
        if (result.Cancelled) Say("The run was cancelled.");
        if (result.StoppedReason is not null) Say(result.StoppedReason);
        Say($"{result.Steps.Count} request{(result.Steps.Count == 1 ? "" : "s")}, {result.RequestsFailed} failed · {result.TestsPassed} of {result.TestsTotal} tests passed · {result.Duration.TotalSeconds:0.0} s");

        var reports = o.Reporters.Where(r => r != "cli").ToList();
        if (reports.Count > 0)
        {
            Directory.CreateDirectory(o.Out);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var masked = mask.Mask(result);
            foreach (var r in reports)
            {
                var (ext, text) = r switch
                {
                    "json" => (".json", JsonReport.Write(masked)),
                    "junit" => (".xml", JUnitReport.Write(masked)),
                    _ => (".html", HtmlReport.Write(masked)),
                };
                var file = Path.Combine(o.Out, $"{collection.Slug}-{stamp}{ext}");
                File.WriteAllText(file, Mask(text));
                Say($"report: {file}");
            }
        }
        return result.Passed ? 0 : 1;
    }

    static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1048576.0:0.#} MB";

    /// <summary>Requests of a folder, depth first in the folder's order, without excluded folders (by name or folder name).</summary>
    static IEnumerable<RequestItem> Requests(FolderItem folder, List<string> exclude)
    {
        foreach (var c in folder.Children)
        {
            if (c is RequestItem r) yield return r;
            else if (c is FolderItem f && !exclude.Any(x => string.Equals(x, f.Name, StringComparison.OrdinalIgnoreCase) || x == f.Slug))
                foreach (var inner in Requests(f, exclude)) yield return inner;
        }
    }

    /// <summary>The --secrets file: <c>(secrets)</c> then one <c>(name) value</c> per line.</summary>
    static Dictionary<string, string> ReadSecrets(string file)
    {
        if (!File.Exists(file)) throw new UsageException($"The secrets file \"{file}\" was not found.");
        var root = Piml.Piml.Parse(File.ReadAllText(file));
        var secrets = Obj(root, "secrets") ?? throw new UsageException($"\"{file}\" has no (secrets) section.");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in secrets) if (Scalar(v) is { } s) map[Normalize(k)] = s;
        return map;
    }

    /// <summary>Reports progress on the runner's thread, in order (Progress&lt;T&gt; would post to the thread pool).</summary>
    sealed class SyncProgress(Action<RunStep> report) : IProgress<RunStep>
    {
        readonly object _gate = new();
        public void Report(RunStep value) { lock (_gate) report(value); }
    }
}
