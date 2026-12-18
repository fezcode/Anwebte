using Anwebte.Core.Model;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

/// <summary>The text of a request file plus the sidecar files (name → content) it needs beside it.</summary>
public sealed record RequestFileOutput(string Text, IReadOnlyDictionary<string, string> Sidecars);

/// <summary>Reads and writes <c>&lt;slug&gt;.req.piml</c> files.</summary>
public static class RequestFileCodec
{
    public const string Extension = ".req.piml";

    public static RequestFileOutput Write(RequestSpec spec, string slug)
    {
        var sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var root = new PimlObject { { "anwebte", 1 } };
        root.Add("name", new PimlString(spec.Name));
        if (spec.Kind != RequestKinds.Http) root.Add("kind", new PimlString(spec.Kind));
        PutText(root, "description", spec.Description, slug + ".description.md", sidecars);
        root.Add("method", new PimlString(spec.Method));
        if (spec.Operation.Length > 0) root.Add("operation", new PimlString(spec.Operation));
        root.Add("url", new PimlString(spec.Url));
        if (spec.Params.Count > 0) root.Add("params", RowsToPiml(spec.Params));
        if (spec.PathVariables.Count > 0) root.Add("path", RowsToPiml(spec.PathVariables));
        if (spec.Headers.Count > 0) root.Add("headers", RowsToPiml(spec.Headers));
        if (WriteAuth(spec.Auth) is { } auth) root.Add("auth", auth);
        if (WriteBody(spec.Body, slug, sidecars) is { } body) root.Add("body", body);
        if (WriteSettings(spec.Settings) is { } settings) root.Add("settings", settings);
        var scripts = WriteScripts(spec.Scripts, slug, sidecars);
        if (scripts.Count > 0) root.Add("scripts", scripts);
        if (spec.Assertions.Count > 0) root.Add("assertions", ChecksCodec.WriteAssertions(spec.Assertions));
        if (spec.Captures.Count > 0) root.Add("captures", ChecksCodec.WriteCaptures(spec.Captures));
        if (WriteSocket(spec.Socket) is { } socket) root.Add("socket", socket);
        if (spec.Kind == RequestKinds.Soap)
        {
            var soap = new PimlObject { { "version", new PimlString(spec.Soap.Version == Soap.SoapVersion.Soap12 ? "1.2" : "1.1") } };
            if (spec.Soap.Action.Length > 0) soap.Add("action", new PimlString(spec.Soap.Action));
            root.Add("soap", soap);
        }
        if (spec.Kind == RequestKinds.Grpc)
        {
            var g = new PimlObject();
            if (spec.Grpc.Service.Length > 0) g.Add("service", new PimlString(spec.Grpc.Service));
            if (spec.Grpc.Method.Length > 0) g.Add("method", new PimlString(spec.Grpc.Method));
            void List(string key, List<string> values)
            {
                if (values.Count == 0) return;
                var a = new PimlArray();
                foreach (var v in values) a.Add(new PimlString(v));
                g.Add(key, a);
            }
            List("protos", spec.Grpc.ProtoFiles);
            List("imports", spec.Grpc.ImportDirs);
            if (!spec.Grpc.UseReflection) g.Add("reflection", false);
            if (spec.Grpc.DeadlineMs > 0) g.Add("deadline_ms", spec.Grpc.DeadlineMs);
            root.Add("grpc", g);
        }
        if (spec.Kind == RequestKinds.Mqtt)
        {
            var m = spec.Mqtt;
            var o = new PimlObject();
            if (m.ClientId.Length > 0) o.Add("client_id", new PimlString(m.ClientId));
            if (m.Version != "5") o.Add("version", new PimlString(m.Version));
            if (!m.CleanStart) o.Add("clean_start", false);
            if (m.KeepAliveSeconds != 60) o.Add("keep_alive", m.KeepAliveSeconds);
            if (m.Qos != 0) o.Add("qos", m.Qos);
            if (m.Retain) o.Add("retain", true);
            if (m.Subscriptions.Count > 0)
            {
                var a = new PimlArray();
                foreach (var sub in m.Subscriptions)
                {
                    var so = new PimlObject { { "topic", new PimlString(sub.Topic) } };
                    if (sub.Qos != 0) so.Add("qos", sub.Qos);
                    a.Add(so);
                }
                o.Add("subscriptions", a);
            }
            if (m.WillTopic.Length > 0)
            {
                var w = new PimlObject { { "topic", new PimlString(m.WillTopic) } };
                if (m.WillPayload.Length > 0) w.Add("payload", new PimlString(m.WillPayload));
                if (m.WillQos != 0) w.Add("qos", m.WillQos);
                if (m.WillRetain) w.Add("retain", true);
                o.Add("will", w);
            }
            root.Add("mqtt", o);
        }
        return new RequestFileOutput(Piml.Piml.Write(root), sidecars);
    }

    public static RequestSpec Read(string text, Func<string, string?> readSidecar)
    {
        var root = Piml.Piml.Parse(text);
        var spec = new RequestSpec
        {
            Name = Str(root, "name") ?? "",
            Description = ReadText(root, "description", readSidecar),
            Method = Str(root, "method") ?? "GET",
            Operation = Str(root, "operation") ?? "",
            Url = Str(root, "url") ?? "",
            Params = Rows(root, "params"),
            PathVariables = Rows(root, "path"),
            Headers = Rows(root, "headers"),
        };
        if (Obj(root, "auth") is { } auth) spec.Auth = ReadAuth(auth);
        if (Obj(root, "body") is { } body) spec.Body = ReadBody(body, readSidecar);
        if (Obj(root, "settings") is { } settings) spec.Settings = ReadSettings(settings);
        if (Obj(root, "scripts") is { } scripts)
        {
            spec.Scripts.Pre = ReadText(scripts, "pre", readSidecar);
            spec.Scripts.Test = ReadText(scripts, "test", readSidecar);
        }
        spec.Kind = Str(root, "kind") is { } kind && RequestKinds.All.Contains(kind) ? kind : RequestKinds.Http;
        if (Obj(root, "socket") is { } socketObj) spec.Socket = ReadSocket(socketObj);
        if (Obj(root, "soap") is { } soapObj)
            spec.Soap = new Soap.SoapSpec { Version = Str(soapObj, "version") == "1.2" ? Soap.SoapVersion.Soap12 : Soap.SoapVersion.Soap11, Action = Str(soapObj, "action") ?? "" };
        if (Obj(root, "grpc") is { } grpcObj)
            spec.Grpc = new GrpcSpec
            {
                Service = Str(grpcObj, "service") ?? "",
                Method = Str(grpcObj, "method") ?? "",
                ProtoFiles = Strings(grpcObj, "protos").ToList(),
                ImportDirs = Strings(grpcObj, "imports").ToList(),
                UseReflection = Bool(grpcObj, "reflection", true),
                DeadlineMs = (int)(Long(grpcObj, "deadline_ms") ?? 0),
            };
        if (Obj(root, "mqtt") is { } mq)
        {
            spec.Mqtt = new MqttSpec
            {
                ClientId = Str(mq, "client_id") ?? "",
                Version = Str(mq, "version") is "3.1.1" ? "3.1.1" : "5",
                CleanStart = Bool(mq, "clean_start", true),
                KeepAliveSeconds = (int)(Long(mq, "keep_alive") ?? 60),
                Qos = Math.Clamp((int)(Long(mq, "qos") ?? 0), 0, 2),
                Retain = Bool(mq, "retain", false),
            };
            if (mq.TryGetValue("subscriptions", out var subs) && subs is PimlArray sa)
                foreach (var item in sa.OfType<PimlObject>())
                    if (Str(item, "topic") is { Length: > 0 } topic) spec.Mqtt.Subscriptions.Add(new MqttSubscription(topic, Math.Clamp((int)(Long(item, "qos") ?? 0), 0, 2)));
            if (Obj(mq, "will") is { } will)
            {
                spec.Mqtt.WillTopic = Str(will, "topic") ?? "";
                spec.Mqtt.WillPayload = Str(will, "payload") ?? "";
                spec.Mqtt.WillQos = Math.Clamp((int)(Long(will, "qos") ?? 0), 0, 2);
                spec.Mqtt.WillRetain = Bool(will, "retain", false);
            }
        }
        spec.Assertions = ChecksCodec.ReadAssertions(root);
        spec.Captures = ChecksCodec.ReadCaptures(root);
        return spec;
    }

    static PimlObject? WriteSocket(SocketSpec s)
    {
        var o = new PimlObject();
        void List(string key, List<string> values)
        {
            if (values.Count == 0) return;
            var a = new PimlArray();
            foreach (var v in values) a.Add(new PimlString(v));
            o.Add(key, a);
        }
        List("subprotocols", s.Subprotocols);
        List("events", s.Events);
        if (s.Messages.Count > 0)
        {
            var a = new PimlArray();
            foreach (var m in s.Messages)
            {
                var mo = new PimlObject { { "name", new PimlString(m.Name) } };
                if (m.Type != "text") mo.Add("type", new PimlString(m.Type));
                if (m.Event is { Length: > 0 } ev) mo.Add("event", new PimlString(ev));
                PutExact(mo, "data", m.Data);
                a.Add(mo);
            }
            o.Add("messages", a);
        }
        if (s.StopAfterMessages > 0) o.Add("stop_after", s.StopAfterMessages);
        if (s.TimeoutMs > 0) o.Add("timeout_ms", s.TimeoutMs);
        return o.Count == 0 ? null : o;
    }

    static SocketSpec ReadSocket(PimlObject o) => new()
    {
        Subprotocols = Strings(o, "subprotocols").ToList(),
        Events = Strings(o, "events").ToList(),
        Messages = Items(o, "messages").Select(m => new SavedMessage(Str(m, "name") ?? "", Exact(m, "data") ?? "", Str(m, "type") ?? "text", Str(m, "event"))).ToList(),
        StopAfterMessages = (int)(Long(o, "stop_after") ?? 0),
        TimeoutMs = (int)(Long(o, "timeout_ms") ?? 0),
    };

    // ---- shared with folder/collection files ----

    internal static PimlObject? WriteAuth(AuthSpec auth)
    {
        if (auth.Type == "inherit" && auth.Fields.Count == 0 && auth.VaultFields.Count == 0) return null;
        var o = new PimlObject { { "type", new PimlString(auth.Type) } };
        var vault = new List<string>();
        foreach (var (name, value) in auth.Fields)
        {
            if (IsVaulted(name, value)) { vault.Add(name); continue; }
            o.Add(name, new PimlString(value));
        }
        foreach (var name in auth.VaultFields)
            if (!auth.Fields.ContainsKey(name) && !vault.Contains(name)) vault.Add(name);
        if (vault.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var v in vault) arr.Add(new PimlString(v));
            o.Add("vault", arr);
        }
        return o;
    }

    /// <summary>True when the field's value belongs in the vault rather than the file.</summary>
    public static bool IsVaulted(string field, string value) =>
        AuthSpec.SensitiveFields.Contains(field) && value.Length > 0 && !AuthSpec.IsSingleVariable(value);

    internal static AuthSpec ReadAuth(PimlObject o)
    {
        var auth = new AuthSpec { Type = Str(o, "type") ?? "inherit" };
        foreach (var (key, node) in o)
        {
            if (key is "type" or "vault") continue;
            auth.Fields[key] = Scalar(node) ?? "";
        }
        foreach (var v in Strings(o, "vault")) auth.VaultFields.Add(v);
        return auth;
    }

    internal static PimlObject WriteScripts(ScriptSet scripts, string slug, Dictionary<string, string> sidecars)
    {
        var o = new PimlObject();
        PutText(o, "pre", scripts.Pre, slug + ".pre.js", sidecars);
        PutText(o, "test", scripts.Test, slug + ".test.js", sidecars);
        return o;
    }

    /// <summary>Writes a free-text field inline when it round-trips exactly, otherwise as a sidecar file.</summary>
    internal static void PutText(PimlObject o, string key, string value, string sidecarName, Dictionary<string, string> sidecars)
    {
        if (value.Length == 0) return;
        if (Survives(value)) { o.Add(key, new PimlString(value)); return; }
        sidecars[sidecarName] = value;
        o.Add(key + "_file", new PimlString(sidecarName));
    }

    internal static string ReadText(PimlObject o, string key, Func<string, string?> readSidecar)
    {
        if (Str(o, key + "_file") is { } file)
            return readSidecar(file) ?? throw new InvalidDataException($"Missing file {file}");
        return Str(o, key) ?? "";
    }

    // ---- body ----

    static PimlObject? WriteBody(RequestBody b, string slug, Dictionary<string, string> sidecars)
    {
        if (b.Mode == BodyMode.None) return null;
        var o = new PimlObject { { "mode", ModeName(b.Mode) } };
        switch (b.Mode)
        {
            case BodyMode.Raw:
                o.Add("language", b.Language.ToString().ToLowerInvariant());
                PutText(o, "raw", b.Raw, slug + ".body" + RawExtension(b.Language), sidecars);
                break;
            case BodyMode.UrlEncoded:
                if (b.UrlEncoded.Count > 0) o.Add("urlencoded", RowsToPiml(b.UrlEncoded));
                break;
            case BodyMode.FormData:
                var arr = new PimlArray();
                foreach (var r in b.FormData)
                {
                    var row = new PimlObject();
                    PutExact(row, "key", r.Key);
                    if (r.Kind == FormRowKind.File) { row.Add("type", "file"); PutExact(row, "src", r.Value); }
                    else PutExact(row, "value", r.Value);
                    if (!string.IsNullOrEmpty(r.Description)) PutExact(row, "description", r.Description);
                    if (!r.Enabled) row.Add("disabled", true);
                    arr.Add(row);
                }
                if (arr.Count > 0) o.Add("formdata", arr);
                break;
            case BodyMode.Binary:
                if (b.BinaryFile is { Length: > 0 }) o.Add("file", new PimlString(b.BinaryFile));
                break;
            case BodyMode.GraphQL:
                PutText(o, "query", b.GraphQLQuery, slug + ".query.graphql", sidecars);
                PutText(o, "variables", b.GraphQLVariables, slug + ".variables.json", sidecars);
                if (b.GraphQLOperation.Length > 0) o.Add("operation", new Piml.PimlString(b.GraphQLOperation));
                break;
        }
        return o;
    }

    static RequestBody ReadBody(PimlObject o, Func<string, string?> readSidecar)
    {
        var b = new RequestBody { Mode = ParseMode(Str(o, "mode")) };
        if (Enum.TryParse<RawLanguage>(Str(o, "language"), ignoreCase: true, out var lang)) b.Language = lang;
        b.Raw = ReadText(o, "raw", readSidecar);
        b.UrlEncoded = Rows(o, "urlencoded");
        b.FormData = Items(o, "formdata").Select(r =>
        {
            var isFile = Str(r, "type") == "file";
            return new FormRow(Exact(r, "key") ?? "", (isFile ? Exact(r, "src") : Exact(r, "value")) ?? "",
                isFile ? FormRowKind.File : FormRowKind.Text, !Bool(r, "disabled", false), Exact(r, "description"));
        }).ToList();
        b.BinaryFile = Str(o, "file");
        b.GraphQLQuery = ReadText(o, "query", readSidecar);
        b.GraphQLVariables = ReadText(o, "variables", readSidecar);
        b.GraphQLOperation = Str(o, "operation") ?? "";
        return b;
    }

    static string ModeName(BodyMode m) => m.ToString().ToLowerInvariant();

    static BodyMode ParseMode(string? s) => Enum.TryParse<BodyMode>(s, ignoreCase: true, out var m) ? m : BodyMode.None;

    public static string RawExtension(RawLanguage l) => l switch
    {
        RawLanguage.Json => ".json",
        RawLanguage.Xml => ".xml",
        RawLanguage.Html => ".html",
        RawLanguage.JavaScript => ".js",
        _ => ".txt",
    };

    // ---- settings ----

    static PimlObject? WriteSettings(RequestSettings s)
    {
        var o = new PimlObject();
        if (!s.FollowRedirects) o.Add("follow_redirects", false);
        if (!s.VerifyTls) o.Add("verify_tls", false);
        if (s.TimeoutMs is { } t) o.Add("timeout_ms", t);
        if (s.HttpVersion != "1.1") o.Add("http_version", new PimlString(s.HttpVersion));
        if (!s.UseCookies) o.Add("cookies", false);
        if (!s.UseProxy) o.Add("proxy", false);
        if (s.MaxResponseBytes > 0) o.Add("max_response_bytes", s.MaxResponseBytes);
        return o.Count > 0 ? o : null;
    }

    static RequestSettings ReadSettings(PimlObject o) => new()
    {
        FollowRedirects = Bool(o, "follow_redirects", true),
        VerifyTls = Bool(o, "verify_tls", true),
        TimeoutMs = Long(o, "timeout_ms") is { } t ? (int)t : null,
        HttpVersion = Str(o, "http_version") ?? "1.1",
        UseCookies = Bool(o, "cookies", true),
        UseProxy = Bool(o, "proxy", true),
        MaxResponseBytes = Long(o, "max_response_bytes") ?? 0,
    };
}
