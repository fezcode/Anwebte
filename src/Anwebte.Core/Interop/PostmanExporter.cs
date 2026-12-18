using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>Exports to Postman collection v2.1 and environment JSON. Secrets are left out unless asked for.</summary>
public static class PostmanExporter
{
    const string Schema = "https://schema.getpostman.com/json/collection/v2.1.0/collection.json";
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string ExportCollection(CollectionItem coll, WorkspaceStore store, bool includeSecrets)
    {
        var root = new JsonObject
        {
            ["info"] = new JsonObject
            {
                ["_postman_id"] = Guid.NewGuid().ToString(),
                ["name"] = coll.Name,
                ["description"] = coll.Description,
                ["schema"] = Schema,
            },
            ["item"] = Items(coll, store, includeSecrets),
        };
        AddFolderParts(root, coll, store, includeSecrets);
        return root.ToJsonString(Pretty);
    }

    public static string ExportEnvironment(EnvironmentDef env, WorkspaceStore store, bool includeSecrets)
    {
        var values = new JsonArray();
        foreach (var v in env.Variables)
        {
            var value = v.Secret ? includeSecrets ? store.Vault.Get(SecretKeys.Env(env.Slug, v.Key)) ?? "" : "" : v.Value;
            values.Add(new JsonObject { ["key"] = v.Key, ["value"] = value, ["type"] = v.Secret ? "secret" : "default", ["enabled"] = v.Enabled });
        }
        return new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["name"] = env.Name, ["values"] = values, ["_postman_variable_scope"] = "environment",
        }.ToJsonString(Pretty);
    }

    static JsonArray Items(FolderItem folder, WorkspaceStore store, bool secrets)
    {
        var arr = new JsonArray();
        foreach (var child in folder.Children)
        {
            if (child is FolderItem f)
            {
                var o = new JsonObject { ["name"] = f.Name, ["description"] = f.Description, ["item"] = Items(f, store, secrets) };
                AddFolderParts(o, f, store, secrets);
                arr.Add(o);
            }
            else if (child is RequestItem r)
            {
                var o = new JsonObject { ["name"] = r.Name };
                if (Events(r.Spec.Scripts) is { } ev) o["event"] = ev;
                o["request"] = Request(r.Spec, r.RelativePath, store, secrets);
                var responses = new JsonArray();
                foreach (var ex in store.Examples(r))
                {
                    var resp = new JsonObject
                    {
                        ["name"] = ex.Name, ["status"] = ex.Reason, ["code"] = ex.Status, ["_postman_previewlanguage"] = ex.Language,
                        ["header"] = Rows(ex.Headers), ["body"] = ex.Body,
                    };
                    if (ex.Request is { } req) resp["originalRequest"] = Request(req, r.RelativePath, store, false);
                    responses.Add(resp);
                }
                o["response"] = responses;
                arr.Add(o);
            }
        }
        return arr;
    }

    static void AddFolderParts(JsonObject o, FolderItem f, WorkspaceStore store, bool secrets)
    {
        if (Auth(f.Auth, f.RelativePath, store, secrets) is { } auth) o["auth"] = auth;
        if (Events(f.Scripts) is { } ev) o["event"] = ev;
        if (f.Variables.Count > 0)
        {
            var vars = new JsonArray();
            foreach (var v in f.Variables)
            {
                var value = v.Secret ? secrets ? store.Vault.Get(SecretKeys.Var(f.RelativePath, v.Key)) ?? "" : "" : v.Value;
                var vo = new JsonObject { ["key"] = v.Key, ["value"] = value };
                if (v.Secret) vo["type"] = "secret";
                if (!v.Enabled) vo["disabled"] = true;
                vars.Add(vo);
            }
            o["variable"] = vars;
        }
    }

    static JsonObject Request(RequestSpec spec, string owner, WorkspaceStore store, bool secrets)
    {
        var url = new JsonObject { ["raw"] = spec.Url };
        if (spec.Params.Count > 0) url["query"] = Rows(spec.Params);
        if (spec.PathVariables.Count > 0) url["variable"] = Rows(spec.PathVariables);
        var req = new JsonObject { ["method"] = spec.Method, ["header"] = Rows(spec.Headers), ["url"] = url };
        if (spec.Description.Length > 0) req["description"] = spec.Description;
        if (Body(spec.Body) is { } body) req["body"] = body;
        if (Auth(spec.Auth, owner, store, secrets) is { } auth) req["auth"] = auth;
        return req;
    }

    static JsonObject? Body(RequestBody b) => b.Mode switch
    {
        BodyMode.Raw => new JsonObject
        {
            ["mode"] = "raw", ["raw"] = b.Raw,
            ["options"] = new JsonObject { ["raw"] = new JsonObject { ["language"] = b.Language.ToString().ToLowerInvariant() } },
        },
        BodyMode.UrlEncoded => new JsonObject { ["mode"] = "urlencoded", ["urlencoded"] = Rows(b.UrlEncoded) },
        BodyMode.FormData => new JsonObject
        {
            ["mode"] = "formdata",
            ["formdata"] = new JsonArray(b.FormData.Select(f =>
            {
                var o = new JsonObject { ["key"] = f.Key, ["type"] = f.Kind == FormRowKind.File ? "file" : "text" };
                if (f.Kind == FormRowKind.File) o["src"] = f.Value; else o["value"] = f.Value;
                if (!f.Enabled) o["disabled"] = true;
                if (f.Description is { Length: > 0 } d) o["description"] = d;
                return (JsonNode)o;
            }).ToArray()),
        },
        BodyMode.Binary => new JsonObject { ["mode"] = "file", ["file"] = new JsonObject { ["src"] = b.BinaryFile ?? "" } },
        BodyMode.GraphQL => new JsonObject { ["mode"] = "graphql", ["graphql"] = new JsonObject { ["query"] = b.GraphQLQuery, ["variables"] = b.GraphQLVariables } },
        _ => null,
    };

    static JsonObject? Auth(AuthSpec auth, string owner, WorkspaceStore store, bool secrets)
    {
        switch (auth.Type)
        {
            case "inherit": return null;
            case "none": return new JsonObject { ["type"] = "noauth" };
        }
        if (!PostmanAuthMap.Fields.TryGetValue(auth.Type, out var map)) return new JsonObject { ["type"] = "noauth" };
        var reverse = map.ToDictionary(kv => kv.Value, kv => kv.Key);
        var pairs = new JsonArray();
        void Add(string field, string value)
        {
            if (!reverse.TryGetValue(field, out var key)) return;
            pairs.Add(new JsonObject { ["key"] = key, ["value"] = PostmanAuthMap.ValueOut(auth.Type, field, value), ["type"] = "string" });
        }
        foreach (var (field, value) in auth.Fields)
        {
            if (RequestFileCodec.IsVaulted(field, value) && !secrets) continue;
            Add(field, value);
        }
        if (secrets)
            foreach (var field in auth.VaultFields.Where(f => !auth.Fields.ContainsKey(f)))
                Add(field, store.Vault.Get(SecretKeys.Auth(owner, field)) ?? "");
        return new JsonObject { ["type"] = auth.Type, [auth.Type] = pairs };
    }

    static JsonArray? Events(ScriptSet s)
    {
        var arr = new JsonArray();
        if (s.Pre.Length > 0) arr.Add(Event("prerequest", s.Pre));
        if (s.Test.Length > 0) arr.Add(Event("test", s.Test));
        return arr.Count > 0 ? arr : null;
    }

    static JsonObject Event(string listen, string code) => new()
    {
        ["listen"] = listen,
        ["script"] = new JsonObject { ["type"] = "text/javascript", ["exec"] = new JsonArray(code.Split('\n').Select(l => (JsonNode)l).ToArray()) },
    };

    static JsonArray Rows(IEnumerable<KeyValueRow> rows) => new(rows.Select(r =>
    {
        var o = new JsonObject { ["key"] = r.Key, ["value"] = r.Value };
        if (!r.Enabled) o["disabled"] = true;
        if (r.Description is { Length: > 0 } d) o["description"] = d;
        return (JsonNode)o;
    }).ToArray());
}
