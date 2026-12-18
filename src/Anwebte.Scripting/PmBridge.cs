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
internal sealed class PmBridge(Engine engine, ScriptRun run, ScriptContext ctx, Libraries libraries)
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
        Fn("test", new Action<string, bool, JsValue, bool>((name, passed, error, skipped) =>
            ctx.Tests.Add(new TestResult(name, passed && !skipped, error.IsString() ? error.AsString() : null, run.Name, skipped))));
        Fn("skip", new Action(() => ctx.SkipRequest = true));
        Fn("next", new Action<JsValue>(n => { ctx.NextRequestSet = true; ctx.NextRequest = n.IsString() ? n.AsString() : null; }));
        Fn("visualize", new Action<string, string>((t, d) => { ctx.VisualizerTemplate = t.Length == 0 ? null : t; ctx.VisualizerData = d; }));
        Fn("require", new Func<string, JsValue>(name => libraries.Require(engine, name)));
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

    string ResponseJson()
    {
        if (ctx.Response is not { IsError: false } r) return "null";
        var body = r.Body is { IsBinary: false } b ? b.ReadText(ctx.MaxBodyChars) : "";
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
            r.Body.Mode = Mode((string?)b["mode"]);
            r.Body.Raw = (string?)b["raw"] ?? "";
            r.Body.UrlEncoded = Rows(b["urlencoded"]);
            if (b["formdata"] is JsonArray fd)
                r.Body.FormData = fd.OfType<JsonObject>().Select(i => (string?)i["type"] == "file"
                    ? new FormRow((string?)i["key"] ?? "", (string?)i["src"] ?? (string?)i["value"] ?? "", FormRowKind.File, !((bool?)i["disabled"] ?? false), (string?)i["description"])
                    : new FormRow((string?)i["key"] ?? "", (string?)i["value"] ?? "", FormRowKind.Text, !((bool?)i["disabled"] ?? false), (string?)i["description"])).ToList();
        }
    }
}
