using System.Text.RegularExpressions;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anwebte.App.ViewModels;

/// <summary>An open request: the editable copy of its spec, send/cancel, save, and disk-change handling.</summary>
public sealed partial class RequestTabViewModel : ObservableObject, IConflictTarget, IDisposable
{
    static readonly Regex PathVar = new(@"(?<=/):([A-Za-z0-9_\-.]+)", RegexOptions.Compiled);

    readonly WorkspaceSession _session;
    RequestItem _item;
    RequestSpec _loaded = new();
    string _savedFingerprint = "";
    bool _syncing;
    bool _loading;
    RequestSpec? _beforeCurl;
    CancellationTokenSource? _cts;

    public RequestTabViewModel(WorkspaceSession session, RequestItem item)
    {
        _session = session;
        _item = item;
        RelativePath = item.RelativePath;
        Auth = new AuthEditorViewModel(session, () => Item);
        Params.Changed += ParamsChanged;
        PathVariables.Changed += Touch;
        Headers.Changed += Touch;
        Headers.Changed += MissingChanged;
        Params.Changed += MissingChanged;
        _session.PropertyChanged += SessionChanged;
        Body.Changed += Touch;
        Auth.Changed += Touch;
        Checks.Changed += () => { OnPropertyChanged(nameof(ChecksCount)); Touch(); };
        Socket = new SocketPaneViewModel(session, this);
        Socket.SavedMessagesChanged += Touch;
        LoadSpec(item.Spec);
        Body.FetchSchema = FetchSchemaAsync;
        LoadCachedSchema();
        Body.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BodyEditorViewModel.Mode) && Body.Schema is null) LoadCachedSchema(); };
        _ = ReloadExamplesAsync();
        LoadSnapshotState();
    }

    public string RelativePath { get; set; }

    /// <summary>The current item for this tab's path (the model is replaced when the workspace reloads).</summary>
    public RequestItem Item => _session.Workspace.Find(RelativePath) as RequestItem ?? _item;

    public KeyValueTableViewModel Params { get; } = new();
    public KeyValueTableViewModel PathVariables { get; } = new(allowAdd: false);
    public KeyValueTableViewModel Headers { get; } = new();
    public BodyEditorViewModel Body { get; } = new();
    public AuthEditorViewModel Auth { get; }

    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    /// <summary>The standard methods plus this request's own when it is a custom one (PURGE, PROPFIND, ...).</summary>
    public IReadOnlyList<string> MethodOptions => Methods.Contains(Method) ? Methods : [.. Methods, Method];

    /// <summary>The method box's selection; a null from the box (an item it does not list) is ignored.</summary>
    public string? MethodChoice
    {
        get => Method;
        set
        {
            if (!string.IsNullOrWhiteSpace(value)) Method = value;
        }
    }
    public static IReadOnlyList<string> HttpVersions { get; } = ["1.1", "2", "3"];

    [ObservableProperty] string _method = "GET";
    [ObservableProperty] string _url = "";
    [ObservableProperty] string _preScript = "";
    [ObservableProperty] string _testScript = "";
    [ObservableProperty] bool _followRedirects = true;
    [ObservableProperty] bool _verifyTls = true;
    [ObservableProperty] string _timeoutMs = "";
    [ObservableProperty] string _httpVersion = "1.1";
    [ObservableProperty] bool _useCookies = true;
    [ObservableProperty] bool _useProxy = true;
    [ObservableProperty] string _maxResponseBytes = "";

    [ObservableProperty] bool _isDirty;
    [ObservableProperty] bool _isSending;
    [ObservableProperty] bool _hasConflict;
    [ObservableProperty] bool _isDraft;
    [ObservableProperty] bool _showCurlNotice;
    [ObservableProperty] string _curlNotice = "";
    [ObservableProperty] ResponseViewModel? _response;
    [ObservableProperty] int _selectedSection;

    public string Title => Item.Name;
    public string WorkspaceRoot => _session.Workspace.Root;

    /// <summary>For the URL and body editors: scopes as of now, so the active environment is always current.</summary>
    public Func<Anwebte.Core.Variables.VariableScopes?> ScopesProvider => () => _session.ScopesFor(Item);
    public int HeaderCount => Headers.EnabledCount;
    public int ParamCount => Params.EnabledCount;

    partial void OnMethodChanged(string value)
    {
        OnPropertyChanged(nameof(TabTag));
        OnPropertyChanged(nameof(MethodOptions));
        OnPropertyChanged(nameof(MethodChoice));
        Touch();
    }
    partial void OnPreScriptChanged(string value) => Touch();
    partial void OnTestScriptChanged(string value) => Touch();
    partial void OnFollowRedirectsChanged(bool value) => Touch();
    partial void OnVerifyTlsChanged(bool value) => Touch();
    partial void OnTimeoutMsChanged(string value) => Touch();
    partial void OnHttpVersionChanged(string value) => Touch();
    partial void OnUseCookiesChanged(bool value) => Touch();
    partial void OnUseProxyChanged(bool value) => Touch();
    partial void OnMaxResponseBytesChanged(string value) => Touch();

    // ---- variables with no value: the hint under the URL bar ----

    void SessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceSession.ActiveEnvironment) or nameof(WorkspaceSession.Workspace)) MissingChanged();
    }

    void MissingChanged()
    {
        OnPropertyChanged(nameof(MissingVariables));
        OnPropertyChanged(nameof(HasMissingVariables));
        OnPropertyChanged(nameof(MissingHint));
        OnPropertyChanged(nameof(HintEnvironments));
    }

    /// <summary>{{variables}} the URL, the enabled params or the enabled headers use that resolve to nothing right now.</summary>
    public IReadOnlyList<string> MissingVariables
    {
        get
        {
            var scopes = _session.ScopesFor(Item);
            var texts = new List<string> { Url };
            foreach (var r in Params.ToRows().Concat(Headers.ToRows()).Where(r => r.Enabled)) { texts.Add(r.Key); texts.Add(r.Value); }
            return texts.SelectMany(t => Core.Variables.VariableResolver.Scan(t, scopes)).Where(u => u.Value is null)
                .Select(u => u.Name).Distinct(StringComparer.Ordinal).ToList();
        }
    }

    public bool HasMissingVariables => MissingVariables.Count > 0;

    public string MissingHint
    {
        get
        {
            var names = MissingVariables;
            if (names.Count == 0) return "";
            var list = string.Join(", ", names.Take(4).Select(n => "{{" + n + "}}")) + (names.Count > 4 ? $" and {names.Count - 4} more" : "");
            var verb = names.Count == 1 ? "has" : "have";
            return _session.ActiveEnvironment is { } env ? $"{list} {verb} no value in {env.Name}." : $"{list} {verb} no value: no environment is chosen.";
        }
    }

    /// <summary>Other environments that define at least one of the missing variables: one click makes one active.</summary>
    public IReadOnlyList<EnvironmentDef> HintEnvironments
    {
        get
        {
            var missing = MissingVariables;
            if (missing.Count == 0) return [];
            return _session.Workspace.Environments
                .Where(e => e.Slug != _session.ActiveEnvironment?.Slug && e.Variables.Any(v => v.Enabled && missing.Contains(v.Key)))
                .ToList();
        }
    }

    public void UseEnvironment(EnvironmentDef env) =>
        _session.ActiveEnvironment = _session.Workspace.Environments.FirstOrDefault(e => e.Slug == env.Slug);

    partial void OnUrlChanged(string? oldValue, string newValue)
    {
        MissingChanged();
        if (_loading || _syncing) return;
        if (PasteRouter.Parse(newValue) is { } report)
        {
            _beforeCurl = ToSpec();
            _beforeCurl.Url = oldValue ?? "";
            var pasted = report.Spec;
            pasted.Name = Item.Name;
            LoadSpec(pasted, keepSaved: true);
            CurlNotice = DescribeCurlImport(report);
            ShowCurlNotice = true;
            Touch();
            return;
        }
        if (newValue.Contains('\n') || newValue.Contains('\r'))
        {
            Url = newValue.Replace("\r", "").Replace("\n", "");
            return;
        }
        SyncParamsFromUrl();
        SyncPathVariables();
        Touch();
    }

    string DescribeCurlImport(PasteResult report)
    {
        var parts = new List<string> { $"Imported from the pasted {report.KindLabel}." };
        if (report.HarEntries > 1) parts.Add($"The HAR had {report.HarEntries} entries; this is the first.");
        if (report.MovedCredentials > 0) parts.Add("Its credentials moved to Auth; the values stay in this computer's vault, not in the file.");
        if (report.Cookies.Count > 0 && Uri.TryCreate(report.Spec.Url, UriKind.Absolute, out var uri))
        {
            _session.Cookies.Store(uri, report.Cookies.Select(c => c + "; Path=/"));
            _session.SaveCookies();
            parts.Add(report.Cookies.Count == 1 ? "1 cookie went to the cookie jar." : $"{report.Cookies.Count} cookies went to the cookie jar.");
        }
        if (report.DroppedHeaders.Count > 0)
            parts.Add($"Left out {string.Join(", ", report.DroppedHeaders)} (credentials); add them through an environment variable.");
        return string.Join(" ", parts);
    }

    public void UndoCurlPaste()
    {
        if (_beforeCurl is null) return;
        LoadSpec(_beforeCurl, keepSaved: true);
        _beforeCurl = null;
        ShowCurlNotice = false;
        Touch();
    }

    void ParamsChanged()
    {
        if (_syncing) return;
        _syncing = true;
        var q = Url.IndexOf('?');
        var path = q >= 0 ? Url[..q] : Url;
        var query = string.Join("&", Params.ToRows().Where(r => r.Enabled && r.Key.Length > 0)
            .Select(r => Encode(r.Key) + (r.Value.Length > 0 ? "=" + Encode(r.Value) : "")));
        Url = query.Length > 0 ? path + "?" + query : path;
        _syncing = false;
        OnPropertyChanged(nameof(ParamCount));
        Touch();
    }

    /// <summary>Keeps the URL readable: only characters that would change the query's structure are escaped.</summary>
    static string Encode(string s) => s.Replace(" ", "%20").Replace("&", "%26").Replace("#", "%23").Replace("=", "%3D");

    void SyncParamsFromUrl()
    {
        _syncing = true;
        var parsed = CurlParser.QueryRows(Url);
        var disabled = Params.ToRows().Where(r => !r.Enabled);
        Params.Load(parsed.Concat(disabled));
        _syncing = false;
        OnPropertyChanged(nameof(ParamCount));
    }

    void SyncPathVariables()
    {
        var q = Url.IndexOf('?');
        var path = q >= 0 ? Url[..q] : Url;
        var existing = PathVariables.ToRows().ToDictionary(r => r.Key, r => r);
        var names = PathVar.Matches(path).Select(m => m.Groups[1].Value).Distinct().ToList();
        if (names.SequenceEqual(existing.Keys)) return;
        PathVariables.Load(names.Select(n => existing.TryGetValue(n, out var r) ? r : new KeyValueRow(n, "")));
    }

    void Touch()
    {
        if (_loading) return;
        if (ShowCode) OnPropertyChanged(nameof(CodeText));
        IsDirty = IsDraft || Fingerprint(ToSpec()) != _savedFingerprint;
        OnPropertyChanged(nameof(HeaderCount));
    }

    static string Fingerprint(RequestSpec spec)
    {
        var o = RequestFileCodec.Write(spec, "x");
        return o.Text + "\u0000" + string.Join("\u0000", o.Sidecars.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value));
    }

    void LoadSpec(RequestSpec spec, bool keepSaved = false)
    {
        _loading = true;
        _syncing = true;
        if (!keepSaved)
        {
            _loaded = spec.Clone();
            _savedFingerprint = Fingerprint(spec);
        }
        Method = spec.Method;
        Url = spec.Url;
        Params.Load(spec.Params);
        PathVariables.Load(spec.PathVariables);
        Headers.Load(spec.Headers);
        Body.Load(spec.Body);
        Auth.Load(spec.Auth, RelativePath);
        PreScript = spec.Scripts.Pre;
        TestScript = spec.Scripts.Test;
        Checks.Load(spec.Assertions, spec.Captures);
        KindChoice = KindChoices.FirstOrDefault(k => k.Value == spec.Kind) ?? KindChoices[0];
        SoapVersion12 = spec.Soap.Version == Core.Soap.SoapVersion.Soap12;
        SoapAction = spec.Soap.Action;
        LoadGrpc(spec.Grpc);
        LoadMqtt(spec.Mqtt);
        if (spec.Kind == RequestKinds.Grpc && Body.Mode != BodyMode.Raw) { Body.Mode = BodyMode.Raw; Body.Language = RawLanguage.Json; }
        Socket.Load(spec.Socket);
        FollowRedirects = spec.Settings.FollowRedirects;
        VerifyTls = spec.Settings.VerifyTls;
        TimeoutMs = spec.Settings.TimeoutMs?.ToString() ?? "";
        HttpVersion = spec.Settings.HttpVersion;
        UseCookies = spec.Settings.UseCookies;
        UseProxy = spec.Settings.UseProxy;
        MaxResponseBytes = spec.Settings.MaxResponseBytes > 0 ? spec.Settings.MaxResponseBytes.ToString() : "";
        _syncing = false;
        _loading = false;
        if (Params.Rows.Count <= 1 && Url.Contains('?')) SyncParamsFromUrl();
        SyncPathVariables();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HeaderCount));
        OnPropertyChanged(nameof(ChecksCount));
        OnPropertyChanged(nameof(ParamCount));
        if (!keepSaved) IsDirty = IsDraft;
    }

    public RequestSpec ToSpec() => new()
    {
        Name = Item.Name,
        Description = _loaded.Description,
        Method = (Method ?? "GET").Trim().ToUpperInvariant(),
        Url = Url,
        Params = Params.ToRows(),
        PathVariables = PathVariables.ToRows(),
        Headers = Headers.ToRows(),
        Body = Body.ToBody(),
        Auth = Auth.ToSpec(),
        Settings = new RequestSettings
        {
            FollowRedirects = FollowRedirects,
            VerifyTls = VerifyTls,
            TimeoutMs = int.TryParse(TimeoutMs, out var t) && t >= 0 ? t : null,
            HttpVersion = HttpVersion,
            UseCookies = UseCookies,
            UseProxy = UseProxy,
            MaxResponseBytes = long.TryParse(MaxResponseBytes, out var m) && m > 0 ? m : 0,
        },
        Scripts = new ScriptSet { Pre = PreScript, Test = TestScript },
        Assertions = Checks.ToAssertions(),
        Captures = Checks.ToCaptures(),
        Kind = KindChoice.Value,
        Socket = SocketWithMessages(),
        Soap = new Core.Soap.SoapSpec { Version = SoapVersion12 ? Core.Soap.SoapVersion.Soap12 : Core.Soap.SoapVersion.Soap11, Action = SoapAction },
        Grpc = GrpcToSpec(),
        Mqtt = MqttToSpec(),
    };

    SocketSpec SocketWithMessages()
    {
        var s = _loaded.Socket.Clone();
        s.Messages = Socket.SavedMessages.ToList();
        return s;
    }

    // ---- request kind ----

    public sealed record KindOption(string Value, string Label);

    public static IReadOnlyList<KindOption> KindChoices { get; } =
        [new(RequestKinds.Http, "HTTP"), new(RequestKinds.WebSocket, "WebSocket"), new(RequestKinds.SocketIo, "Socket.IO"), new(RequestKinds.Sse, "SSE"), new(RequestKinds.Soap, "SOAP"), new(RequestKinds.Grpc, "gRPC"), new(RequestKinds.Mqtt, "MQTT")];

    [ObservableProperty] KindOption _kindChoice = KindChoices[0];
    [ObservableProperty] bool _soapVersion12;
    [ObservableProperty] string _soapAction = "";
    public bool IsSoap => KindChoice.Value == RequestKinds.Soap;
    partial void OnSoapVersion12Changed(bool value) => Touch();
    partial void OnSoapActionChanged(string value) => Touch();
    public bool IsStreaming => RequestKinds.IsStreaming(KindChoice.Value) || (IsGrpc && SelectedGrpcMethod is { IsStreaming: true });
    /// <summary>The HTTP method box: not for gRPC (its method is the RPC).</summary>
    public bool ShowsHttpMethod => IsHttpLike && !IsGrpc;
    /// <summary>What the tab strip shows: the method, or WS/SIO/SSE.</summary>
    public string TabTag => RequestKinds.Tag(KindChoice.Value, Method ?? "GET");
    public bool IsHttpLike => !IsStreaming;
    public SocketPaneViewModel Socket { get; }

    partial void OnKindChoiceChanged(KindOption value)
    {
        OnPropertyChanged(nameof(IsSoap));
        OnPropertyChanged(nameof(IsGrpc));
        OnPropertyChanged(nameof(IsMqtt));
        OnPropertyChanged(nameof(ComposerEventLabel));
        OnPropertyChanged(nameof(ComposerEventHint));
        OnPropertyChanged(nameof(ShowsHttpMethod));
        // A gRPC request's body is the message, as JSON.
        if (!_loading && value.Value == RequestKinds.Grpc)
        {
            Method = "POST";
            if (Body.Mode != BodyMode.Raw) { Body.Mode = BodyMode.Raw; Body.Language = RawLanguage.Json; }
        }
        // A request turned into SOAP gets POST and an envelope to fill in.
        if (!_loading && value.Value == RequestKinds.Soap)
        {
            Method = "POST";
            if (Body.Mode != BodyMode.Raw || Body.Raw.Trim().Length == 0)
            {
                Body.Mode = BodyMode.Raw;
                Body.Language = RawLanguage.Xml;
                Body.Raw = Core.Soap.Envelope.Wrap("<Operation xmlns=\"urn:example\"/>", SoapVersion12 ? Core.Soap.SoapVersion.Soap12 : Core.Soap.SoapVersion.Soap11);
            }
        }
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(IsHttpLike));
        OnPropertyChanged(nameof(TabTag));
        Touch();
    }

    // ---- MQTT ----

    public bool IsMqtt => KindChoice.Value == RequestKinds.Mqtt;
    /// <summary>The composer's second field: an MQTT topic, a Socket.IO event, or (gRPC) a hint that it is not used.</summary>
    public string ComposerEventLabel => IsMqtt ? "Topic" : "Event";
    public string ComposerEventHint => IsMqtt ? "home/lamp/set" : KindChoice.Value == RequestKinds.SocketIo ? "event name" : "(Socket.IO and MQTT only)";
    [ObservableProperty] string _mqttClientId = "";
    [ObservableProperty] bool _mqttVersion311;
    [ObservableProperty] bool _mqttCleanStart = true;
    [ObservableProperty] string _mqttKeepAlive = "60";
    [ObservableProperty] int _mqttQos;
    [ObservableProperty] bool _mqttRetain;
    /// <summary>One subscription per line: a topic filter, then its QoS (0 when left out).</summary>
    [ObservableProperty] string _mqttSubscriptionsText = "";
    [ObservableProperty] string _mqttWillTopic = "";
    [ObservableProperty] string _mqttWillPayload = "";
    public static IReadOnlyList<int> QosChoices { get; } = [0, 1, 2];

    void LoadMqtt(MqttSpec m)
    {
        MqttClientId = m.ClientId;
        MqttVersion311 = m.Version == "3.1.1";
        MqttCleanStart = m.CleanStart;
        MqttKeepAlive = m.KeepAliveSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MqttQos = m.Qos;
        MqttRetain = m.Retain;
        MqttSubscriptionsText = string.Join("\n", m.Subscriptions.Select(s => s.Qos == 0 ? s.Topic : $"{s.Topic} {s.Qos}"));
        MqttWillTopic = m.WillTopic;
        MqttWillPayload = m.WillPayload;
    }

    MqttSpec MqttToSpec() => new()
    {
        ClientId = MqttClientId.Trim(),
        Version = MqttVersion311 ? "3.1.1" : "5",
        CleanStart = MqttCleanStart,
        KeepAliveSeconds = int.TryParse(MqttKeepAlive, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var k) ? Math.Min(k, 65535) : 60,
        Qos = Math.Clamp(MqttQos, 0, 2),
        Retain = MqttRetain,
        Subscriptions = Lines(MqttSubscriptionsText).Select(l =>
        {
            var parts = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var qos = parts.Length > 1 && int.TryParse(parts[^1], out var q) && q is >= 0 and <= 2 ? q : 0;
            var topic = parts.Length > 1 && qos.ToString(System.Globalization.CultureInfo.InvariantCulture) == parts[^1] ? string.Join(' ', parts[..^1]) : l;
            return new MqttSubscription(topic, qos);
        }).ToList(),
        WillTopic = MqttWillTopic.Trim(),
        WillPayload = MqttWillPayload,
        WillQos = 0,
        WillRetain = false,
    };

    partial void OnMqttClientIdChanged(string value) => Touch();
    partial void OnMqttVersion311Changed(bool value) => Touch();
    partial void OnMqttCleanStartChanged(bool value) => Touch();
    partial void OnMqttKeepAliveChanged(string value) => Touch();
    partial void OnMqttQosChanged(int value) => Touch();
    partial void OnMqttRetainChanged(bool value) => Touch();
    partial void OnMqttSubscriptionsTextChanged(string value) => Touch();
    partial void OnMqttWillTopicChanged(string value) => Touch();
    partial void OnMqttWillPayloadChanged(string value) => Touch();

    // ---- gRPC ----

    /// <summary>A method to pick: known by name from the file until descriptors are loaded.</summary>
    public sealed record GrpcMethodChoice(string Service, string Name, Protocols.Grpc.GrpcMethod? Method)
    {
        public string Display => $"{Service}/{Name}";
        public string Kind => Method?.Kind ?? "";
        public bool IsStreaming => Method is { ClientStreaming: true } or { ServerStreaming: true };
    }

    public bool IsGrpc => KindChoice.Value == RequestKinds.Grpc;
    public System.Collections.ObjectModel.ObservableCollection<GrpcMethodChoice> GrpcMethods { get; } = new();
    [ObservableProperty] GrpcMethodChoice? _selectedGrpcMethod;
    [ObservableProperty] bool _grpcUseReflection = true;
    [ObservableProperty] string _grpcProtoFilesText = "";
    [ObservableProperty] string _grpcImportDirsText = "";
    [ObservableProperty] string _grpcDeadlineMs = "";
    [ObservableProperty] string _grpcStatus = "";
    [ObservableProperty] bool _isLoadingGrpc;

    void LoadGrpc(GrpcSpec g)
    {
        GrpcUseReflection = g.UseReflection;
        GrpcProtoFilesText = string.Join("\n", g.ProtoFiles);
        GrpcImportDirsText = string.Join("\n", g.ImportDirs);
        GrpcDeadlineMs = g.DeadlineMs > 0 ? g.DeadlineMs.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        GrpcMethods.Clear();
        if (g.Service.Length > 0 && g.Method.Length > 0) GrpcMethods.Add(new GrpcMethodChoice(g.Service, g.Method, null));
        SelectedGrpcMethod = GrpcMethods.FirstOrDefault();
    }

    static List<string> Lines(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    GrpcSpec GrpcToSpec() => new()
    {
        Service = SelectedGrpcMethod?.Service ?? "",
        Method = SelectedGrpcMethod?.Name ?? "",
        ProtoFiles = Lines(GrpcProtoFilesText),
        ImportDirs = Lines(GrpcImportDirsText),
        UseReflection = GrpcUseReflection,
        DeadlineMs = int.TryParse(GrpcDeadlineMs, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0,
    };

    partial void OnSelectedGrpcMethodChanged(GrpcMethodChoice? value)
    {
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(IsHttpLike));
        OnPropertyChanged(nameof(ShowsHttpMethod));
        Body.CustomCompleter = value?.Method is { } m ? (text, cursor) => Protocols.Grpc.ProtoCompletion.At(m.Input, text, cursor, out _) : null;
        Touch();
    }

    partial void OnGrpcUseReflectionChanged(bool value) { Touch(); OnPropertyChanged(nameof(GrpcSource)); }
    partial void OnGrpcProtoFilesTextChanged(string value)
    {
        if (!_loading) _grpcPathsTyped = true;
        Touch();
        OnPropertyChanged(nameof(ProtoFiles));
        OnPropertyChanged(nameof(HasProtoFiles));
        OnPropertyChanged(nameof(GrpcSource));
    }

    // ---- where the methods come from: the strip under the URL bar ----

    public IReadOnlyList<string> ProtoFiles => Lines(GrpcProtoFilesText);
    public bool HasProtoFiles => ProtoFiles.Count > 0;

    /// <summary>"Methods from server reflection" or "Methods from 2 .proto files".</summary>
    public string GrpcSource => HasProtoFiles
        ? $"Methods from {ProtoFiles.Count} .proto file{(ProtoFiles.Count == 1 ? "" : "s")}"
        : GrpcUseReflection ? "Methods from server reflection" : "No .proto files yet";

    /// <summary>
    /// Adds .proto files the user picked: a workspace-relative path when the file is in the workspace (shared with the
    /// team), else its full path, allowed for this session. Each file's folder becomes an import folder; methods reload.
    /// </summary>
    public async Task AddProtoFilesAsync(IEnumerable<string> paths)
    {
        var files = ProtoFiles.ToList();
        var dirs = Lines(GrpcImportDirsText);
        var root = Path.GetFullPath(_session.Workspace.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string Shown(string full) => full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..].Replace('\\', '/') : full;
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full)!;
            var (file, folder) = (Shown(full), Shown(dir));
            if (!files.Contains(file, StringComparer.OrdinalIgnoreCase)) files.Add(file);
            if (folder.Length > 0 && !dirs.Contains(folder, StringComparer.OrdinalIgnoreCase)) dirs.Add(folder);
            if (Path.IsPathRooted(file)) { _session.Grpc.Allow(full); _session.Grpc.Allow(dir); }
        }
        GrpcImportDirsText = string.Join("\n", dirs);
        GrpcProtoFilesText = string.Join("\n", files);
        GrpcUseReflection = false;
        await LoadGrpcMethodsAsync();
    }

    public void RemoveProtoFile(string file)
    {
        GrpcProtoFilesText = string.Join("\n", ProtoFiles.Where(f => !f.Equals(file, StringComparison.OrdinalIgnoreCase)));
        if (!HasProtoFiles) GrpcUseReflection = true;
    }

    /// <summary>Forgets the .proto files and asks the server instead.</summary>
    public async Task UseServerReflectionAsync()
    {
        GrpcProtoFilesText = "";
        GrpcUseReflection = true;
        await LoadGrpcMethodsAsync();
    }
    partial void OnGrpcImportDirsTextChanged(string value) { if (!_loading) _grpcPathsTyped = true; Touch(); }

    bool _grpcPathsTyped;

    /// <summary>
    /// Paths the user typed here (not ones loaded from a request file) may be read, even outside the workspace: allowed
    /// when they act on them (Load methods, Send), with their final text; never network paths.
    /// </summary>
    void AllowTypedPaths()
    {
        if (!_grpcPathsTyped) return;
        foreach (var line in Lines(GrpcProtoFilesText).Where(l => l.EndsWith(".proto", StringComparison.OrdinalIgnoreCase)).Concat(Lines(GrpcImportDirsText)))
            if (Path.IsPathRooted(line) && !line.StartsWith(@"\\", StringComparison.Ordinal) && !line.StartsWith("//", StringComparison.Ordinal))
                _session.Grpc.Allow(line);
    }
    partial void OnGrpcDeadlineMsChanged(string value) => Touch();

    /// <summary>Lists the methods: from the request's .proto files, or by asking the server (only when the user asks).</summary>
    public async Task LoadGrpcMethodsAsync()
    {
        if (IsLoadingGrpc) return;
        IsLoadingGrpc = true;
        AllowTypedPaths();
        GrpcStatus = GrpcProtoFilesText.Trim().Length > 0 ? "Reading the .proto files…" : "Asking the server…";
        var spec = ToSpec();
        var scopes = _session.ScopesFor(Item);
        try
        {
            var set = await Task.Run(async () =>
            {
                // .proto files are read from disk: no server address needed. Only reflection asks the server.
                var target = spec.Grpc.ProtoFiles.Count > 0 ? null
                    : Protocols.StreamTarget.Prepare(_session.Engine, Item, spec, scopes, _session.Vault, _session.Workspace.Root).Grpc;
                return await _session.Grpc.LoadAsync(spec, target!, CancellationToken.None, refresh: true);
            });
            var keep = SelectedGrpcMethod?.Display;
            GrpcMethods.Clear();
            foreach (var m in set.Services.SelectMany(s => s.Methods)) GrpcMethods.Add(new GrpcMethodChoice(m.Service, m.Name, m));
            SelectedGrpcMethod = GrpcMethods.FirstOrDefault(m => m.Display == keep) ?? GrpcMethods.FirstOrDefault();
            GrpcStatus = $"{GrpcMethods.Count} method{(GrpcMethods.Count == 1 ? "" : "s")} in {set.Services.Count} service{(set.Services.Count == 1 ? "" : "s")}"
                + (spec.Grpc.ProtoFiles.Count > 0 ? " from the .proto files" : " from server reflection");
        }
        catch (Exception e) when (e is Protocols.Grpc.ProtoException or Protocols.ProtocolException or RequestPreparationException or UriFormatException or ArgumentException or IOException)
        {
            GrpcMethods.Clear();
            SelectedGrpcMethod = null;
            GrpcStatus = e.Message;
        }
        finally { IsLoadingGrpc = false; }
    }

    /// <summary>Fills the body with a sample message for the chosen method.</summary>
    public void FillGrpcTemplate()
    {
        if (SelectedGrpcMethod?.Method is not { } m) return;
        Body.Mode = BodyMode.Raw;
        Body.Language = RawLanguage.Json;
        Body.Raw = Protocols.Grpc.ProtoCodec.Template(m.Input);
    }

    /// <summary>The request as a grpcurl command.</summary>
    public string GrpcurlCommand()
    {
        var spec = ToSpec();
        try
        {
            var target = Protocols.StreamTarget.Prepare(_session.Engine, Item, spec, _session.ScopesFor(Item), _session.Vault, _session.Workspace.Root);
            return Protocols.Grpc.Grpcurl.Generate(target.Url, target.Headers.Where(h => !h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)).ToList(),
                target.Body, spec.Grpc.Service, spec.Grpc.Method, spec.Grpc.ProtoFiles, spec.Grpc.ImportDirs);
        }
        catch (Exception e) when (e is RequestPreparationException or UriFormatException or ArgumentException)
        {
            return "Cannot generate the command: " + e.Message;
        }
    }

    // ---- scripts, checks, trace ----

    public static IReadOnlyList<ScriptSnippet> Snippets => ScriptSnippetList.All;
    public static IReadOnlyList<ScriptSnippet> PreSnippets { get; } = ScriptSnippetList.All.Where(s => s.ForPre).ToList();
    public static IReadOnlyList<ScriptSnippet> TestSnippets { get; } = ScriptSnippetList.All.Where(s => s.ForTest).ToList();

    /// <summary>Appends a snippet to the pre-request or post-response script, after a blank line.</summary>
    public void InsertSnippet(ScriptSnippet snippet, bool pre)
    {
        var current = (pre ? PreScript : TestScript).TrimEnd('\n', '\r', ' ');
        var next = current.Length == 0 ? snippet.Code : current + "\n\n" + snippet.Code;
        if (pre) PreScript = next; else TestScript = next;
    }

    public ChecksEditorViewModel Checks { get; } = new();

    // ---- GraphQL schema ----

    /// <summary>The GraphQL endpoint: the URL with variables resolved, without its query string.</summary>
    string SchemaKey()
    {
        var url = Core.Variables.VariableResolver.Resolve(Url, _session.ScopesFor(Item)).Text;
        var q = url.IndexOfAny(['?', '#']);
        return q < 0 ? url : url[..q];
    }

    void LoadCachedSchema()
    {
        if (Body.Mode != BodyMode.GraphQL || Url.Trim().Length == 0) return;
        if (_session.GraphQLSchemas.Load(SchemaKey()) is { } cached) Body.Schema = cached;
    }

    /// <summary>Asks the endpoint for its schema (introspection) and keeps it in local state for this URL.</summary>
    public async Task FetchSchemaAsync()
    {
        if (Body.IsFetchingSchema) return;
        Body.IsFetchingSchema = true;
        Body.SchemaStatus = "Fetching the schema…";
        try
        {
            var key = SchemaKey();
            var result = await Core.GraphQL.Introspection.FetchAsync((spec, ct) => _session.SendRawAsync(Item, spec, ct), ToSpec(), CancellationToken.None);
            if (result.Schema is { } schema)
            {
                try { _session.GraphQLSchemas.Save(key, result.Json!); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Body.Schema = schema;
            }
            else Body.SchemaStatus = result.Error ?? "No schema.";
        }
        finally { Body.IsFetchingSchema = false; }
    }

    /// <summary>Raised to open the benchmark page for this request as it is now.</summary>
    public event Action<RequestTabViewModel>? BenchmarkRequested;
    public void RequestBenchmark() => BenchmarkRequested?.Invoke(this);

    // ---- snapshot ----

    [ObservableProperty] bool _hasSnapshot;
    [ObservableProperty] string _snapshotIgnore = "";
    [ObservableProperty] string _snapshotInfo = "";

    /// <summary>A live, readable response of a saved request can be approved as the snapshot later sends must match.</summary>
    public bool CanApproveSnapshot => CanSaveExample;

    void LoadSnapshotState()
    {
        if (IsDraft) { HasSnapshot = false; return; }
        var snap = _session.Store.LoadSnapshot(Item);
        HasSnapshot = snap is not null;
        SnapshotIgnore = snap is null ? "" : string.Join(", ", snap.Ignore);
        SnapshotInfo = snap is null ? "" : $"Approved {snap.Approved.LocalDateTime:MMM d, HH:mm} · status {snap.Status} · {snap.Language}";
    }

    static IEnumerable<string> IgnoreList(string text) => text.Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task ApproveSnapshotAsync()
    {
        if (!CanApproveSnapshot || Response is not { } response) return;
        var item = Item;
        var snap = Core.Run.SnapshotFiles.From(response.Result, IgnoreList(SnapshotIgnore));
        if (response.RawText is { } text) snap.Body = text;
        try { await Task.Run(() => _session.Store.SaveSnapshot(item, snap)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _session.ReportError("Could not save the snapshot: " + e.Message); return; }
        LoadSnapshotState();
    }

    public void SaveSnapshotIgnore()
    {
        if (_session.Store.LoadSnapshot(Item) is not { } snap) return;
        snap.Ignore = IgnoreList(SnapshotIgnore).ToList();
        _session.Try(() => _session.Store.SaveSnapshot(Item, snap), "Could not save the snapshot");
        LoadSnapshotState();
    }

    public void RemoveSnapshot()
    {
        _session.Try(() => _session.Store.DeleteSnapshot(Item), "Could not remove the snapshot");
        LoadSnapshotState();
    }
    public int ChecksCount => Checks.Count;

    /// <summary>For the {{variable}} hover: value and scope now, and after a send where it came from, who set it and where it was used.</summary>
    public string? DescribeVariable(string name)
    {
        var secrets = _session.SecretNames(Item);
        string Show(string? v) => v is null ? "" : secrets.Contains(name) ? Core.Run.VariableTrace.Hidden : v.Length > 120 ? v[..120] + "…" : v;
        if (LastOutcome is { } outcome)
        {
            var t = Core.Run.VariableTrace.For(outcome, name, secrets);
            if (t.FinalValue is not null || t.Changes.Count > 0 || t.UsedIn.Count > 0)
            {
                var lines = new List<string> { t.FinalValue is null ? $"{name} is not defined" : $"{name} = {t.FinalValue} · {t.Source}" };
                lines.AddRange(t.Changes.Select(c => $"set by {c.Script}, line {c.Line}").Distinct());
                if (t.UsedIn.Count > 0) lines.Add("used in " + string.Join(", ", t.UsedIn));
                return string.Join("\n", lines);
            }
        }
        if (name.StartsWith('$')) return Core.Variables.DynamicVariables.Names.Contains(name[1..]) || Core.Variables.DynamicVariables.Names.Contains(name)
            ? $"{name} · a new value on every send" : $"{name} is not a dynamic variable";
        return _session.ScopesFor(Item).TryGet(name, out var value, out var scope) ? $"{name} = {Show(value)} · {scope}" : $"{name} is not defined";
    }

    public Func<string, string?> VariableInfo => DescribeVariable;

    /// <summary>Saves to disk; a failure is reported through the session and the tab stays dirty.</summary>
    public bool Save()
    {
        var spec = ToSpec();
        RequestItem? saved = null;
        var ok = _session.Try(() => saved = SaveCore(spec), $"Could not save \"{spec.Name}\"");
        if (!ok || saved is null) return false;
        _item = saved;
        RelativePath = saved.RelativePath;
        IsDraft = false;
        _loaded = spec.Clone();
        _savedFingerprint = Fingerprint(spec);
        ShowCurlNotice = false;
        _beforeCurl = null;
        HasConflict = false;
        IsDirty = false;
        OnPropertyChanged(nameof(Title));
        _ = ReloadExamplesAsync();
        return true;
    }

    RequestItem SaveCore(RequestSpec spec)
    {
        if (IsDraft || _session.Workspace.Find(RelativePath) is not RequestItem)
        {
            var parentPath = RelativePath.Contains('/') ? RelativePath[..RelativePath.LastIndexOf('/')] : "";
            var parent = _session.Workspace.Find(parentPath) as FolderItem
                         ?? _session.Workspace.Collections.FirstOrDefault()
                         ?? _session.Store.CreateCollection("My collection");
            return _session.Store.CreateRequest(parent, spec.Name, spec);
        }
        var item = Item;
        var previous = item.Spec;
        item.Spec = spec;
        try { _session.Store.Save(item); }
        catch { item.Spec = previous; throw; }
        return item;
    }

    [RelayCommand]
    async Task SendAsync()
    {
        // Streaming requests connect instead (Ctrl+Enter included).
        if (IsGrpc) AllowTypedPaths();
        if (IsStreaming) { if (!Socket.IsConnected) await Socket.ConnectAsync(); return; }
        if (IsSending) return;
        IsSending = true;
        _cts = new CancellationTokenSource();
        try
        {
            ResponseResult result;
            var started = DateTimeOffset.Now;
            try
            {
                var outcome = await _session.SendAsync(Item, ToSpec(), _cts.Token);
                LastOutcome = outcome;
                result = outcome.Response;
            }
            catch (OperationCanceledException)
            {
                result = new ResponseResult { ErrorKind = ErrorKind.Cancelled, ErrorMessage = "Cancelled.", Method = Method, ResolvedUrl = Url };
                LastOutcome = null;
            }
            catch (Exception e)
            {
                result = new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message, Method = Method, ResolvedUrl = Url };
                LastOutcome = null;
            }
            (string, string)? previous = Response is { IsError: false, IsBinary: false, RawText: { } prevText } prev ? (prevText, prev.Language) : null;
            Response?.Dispose();
            var response = new ResponseViewModel(result);
            Response = response;
            if (LastOutcome is { } done)
            {
                response.Tests = done.Tests.Select(t => new TestRow(t.Name, t.Passed, t.Skipped, t.Error, t.Source)).ToList();
                response.Visualization = done.Visualization;
            }
            await response.LoadAsync();
            response.Diff = await Task.Run(() => BuildDiff(response, previous, started));
        }
        finally
        {
            IsSending = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>The last send's scripts, tests and console (null before a send, or when it failed before running).</summary>
    [ObservableProperty] Core.Run.SendOutcome? _lastOutcome;

    // ---- saved examples ----

    public System.Collections.ObjectModel.ObservableCollection<ExampleSpec> Examples { get; } = new();
    public bool HasExamples => Examples.Count > 0;

    /// <summary>A live, readable response of a saved request can be kept as an example (not one too large to hold whole).</summary>
    public bool CanSaveExample => !IsDraft && Response is { IsError: false, IsExample: false, IsBinary: false, IsLarge: false };

    partial void OnResponseChanged(ResponseViewModel? value)
    {
        OnPropertyChanged(nameof(CanSaveExample));
        OnPropertyChanged(nameof(CanApproveSnapshot));
        if (value is not null) value.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ResponseViewModel.IsLarge)) OnPropertyChanged(nameof(CanSaveExample)); };
    }

    partial void OnIsDraftChanged(bool value) => OnPropertyChanged(nameof(CanSaveExample));

    /// <summary>Re-reads the request's examples off the UI thread.</summary>
    public async Task ReloadExamplesAsync()
    {
        if (IsDraft) { Examples.Clear(); OnPropertyChanged(nameof(HasExamples)); return; }
        var item = Item;
        IReadOnlyList<ExampleSpec>? list = null;
        try { list = await Task.Run(() => _session.Store.Examples(item)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _session.ReportError($"Could not read the saved examples: {e.Message}"); }
        Examples.Clear();
        foreach (var e in list ?? []) Examples.Add(e);
        OnPropertyChanged(nameof(HasExamples));
    }

    /// <summary>Writes the current response (status, headers, body) and the request as it is now beside the request, off the UI thread.</summary>
    public async Task<ExampleSpec?> SaveAsExampleAsync(string name)
    {
        if (!CanSaveExample || Response is not { } response) return null;
        var example = new ExampleSpec
        {
            Name = name.Trim().Length == 0 ? "Example" : name.Trim(),
            Status = response.Result.Status ?? 0,
            Reason = response.Result.Reason,
            // Cookies set by the server are session state, not documentation: they stay out of workspace files.
            Headers = response.Headers.Where(h => !h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                .Select(h => new KeyValueRow(h.Key, h.Value)).ToList(),
            Body = response.RawText ?? "",
            Language = response.Language,
            Request = ToSpec(),
        };
        var item = Item;
        ExampleSpec saved;
        try { saved = await Task.Run(() => _session.Store.SaveExample(item, example)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _session.ReportError($"Could not save the example \"{example.Name}\": {e.Message}");
            return null;
        }
        await ReloadExamplesAsync();
        return Examples.FirstOrDefault(e => e.Slug == saved.Slug) ?? saved;
    }

    public void ShowExample(ExampleSpec example)
    {
        Response?.Dispose();
        var response = ResponseViewModel.FromExample(example);
        Response = response;
        _ = response.LoadAsync();
    }

    public async Task DeleteExampleAsync(ExampleSpec example)
    {
        if (!_session.Try(() => _session.Store.DeleteExample(Item, example), $"Could not delete the example \"{example.Name}\"")) return;
        await ReloadExamplesAsync();
        if (Response is { IsExample: true }) { Response.Dispose(); Response = null; }
    }

    ResponseDiffViewModel BuildDiff(ResponseViewModel response, (string, string)? previous, DateTimeOffset started)
    {
        IReadOnlyList<ExampleSpec> examples = [];
        IEnumerable<Core.State.HistoryEntry> history = [];
        Core.Run.Snapshot? snapshot = null;
        try
        {
            examples = _session.Store.Examples(Item);
            snapshot = _session.Store.LoadSnapshot(Item);
            // Earlier sends of this same request (method and URL without query), newest first; never the one just made.
            var key = UrlKey(response.Result.ResolvedUrl);
            history = _session.History.Days().OrderByDescending(d => d).Take(7)
                .SelectMany(d => _session.History.Day(d).Reverse())
                .Where(h => h.At < started && h.Method == response.Result.Method && UrlKey(h.Url) == key);
            return ResponseDiffViewModel.For(response, previous, examples, history.Take(10).ToList(), snapshot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return ResponseDiffViewModel.For(response, previous, examples, [], snapshot);
        }
    }

    static string UrlKey(string url)
    {
        var q = url.IndexOfAny(['?', '#']);
        return q < 0 ? url : url[..q];
    }

    /// <summary>The request as it would be sent now (active environment, auth applied), rendered for code.</summary>
    public Core.CodeGen.RenderedRequest Render(bool resolveVariables = true)
    {
        var spec = ToSpec();
        var (auth, owner) = Core.Auth.AuthResolver.Effective(Item, spec.Auth);
        return Core.CodeGen.RenderedRequest.From(spec, auth, owner,
            resolveVariables ? _session.ScopesFor(Item) : new Core.Variables.VariableScopes(), _session.Vault, _session.Workspace.Root);
    }

    // ---- code panel ----

    [ObservableProperty] bool _showCode;
    [ObservableProperty] Core.CodeGen.ICodeGenerator _codeGenerator = Core.CodeGen.CodeGenerators.All[0];
    [ObservableProperty] bool _codeResolveVariables = true;

    public IReadOnlyList<Core.CodeGen.ICodeGenerator> CodeGenerators => Core.CodeGen.CodeGenerators.All;

    public string CodeText
    {
        get
        {
            if (!ShowCode) return "";
            if (IsGrpc) return GrpcurlCommand();
            if (IsStreaming) return "Code generation is for HTTP requests.";
            try { return CodeGenerator.Generate(Render(CodeResolveVariables)); }
            catch (ArgumentException e) { return "Cannot generate code: " + e.Message.Split(" (Parameter")[0]; }
        }
    }

    partial void OnShowCodeChanged(bool value) => OnPropertyChanged(nameof(CodeText));
    partial void OnCodeGeneratorChanged(Core.CodeGen.ICodeGenerator value) => OnPropertyChanged(nameof(CodeText));
    partial void OnCodeResolveVariablesChanged(bool value) => OnPropertyChanged(nameof(CodeText));

    /// <summary>The request as a cURL command, or null when it cannot be one (an invalid method).</summary>
    public string? CopyAsCurl(Core.CodeGen.CurlShell shell = Core.CodeGen.CurlShell.Bash)
    {
        try { return Core.CodeGen.CurlGenerator.Generate(Render(), shell); }
        catch (ArgumentException e)
        {
            _session.ReportError("Cannot copy as cURL: " + e.Message.Split(" (Parameter")[0]);
            return null;
        }
    }

    // ---- disk changes ----

    public void OnExternalChange(WorkspaceChangeKind kind)
    {
        if (kind == WorkspaceChangeKind.Removed)
        {
            IsDraft = true;
            IsDirty = true;
            return;
        }
        if (_session.Workspace.Find(RelativePath) is not RequestItem fresh) return;
        _item = fresh;
        if (IsDirty) HasConflict = true;
        else LoadSpec(fresh.Spec);
    }

    public void ReloadFromDisk()
    {
        if (_session.Workspace.Find(RelativePath) is RequestItem fresh)
        {
            _item = fresh;
            IsDraft = false;
            LoadSpec(fresh.Spec);
        }
        HasConflict = false;
    }

    public void KeepMine() => HasConflict = false;

    public void Renamed(string newPath)
    {
        RelativePath = newPath;
        if (_session.Workspace.Find(newPath) is RequestItem fresh) _item = fresh;
        OnPropertyChanged(nameof(Title));
    }

    public void Dispose()
    {
        _session.PropertyChanged -= SessionChanged;
        _cts?.Cancel();
        Response?.Dispose();
        Socket.Dispose();
    }
}
