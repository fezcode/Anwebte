using System.Collections.Concurrent;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Protocols.Grpc;

/// <summary>
/// Finds a gRPC request's method: from its .proto files (parsed once per set of file versions) or by server reflection
/// (asked once per server until <see cref="Forget"/>). Shared by the app, the runner and the CLI.
/// </summary>
public sealed class GrpcResolver(string workspaceRoot)
{
    readonly ConcurrentDictionary<string, ProtoSet> _files = new();
    readonly ConcurrentDictionary<string, ProtoSet> _reflected = new();
    // A server that just failed reflection is not asked again for a few seconds (one dead server costs one timeout).
    readonly ConcurrentDictionary<string, (DateTime At, Exception Error)> _failed = new();

    /// <summary>A path from a request: relative to the workspace, or absolute. Only .proto files are read.</summary>
    public string Resolve(string path)
    {
        var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(workspaceRoot, path));
        return full;
    }

    public async Task<ProtoSet> LoadAsync(RequestSpec spec, GrpcTarget target, CancellationToken ct, bool refresh = false)
    {
        if (spec.Grpc.ProtoFiles.Count > 0)
        {
            var files = spec.Grpc.ProtoFiles.Select(Resolve).ToList();
            foreach (var f in files)
                if (!f.EndsWith(".proto", StringComparison.OrdinalIgnoreCase)) throw new ProtoException($"{f} is not a .proto file.");
            var dirs = spec.Grpc.ImportDirs.Select(Resolve).ToList();
            var key = string.Join("|", files.Concat(dirs)) + "|" + string.Join("|", files.Select(f => File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks : 0));
            if (!refresh && _files.TryGetValue(key, out var cached)) return cached;
            var set = await Task.Run(() => ProtoSet.Load(files, dirs), ct).ConfigureAwait(false);
            _files[key] = set;
            return set;
        }
        if (!spec.Grpc.UseReflection) throw new ProtoException("Add the service's .proto files, or turn on server reflection.");
        var server = target.Address.GetLeftPart(UriPartial.Authority);
        if (!refresh && _reflected.TryGetValue(server, out var known)) return known;
        if (!refresh && _failed.TryGetValue(server, out var failed) && DateTime.UtcNow - failed.At < TimeSpan.FromSeconds(10))
            throw new ProtoException(failed.Error.Message, failed.Error);
        try
        {
            var reflected = await GrpcReflection.LoadAsync(target, ct).ConfigureAwait(false);
            _reflected[server] = reflected;
            _failed.TryRemove(server, out _);
            return reflected;
        }
        catch (Exception e) when (e is ProtoException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _failed[server] = (DateTime.UtcNow, e);
            throw;
        }
        catch (OperationCanceledException e)
        {
            _failed[server] = (DateTime.UtcNow, new ProtoException($"{server} did not answer reflection in time.", e));
            throw;
        }
    }

    public async Task<GrpcMethod> MethodAsync(RequestSpec spec, GrpcTarget target, CancellationToken ct)
    {
        if (spec.Grpc.Service.Length == 0 || spec.Grpc.Method.Length == 0) throw new ProtoException("Choose a method first.");
        var set = await LoadAsync(spec, target, ct).ConfigureAwait(false);
        return set.Method(spec.Grpc.Service, spec.Grpc.Method)
            ?? throw new ProtoException($"{spec.Grpc.Service}/{spec.Grpc.Method} is not among the server's methods ({string.Join(", ", set.Services.Select(s => s.FullName))}).");
    }

    /// <summary>Asks the server again next time (after it changed).</summary>
    public void Forget(Uri address) => _reflected.TryRemove(address.GetLeftPart(UriPartial.Authority), out _);
}

/// <summary>Unary gRPC for the send pipeline: the response pane, history, scripts and runs see a status, metadata and a JSON body.</summary>
public sealed class GrpcSender(HttpEngine engine, SecretVault vault, string workspaceRoot, GrpcResolver resolver) : IGrpcSender
{
    public async Task<ResponseResult> SendAsync(RequestItem item, RequestSpec spec, VariableScopes scopes, CancellationToken ct)
    {
        StreamTarget target;
        try { target = StreamTarget.Prepare(engine, item, spec, scopes, vault, workspaceRoot); }
        catch (Exception e) when (e is RequestPreparationException or UriFormatException or ArgumentException)
        {
            return Error(spec, e.Message);
        }
        try
        {
            var method = await resolver.MethodAsync(spec, target.Grpc, ct).ConfigureAwait(false);
            if (method.ClientStreaming || method.ServerStreaming)
                return Error(spec, $"{method.Path} is {method.Kind}: connect to it from the Messages tab.", target);
            var body = target.Body.Trim().Length > 0 ? target.Body : "{}";
            var deadline = spec.Grpc.DeadlineMs > 0 ? TimeSpan.FromMilliseconds(spec.Grpc.DeadlineMs)
                : spec.Settings.TimeoutMs is > 0 and var ms ? TimeSpan.FromMilliseconds(ms) : (TimeSpan?)null;
            var r = await GrpcCall.UnaryAsync(target.Grpc, method, body, deadline, ct).ConfigureAwait(false);
            return new ResponseResult
            {
                Status = r.StatusCode,
                Reason = r.StatusName,
                Method = RequestKinds.Tag(RequestKinds.Grpc, ""),
                ResolvedUrl = target.Url.ToString().TrimEnd('/') + method.Path,
                Headers = r.Headers.Concat(r.Trailers).ToList(),
                RequestHeaders = target.Headers,
                Body = r.Ok ? ResponseBody.FromText(r.Body ?? "{}", "application/json; charset=utf-8") : ResponseBody.FromText(r.StatusDetail),
                Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, r.Elapsed),
            };
        }
        catch (Exception e) when (e is ProtoException or ProtocolException)
        {
            return Error(spec, e.Message, target);
        }
    }

    static ResponseResult Error(RequestSpec spec, string message, StreamTarget? target = null) => new()
    {
        ErrorKind = ErrorKind.Other, ErrorMessage = message, Method = RequestKinds.Tag(RequestKinds.Grpc, ""), ResolvedUrl = target?.Url.ToString() ?? spec.Url,
    };
}
