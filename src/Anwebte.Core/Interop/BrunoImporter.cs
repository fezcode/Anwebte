using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

public sealed record BruPair(string Key, string Value, bool Enabled);

/// <summary>
/// A Bruno .bru file: named blocks. Dictionary blocks hold "key: value" lines (a leading ~ disables one), text blocks
/// (bodies, scripts, tests, docs) hold raw text indented by two spaces, list blocks hold [ names ].
/// </summary>
public sealed class BruFile
{
    readonly Dictionary<string, List<string>> _blocks = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => _blocks.Keys;
    public bool Has(string name) => _blocks.ContainsKey(name);

    public static BruFile Parse(string text)
    {
        var file = new BruFile();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) continue;
            var m = Regex.Match(line, @"^([A-Za-z0-9_:\-]+)\s*([\{\[])\s*(.*)$");
            if (!m.Success) throw new ImportException($"Line {i + 1} is not the start of a block: {line.Trim()}");
            var name = m.Groups[1].Value;
            var close = m.Groups[2].Value == "{" ? "}" : "]";
            var body = new List<string>();
            // A one-line list: vars:secret [ a, b ]
            if (close == "]" && m.Groups[3].Value.TrimEnd().EndsWith(']'))
            {
                body.AddRange(m.Groups[3].Value.TrimEnd().TrimEnd(']').Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
                file._blocks[name] = body;
                continue;
            }
            var closed = false;
            for (i++; i < lines.Length; i++)
            {
                if (lines[i].TrimEnd() == close) { closed = true; break; }
                body.Add(lines[i]);
            }
            if (!closed) throw new ImportException($"The block \"{name}\" is not closed.");
            file._blocks[name] = body;
        }
        return file;
    }

    /// <summary>Raw text with the two-space indent removed.</summary>
    public string Text(string name) => _blocks.TryGetValue(name, out var b)
        ? string.Join("\n", b.Select(l => l.StartsWith("  ", StringComparison.Ordinal) ? l[2..] : l.TrimStart())).Trim('\n') : "";

    public IReadOnlyList<BruPair> Pairs(string name)
    {
        if (!_blocks.TryGetValue(name, out var b)) return [];
        var pairs = new List<BruPair>();
        foreach (var raw in b)
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            var enabled = !l.StartsWith('~');
            if (!enabled) l = l[1..];
            var colon = l.IndexOf(':');
            if (colon < 0) continue;
            pairs.Add(new BruPair(l[..colon].Trim(), l[(colon + 1)..].Trim(), enabled));
        }
        return pairs;
    }

    public IReadOnlyDictionary<string, string> Dict(string name) =>
        Pairs(name).Where(p => p.Enabled).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value);

    public IReadOnlyList<string> List(string name) => _blocks.TryGetValue(name, out var b)
        ? b.SelectMany(l => l.Split(',')).Select(x => x.Trim().Trim('[', ']').Trim()).Where(x => x.Length > 0).ToList() : [];
}

/// <summary>
/// A Bruno collection folder (bruno.json, .bru requests, sub-folders, environments/*.bru) as a collection. Bruno
/// script and test APIs are translated to pm.* for the common calls (with a note to review them); assert blocks become checks.
/// </summary>
public static class BrunoImporter
{
    static readonly string[] Methods = ["get", "post", "put", "delete", "patch", "options", "head"];

    public static ImportReport Import(string folder, WorkspaceStore store) => Credentials.Guard(() => ImportCore(folder, store));

    sealed class Context(string root, CollectionItem collection, ImportReport report)
    {
        public string Root { get; } = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        public CollectionItem Collection { get; } = collection;
        public ImportReport Report { get; } = report;
        public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);
        public bool Translated;
    }

    static ImportReport ImportCore(string folder, WorkspaceStore store)
    {
        var config = Path.Combine(folder, "bruno.json");
        if (!File.Exists(config)) throw new ImportException("This folder is not a Bruno collection (no bruno.json).");
        string name;
        try
        {
            var root = JsonDocument.Parse(File.ReadAllText(config)).RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ImportException("bruno.json is not a Bruno collection file.");
            name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "Bruno" : "Bruno";
        }
        catch (JsonException e) { throw new ImportException("bruno.json is not valid JSON: " + e.Message, e); }
        var report = new ImportReport();
        var collection = store.CreateCollection(name);
        report.Collections++;
        var ctx = new Context(folder, collection, report);
        if (File.Exists(Path.Combine(folder, "collection.bru"))) ApplyFolder(collection, BruFile.Parse(File.ReadAllText(Path.Combine(folder, "collection.bru"))), ctx);
        store.SaveFolder(collection);
        Fill(collection, folder, store, ctx);
        store.SaveFolder(collection);
        var translated = ctx.Translated;
        var envDir = Path.Combine(folder, "environments");
        if (Directory.Exists(envDir))
            foreach (var file in Directory.GetFiles(envDir, "*.bru").Order(StringComparer.OrdinalIgnoreCase))
            {
                var bru = BruFile.Parse(File.ReadAllText(file));
                var env = store.CreateEnvironment(Path.GetFileNameWithoutExtension(file));
                // A secret-looking value is kept as a secret (vaulted), not written into the environment file.
                foreach (var p in bru.Pairs("vars")) env.Variables.Add(new VariableDef(p.Key, p.Value, Credentials.IsSecretName(p.Key) && p.Value.Length > 0, p.Enabled));
                // Bruno keeps secret values on the machine that set them, not in the file: the names come over, empty.
                foreach (var s in bru.List("vars:secret")) env.Variables.Add(new VariableDef(s, "", true));
                store.SaveEnvironment(env);
                report.Environments++;
            }
        if (translated) report.Warnings.Add("Bruno scripts and tests were translated to the pm API for common calls; review them.");
        return report;
    }

    static void Fill(FolderItem target, string dir, WorkspaceStore store, Context ctx)
    {
        var report = ctx.Report;
        var requests = new List<(int Seq, string Name, RequestSpec Spec)>();
        foreach (var file in Directory.GetFiles(dir, "*.bru"))
        {
            var fileName = Path.GetFileName(file);
            if (fileName is "folder.bru" or "collection.bru") continue;
            BruFile bru;
            try { bru = BruFile.Parse(File.ReadAllText(file)); }
            catch (ImportException e) { report.Warnings.Add($"{fileName}: {e.Message}"); continue; }
            var meta = bru.Dict("meta");
            if (meta.GetValueOrDefault("type") is { } type && type != "http" && type != "graphql") { report.Warnings.Add($"Left out {fileName} ({type})."); continue; }
            var spec = Request(bru, dir, ctx);
            Credentials.Sift(spec, ctx.Collection, ctx.Secrets, report);
            requests.Add((int.TryParse(meta.GetValueOrDefault("seq"), out var seq) ? seq : int.MaxValue, meta.GetValueOrDefault("name") ?? Path.GetFileNameWithoutExtension(file), spec));
        }
        foreach (var (_, n, spec) in requests.OrderBy(r => r.Seq).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            store.CreateRequest(target, n, spec);
            report.Requests++;
        }
        foreach (var sub in Directory.GetDirectories(dir).Order(StringComparer.OrdinalIgnoreCase))
        {
            var subName = Path.GetFileName(sub);
            if (target is CollectionItem && subName.Equals("environments", StringComparison.OrdinalIgnoreCase)) continue;
            if (subName.StartsWith('.') || subName == "node_modules") continue;
            var f = store.CreateFolder(target, subName);
            report.Folders++;
            if (File.Exists(Path.Combine(sub, "folder.bru")))
            {
                var bru = BruFile.Parse(File.ReadAllText(Path.Combine(sub, "folder.bru")));
                if (bru.Dict("meta").GetValueOrDefault("name") is { Length: > 0 } fn) f.Name = fn;
                ApplyFolder(f, bru, ctx);
            }
            store.SaveFolder(f);
            Fill(f, sub, store, ctx);
        }
    }

    static void ApplyFolder(FolderItem f, BruFile bru, Context ctx)
    {
        var report = ctx.Report;
        if (bru.Text("docs") is { Length: > 0 } docs) f.Description = docs;
        if (Auth(bru, bru.Names.FirstOrDefault(n => n.StartsWith("auth:", StringComparison.Ordinal))?[5..], report) is { } a) f.Auth = a;
        foreach (var p in bru.Pairs("vars:pre-request")) f.Variables.Add(new VariableDef(p.Key, p.Value, Credentials.IsSecretName(p.Key) && p.Value.Length > 0, p.Enabled));
        foreach (var h in bru.Pairs("headers"))
            report.Warnings.Add($"Folder header {h.Key} was not imported (ANWEBTE sets headers per request).");
    }

    static RequestSpec Request(BruFile bru, string dir, Context ctx)
    {
        var report = ctx.Report;
        var method = Methods.FirstOrDefault(bru.Has) ?? "get";
        var line = bru.Dict(method);
        var spec = new RequestSpec { Method = method.ToUpperInvariant(), Url = line.GetValueOrDefault("url") ?? "" };
        // The URL keeps its query; the query block says which parameters are on.
        var q = spec.Url.IndexOf('?');
        if (q >= 0 && bru.Has("params:query")) spec.Url = spec.Url[..q];
        foreach (var p in bru.Pairs("params:query")) spec.Params.Add(new KeyValueRow(p.Key, p.Value, p.Enabled));
        foreach (var p in bru.Pairs("params:path")) spec.PathVariables.Add(new KeyValueRow(p.Key, p.Value, p.Enabled));
        foreach (var h in bru.Pairs("headers")) spec.Headers.Add(new KeyValueRow(h.Key, h.Value, h.Enabled));
        spec.Body = Body(bru, line.GetValueOrDefault("body") ?? "none", dir, ctx);
        var authMode = line.GetValueOrDefault("auth") ?? "none";
        spec.Auth = authMode switch
        {
            "inherit" => new AuthSpec { Type = "inherit" },
            "none" => new AuthSpec { Type = "noauth" },
            _ => Auth(bru, authMode, report) ?? new AuthSpec { Type = "noauth" },
        };
        spec.Description = bru.Text("docs");

        var pre = new StringBuilder();
        foreach (var v in bru.Pairs("vars:pre-request").Where(v => v.Enabled))
        {
            // A secret-named value becomes a secret collection variable (vaulted), not a literal in the script.
            var value = Credentials.IsSecretName(v.Key) && v.Value.Length > 0 && !v.Value.Contains("{{")
                ? $"pm.variables.replaceIn({JsonSerializer.Serialize("{{" + Credentials.VariableFor(v.Key, v.Value, ctx.Collection, ctx.Secrets, report) + "}}")})"
                : JsonSerializer.Serialize(v.Value);
            pre.AppendLine($"pm.variables.set({JsonSerializer.Serialize(v.Key)}, {value});");
        }
        if (bru.Text("script:pre-request") is { Length: > 0 } preScript) { pre.AppendLine(Translate(preScript)); ctx.Translated = true; }
        spec.Scripts.Pre = pre.ToString().Trim();
        var test = new StringBuilder();
        if (bru.Text("script:post-response") is { Length: > 0 } post) { test.AppendLine(Translate(post)); ctx.Translated = true; }
        if (bru.Text("tests") is { Length: > 0 } tests) { test.AppendLine(Translate(tests)); ctx.Translated = true; }
        foreach (var v in bru.Pairs("vars:post-response").Where(v => v.Enabled))
            test.AppendLine($"pm.variables.set({JsonSerializer.Serialize(v.Key)}, {Translate(v.Value)});");
        spec.Scripts.Test = test.ToString().Trim();
        spec.Assertions = bru.Pairs("assert").Select(Assertion).OfType<Assertion>().ToList();
        return spec;
    }

    /// <summary>A @file(...) row is kept only when the file is inside the imported folder (it is uploaded on send).</summary>
    static string FileRow(string spec, string dir, Context ctx)
    {
        var raw = spec.Split('|')[0].Trim();
        var full = Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(dir, raw));
        if (!Path.IsPathRooted(raw) && !raw.StartsWith(@"\\", StringComparison.Ordinal) && full.StartsWith(ctx.Root, StringComparison.OrdinalIgnoreCase)) return full;
        ctx.Report.Warnings.Add($"Cleared a file field that pointed outside the collection folder ({raw}): pick the file again.");
        return "";
    }

    static RequestBody Body(BruFile bru, string mode, string dir, Context ctx) => mode switch
    {
        "json" => new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = bru.Text("body:json") },
        "xml" => new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Xml, Raw = bru.Text("body:xml") },
        "text" => new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Text, Raw = bru.Text("body:text") },
        "formUrlEncoded" => new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = bru.Pairs("body:form-urlencoded").Select(p => new KeyValueRow(p.Key, p.Value, p.Enabled)).ToList() },
        "multipartForm" => new RequestBody
        {
            Mode = BodyMode.FormData,
            FormData = bru.Pairs("body:multipart-form").Select(p =>
            {
                var file = Regex.Match(p.Value, @"^@file\((.*)\)$");
                return file.Success
                    ? new FormRow(p.Key, FileRow(file.Groups[1].Value, dir, ctx), FormRowKind.File, p.Enabled)
                    : new FormRow(p.Key, p.Value, FormRowKind.Text, p.Enabled);
            }).ToList(),
        },
        "graphql" => new RequestBody { Mode = BodyMode.GraphQL, GraphQLQuery = bru.Text("body:graphql"), GraphQLVariables = bru.Text("body:graphql:vars") },
        _ => new RequestBody(),
    };

    static AuthSpec? Auth(BruFile bru, string? mode, ImportReport report)
    {
        if (mode is null) return null;
        var d = bru.Dict("auth:" + mode);
        var a = new AuthSpec();
        void Set(string field, string key)
        {
            var v = d.GetValueOrDefault(key) ?? "";
            a.Fields[field] = v;
            if (v.Length > 0 && RequestFileCodec.IsVaulted(field, v)) report.SecretsMoved++;
        }
        switch (mode)
        {
            case "bearer": a.Type = "bearer"; Set("token", "token"); return a;
            case "basic": a.Type = "basic"; Set("username", "username"); Set("password", "password"); return a;
            case "digest": a.Type = "digest"; Set("username", "username"); Set("password", "password"); return a;
            case "ntlm": a.Type = "ntlm"; Set("username", "username"); Set("password", "password"); Set("domain", "domain"); return a;
            case "apikey":
                a.Type = "apikey"; Set("key", "key"); Set("value", "value");
                a.Fields["in"] = d.GetValueOrDefault("placement") == "queryparams" ? "query" : "header";
                return a;
            case "awsv4":
                a.Type = "awsv4"; Set("access_key", "accessKeyId"); Set("secret_key", "secretAccessKey"); Set("session_token", "sessionToken");
                Set("service", "service"); Set("region", "region"); return a;
            case "oauth2":
                a.Type = "oauth2";
                a.Fields["grant"] = d.GetValueOrDefault("grant_type") switch { "client_credentials" => "client_credentials", "password" => "password", "implicit" => "implicit", _ => "authorization_code" };
                Set("auth_url", "authorization_url"); Set("access_token_url", "access_token_url"); Set("client_id", "client_id");
                Set("client_secret", "client_secret"); Set("scope", "scope"); return a;
            default:
                report.Warnings.Add($"Left out a {mode} auth (not mapped).");
                return null;
        }
    }

    /// <summary>Bruno's script and test API, for the common calls, as pm.*.</summary>
    static string Translate(string js)
    {
        var s = js;
        (string, string)[] map =
        [
            ("res.getStatus()", "pm.response.code"), ("res.status", "pm.response.code"),
            ("res.getBody()", "pm.response.json()"), ("res.body", "pm.response.json()"),
            ("res.getHeader(", "pm.response.headers.get("), ("res.getResponseTime()", "pm.response.responseTime"),
            ("req.setHeader(", "pm.request.headers.upsert_bru("), ("req.getUrl()", "pm.request.url.toString()"),
            ("bru.setVar(", "pm.collectionVariables.set("), ("bru.getVar(", "pm.collectionVariables.get("),
            ("bru.setEnvVar(", "pm.environment.set("), ("bru.getEnvVar(", "pm.environment.get("),
            ("bru.setNextRequest(", "pm.execution.setNextRequest("),
        ];
        foreach (var (from, to) in map) s = s.Replace(from, to, StringComparison.Ordinal);
        // req.setHeader(name, value) takes two arguments; pm's upsert takes one object.
        s = Regex.Replace(s, @"pm\.request\.headers\.upsert_bru\(([^,]+),\s*([^)]+)\)", "pm.request.headers.upsert({ key: $1, value: $2 })");
        s = Regex.Replace(s, @"(?<![\w.])test\(", "pm.test(");
        s = Regex.Replace(s, @"(?<![\w.])expect\(", "pm.expect(");
        return s;
    }

    /// <summary>A Bruno assert line ("res.status: eq 200") as a check.</summary>
    static Assertion? Assertion(BruPair p)
    {
        var space = p.Value.IndexOf(' ');
        var op = space < 0 ? p.Value : p.Value[..space];
        var expected = space < 0 ? "" : p.Value[(space + 1)..].Trim().Trim('"');
        var mapped = op switch
        {
            "eq" => AssertionOp.Equals, "neq" => AssertionOp.NotEquals, "contains" => AssertionOp.Contains, "notContains" => AssertionOp.NotContains,
            "lt" or "lte" => AssertionOp.LessThan, "gt" or "gte" => AssertionOp.GreaterThan, "isDefined" => AssertionOp.Exists, "isUndefined" => AssertionOp.NotExists,
            "matches" => AssertionOp.Matches, _ => (AssertionOp?)null,
        };
        if (mapped is not { } o) return null;
        return p.Key switch
        {
            "res.status" => new Assertion(AssertionSource.Status, "", o, expected, p.Enabled),
            "res.responseTime" => new Assertion(AssertionSource.Time, "", o, expected, p.Enabled),
            _ when p.Key.StartsWith("res.body", StringComparison.Ordinal) => new Assertion(AssertionSource.JsonPath, "$" + p.Key["res.body".Length..], o, expected, p.Enabled),
            _ when p.Key.StartsWith("res.headers.", StringComparison.Ordinal) => new Assertion(AssertionSource.Header, p.Key["res.headers.".Length..], o, expected, p.Enabled),
            _ => null,
        };
    }
}
