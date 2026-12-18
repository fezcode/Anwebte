using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.Scripting;
using Anwebte.Core.Variables;
using Jint;
using Jint.Native;
using Jint.Native.Object;

namespace Anwebte.Scripting;

/// <summary>The host side of the pm API: the functions pm.js calls, and applying a pre-request script's request changes.</summary>
internal sealed class PmBridge(Engine engine, ScriptRun run, ScriptContext ctx, Libraries libraries, EventLoop loop, CancellationToken token, Action<string, string> log)
{
    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Install()
    {
        var h = (ObjectInstance)engine.Evaluate("({})");
        void Fn(string name, Delegate d) => h.Set(name, JsValue.FromObject(engine, d));
        h.Set("scriptName", run.Name);
        h.Set("eventName", ctx.EventName);
        h.Set("requestName", ctx.RequestName);
        h.Set("requestId", ctx.RequestId);
        h.Set("environmentName", ctx.EnvironmentName is { } en ? en : JsValue.Undefined);
        h.Set("iteration", ctx.Iteration);
        h.Set("iterationCount", ctx.IterationCount);
        Fn("getVar", new Func<string, string, JsValue>(GetVar));
        Fn("setVar", new Action<string, string, JsValue, int>(SetVar));
        Fn("vars", new Func<string, string>(Vars));
        Fn("replaceIn", new Func<string, string>(t => VariableResolver.Resolve(t, ctx.Scopes).Text));
        Fn("request", new Func<string>(RequestJson));
        Fn("queryRows", new Func<string, string>(u => JsonSerializer.Serialize(CurlParser.QueryRows(u).Select(r => new { key = r.Key, value = r.Value }), Json)));
        Fn("response", new Func<string>(ResponseJson));
        Fn("body", new Func<string>(() => ctx.Response is { Body: { IsBinary: false } b } ? b.ReadText(ctx.MaxBodyChars) : ""));
        Fn("test", new Action<string, bool, JsValue, bool>((name, passed, error, skipped) =>
            ctx.Tests.Add(new TestResult(name, passed && !skipped, error.IsString() ? error.AsString() : null, run.Name, skipped))));
        Fn("skip", new Action(() => ctx.SkipRequest = true));
        Fn("next", new Action<JsValue>(n => { ctx.NextRequestSet = true; ctx.NextRequest = n.IsString() ? n.AsString() : null; }));
        Fn("visualize", new Action<string, string>((t, d) => { ctx.VisualizerTemplate = t.Length == 0 ? null : t; ctx.VisualizerData = d; }));
        Fn("require", new Func<string, JsValue>(name => libraries.Require(engine, name)));
        Fn("send", new Action<string, JsValue>(Send));
        Fn("message", new Func<string>(() => ctx.Message is { } m
            ? JsonSerializer.Serialize(new { data = m.Data, type = m.Type, direction = m.Direction, @event = m.Event }, Json) : "null"));
        Fn("socketSend", new Action<string, JsValue>((data, callback) =>
        {
            if (ctx.SocketSend is not { } send) { loop.Track(Task.CompletedTask, () => engine.Invoke(callback, "pm.socket is only available in streaming requests.")); return; }
            var task = send(data);
            loop.Track(task, () => engine.Invoke(callback, task.Exception is { } e ? (e.InnerException ?? e).Message : JsValue.Null));
        }));
        Fn("socketClose", new Action(() => ctx.SocketClose?.Invoke()));
        Fn("cookies", new Func<string>(CookiesJson));
        Fn("jar", new Func<string, string, string, JsValue, string>(Jar));
        engine.SetValue("__h", h);
    }

    static VariableScope? Scope(string name) => name switch
    {
        "global" => VariableScope.Global,
        "collection" => VariableScope.Collection,
        "environment" => VariableScope.Environment,
        "data" => VariableScope.Data,
        "local" => VariableScope.Local,
        _ => null,
    };

    JsValue GetVar(string scope, string key)
    {
        if (scope == "resolve") return ctx.Scopes.TryGet(key, out var v, out _) ? v : JsValue.Undefined;
        return Scope(scope) is { } s && ctx.Scopes.Of(s).TryGetValue(key, out var value) ? value : JsValue.Undefined;
    }

    void SetVar(string scope, string key, JsValue value, int line)
    {
        // pm.variables.set writes the local scope; "resolve" is read-only.
        var s = Scope(scope) ?? VariableScope.Local;
        if (s == VariableScope.Data) return;
        var text = value.IsString() ? value.AsString() : null;
        if (text is null) ctx.Scopes.Of(s).Remove(key);
        else ctx.Scopes.Of(s)[key] = text;
        ctx.Changes.Add(new VariableChange(s, key, text, run.Name, line));
    }

    string Vars(string scope)
    {
        var o = new JsonObject();
        if (scope == "resolve")
        {
            foreach (var s in VariableScopes.Precedence.Reverse())
                foreach (var (k, v) in ctx.Scopes.Of(s)) o[k] = v;
        }
        else if (Scope(scope) is { } s)
        {
            foreach (var (k, v) in ctx.Scopes.Of(s)) o[k] = v;
        }
        return o.ToJsonString(Json);
    }

    static string Mode(BodyMode m) => m switch
    {
        BodyMode.Raw => "raw", BodyMode.UrlEncoded => "urlencoded", BodyMode.FormData => "formdata",
        BodyMode.Binary => "file", BodyMode.GraphQL => "graphql", _ => "none",
    };

    static BodyMode Mode(string? m) => m switch
    {
        "raw" => BodyMode.Raw, "urlencoded" => BodyMode.UrlEncoded, "formdata" => BodyMode.FormData,
        "file" => BodyMode.Binary, "graphql" => BodyMode.GraphQL, _ => BodyMode.None,
    };

    string RequestJson()
    {
        var r = ctx.Request;
        static object Row(KeyValueRow k) => new { key = k.Key, value = k.Value, disabled = !k.Enabled, description = k.Description };
        return JsonSerializer.Serialize(new
        {
            method = r.Method,
            url = r.Url,
            @params = r.Params.Select(Row),
            headers = r.Headers.Select(Row),
            body = new
            {
                mode = Mode(r.Body.Mode),
                raw = r.Body.Raw,
                language = r.Body.Language.ToString().ToLowerInvariant(),
                urlencoded = r.Body.UrlEncoded.Select(Row),
                formdata = r.Body.FormData.Select(f => new { key = f.Key, value = f.Kind == FormRowKind.File ? "" : f.Value, src = f.Kind == FormRowKind.File ? f.Value : null,
                    type = f.Kind == FormRowKind.File ? "file" : "text", disabled = !f.Enabled, description = f.Description }),
            },
            auth = new { type = r.Auth.Type },
        }, Json);
    }

    /// <summary>pm.response without its body: pm.js reads the body through body() only when a script asks for it.</summary>
    string ResponseJson() => ctx.Response is { IsError: false } r ? ResponseJson(r, includeBody: false) : "null";

    string ResponseJson(Core.Http.ResponseResult r, bool includeBody = true)
    {
        string? body = !includeBody ? null : r.Body is { IsBinary: false } b ? b.ReadText(ctx.MaxBodyChars) : "";
        var cookies = r.Headers.Where(h => h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)).Select(h =>
        {
            var nv = h.Value.Split(';')[0];
            var eq = nv.IndexOf('=');
            return new { key = eq < 0 ? nv.Trim() : nv[..eq].Trim(), name = eq < 0 ? nv.Trim() : nv[..eq].Trim(), value = eq < 0 ? "" : nv[(eq + 1)..].Trim() };
        });
        return JsonSerializer.Serialize(new
        {
            code = r.Status ?? 0,
            reason = r.Reason,
            headers = r.Headers.Select(h => new { key = h.Key, value = h.Value }),
            body,
            time = (long)Math.Round(r.Timings.Total.TotalMilliseconds),
            size = r.Body?.Length ?? 0,
            cookies,
        }, Json);
    }

    // ---- pm.sendRequest ----

    /// <summary>Starts a request through the host and calls back (err, responseJson) on the event loop when it ends.</summary>
    void Send(string json, JsValue callback)
    {
        void Call(JsValue err, JsValue res) => engine.Invoke(callback, err, res);
        if (ctx.SendRequest is not { } send)
        {
            loop.Track(Task.CompletedTask, () => Call("pm.sendRequest is not available here.", JsValue.Undefined));
            return;
        }
        RequestSpec spec;
        try { spec = SendSpec(json); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            loop.Track(Task.CompletedTask, () => Call("pm.sendRequest: " + e.Message, JsValue.Undefined));
            return;
        }
        var task = send(spec, token);
        loop.Track(task, () =>
        {
            if (task.IsCanceled) throw new OperationCanceledException(token);
            if (task.Exception is { } ex) { Call(ex.InnerException?.Message ?? ex.Message, JsValue.Undefined); return; }
            using var result = new DisposableResult(task.Result);
            if (task.Result.IsError) Call(task.Result.ErrorMessage ?? "The request failed.", JsValue.Undefined);
            else Call(JsValue.Null, ResponseJson(task.Result));
        });
    }

    sealed class DisposableResult(Core.Http.ResponseResult r) : IDisposable { public void Dispose() => r.Body?.Dispose(); }

    /// <summary>A Postman request object (or URL) as pm.js normalized it: {url, method, header:[{key,value}], body:{mode,…}}.</summary>
    static RequestSpec SendSpec(string json)
    {
        var o = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("the request must be a URL or an object");
        var spec = new RequestSpec { Method = ((string?)o["method"] ?? "GET").ToUpperInvariant(), Url = (string?)o["url"] ?? "" };
        if (spec.Url.Length == 0) throw new FormatException("the request has no url");
        spec.Params = CurlParser.QueryRows(spec.Url);
        if (o["header"] is JsonArray hs)
            spec.Headers = hs.OfType<JsonObject>().Where(h => !((bool?)h["disabled"] ?? false))
                .Select(h => new KeyValueRow((string?)h["key"] ?? "", (string?)h["value"] ?? "")).ToList();
        if (o["body"] is JsonObject b)
        {
            spec.Body.Mode = Mode((string?)b["mode"]);
            spec.Body.Raw = (string?)b["raw"] ?? "";
            static List<KeyValueRow> Rows(JsonNode? n) => n is JsonArray a ? a.OfType<JsonObject>().Where(i => !((bool?)i["disabled"] ?? false))
                .Select(i => new KeyValueRow((string?)i["key"] ?? "", (string?)i["value"] ?? "")).ToList() : [];
            spec.Body.UrlEncoded = Rows(b["urlencoded"]);
            spec.Body.FormData = Rows(b["formdata"]).Select(r => new FormRow(r.Key, r.Value)).ToList();
            if (spec.Body.Mode == BodyMode.Raw && spec.Body.Raw.TrimStart().StartsWith('{')) spec.Body.Language = RawLanguage.Json;
        }
        return spec;
    }

    // ---- pm.cookies ----

    Uri? RequestUri()
    {
        var url = ctx.Response?.ResolvedUrl is { Length: > 0 } u ? u : VariableResolver.Resolve(ctx.Request.Url, ctx.Scopes).Text;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;
    }

    static List<(string Name, string Value)> Parse(string? header) => (header ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.IndexOf('=') is var eq and >= 0 ? (p[..eq], p[(eq + 1)..]) : (p, "")).ToList();

    string CookiesJson()
    {
        var uri = RequestUri();
        var list = ctx.Cookies is { } jar && uri is not null ? Parse(jar.HeaderFor(uri)) : [];
        return JsonSerializer.Serialize(list.Select(c => new { key = c.Name, name = c.Name, value = c.Value }), Json);
    }

    /// <summary>
    /// pm.cookies.jar(): set/get/getAll/unset/clear. Scripts may touch only the current request's host, so a script from an
    /// imported collection cannot read or plant cookies for other sites. Returns JSON: {error} or {value}.
    /// </summary>
    string Jar(string op, string url, string name, JsValue value)
    {
        string Error(string message) => JsonSerializer.Serialize(new { error = message }, Json);
        if (ctx.Cookies is not { } jar) return Error("there is no cookie jar here");
        if (!Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var target)) return Error($"\"{url}\" is not a URL");
        if (RequestUri() is not { } current || !string.Equals(current.Host, target.Host, StringComparison.OrdinalIgnoreCase))
            return Error($"scripts may use the cookie jar for only the current request's host ({RequestUri()?.Host ?? "none"}), not {target.Host}");
        switch (op)
        {
            case "set":
                jar.Store(target, [$"{name}={(value.IsString() ? value.AsString() : value.ToString())}; Path=/"]);
                return JsonSerializer.Serialize(new { value = (string?)null }, Json);
            case "get":
                var found = Parse(jar.HeaderFor(target)).Where(c => c.Name == name).Select(c => c.Value).FirstOrDefault();
                return JsonSerializer.Serialize(new { value = found }, Json);
            case "getAll":
                return JsonSerializer.Serialize(new { value = Parse(jar.HeaderFor(target)).Select(c => new { name = c.Name, value = c.Value }) }, Json);
            case "unset":
                foreach (var c in jar.All().Where(c => c.Name == name && target.Host.EndsWith(c.Domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase)).ToList())
                    jar.Delete(c.Domain, c.Name);
                return JsonSerializer.Serialize(new { value = (string?)null }, Json);
            case "clear":
                foreach (var c in jar.All().Where(c => target.Host.EndsWith(c.Domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase)).ToList())
                    jar.Delete(c.Domain, c.Name);
                return JsonSerializer.Serialize(new { value = (string?)null }, Json);
            default:
                return Error("unknown cookie jar operation " + op);
        }
    }

    /// <summary>Applies the state pm.js reports after the script ran: only a pre-request script may change the request.</summary>
    public void Apply(string stateJson)
    {
        if (ctx.EventName != "prerequest" || JsonNode.Parse(stateJson) is not JsonObject s) return;
        var r = ctx.Request;
        r.Method = (string?)s["method"] ?? r.Method;
        r.Url = (string?)s["url"] ?? r.Url;
        static List<KeyValueRow> Rows(JsonNode? n) => n is JsonArray a
            ? a.OfType<JsonObject>().Select(i => new KeyValueRow((string?)i["key"] ?? "", (string?)i["value"] ?? "", !((bool?)i["disabled"] ?? false),
                (string?)i["description"] is { Length: > 0 } d ? d : null)).ToList()
            : [];
        r.Params = Rows(s["params"]);
        r.Headers = Rows(s["headers"]);
        if (s["body"] is JsonObject b)
        {
            // Scripts may not add file rows or point one at another file: a script from an imported collection
            // could otherwise upload any local file. File rows stay as the user made them.
            var userFiles = r.Body.FormData.Where(f => f.Kind == FormRowKind.File).Select(f => (f.Key, f.Value)).ToHashSet();
            r.Body.Mode = Mode((string?)b["mode"]);
            r.Body.Raw = (string?)b["raw"] ?? "";
            r.Body.UrlEncoded = Rows(b["urlencoded"]);
            if (b["formdata"] is JsonArray fd)
            {
                var rows = new List<FormRow>();
                foreach (var i in fd.OfType<JsonObject>())
                {
                    var key = (string?)i["key"] ?? "";
                    var enabled = !((bool?)i["disabled"] ?? false);
                    if ((string?)i["type"] == "file")
                    {
                        var src = (string?)i["src"] ?? (string?)i["value"] ?? "";
                        if (userFiles.Contains((key, src))) rows.Add(new FormRow(key, src, FormRowKind.File, enabled, (string?)i["description"]));
                        else if (userFiles.FirstOrDefault(f => f.Key == key) is { Key: not null } original)
                        {
                            rows.Add(new FormRow(key, original.Value, FormRowKind.File, enabled, (string?)i["description"]));
                            log("warn", $"A script tried to send \"{src}\" as \"{key}\"; scripts cannot change file uploads, so \"{original.Value}\" was sent.");
                        }
                        else log("warn", $"A script tried to send the file \"{src}\" as \"{key}\"; scripts cannot add or change file uploads, so it was left out.");
                    }
                    else rows.Add(new FormRow(key, (string?)i["value"] ?? "", FormRowKind.Text, enabled, (string?)i["description"]));
                }
                r.Body.FormData = rows;
            }
        }
    }
}
