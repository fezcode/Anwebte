using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using V1 = Grpc.Reflection.V1;
using V1Alpha = Grpc.Reflection.V1Alpha;

namespace Anwebte.Protocols.Grpc;

/// <summary>
/// Asks a server for its services and their descriptors (grpc.reflection.v1, falling back to v1alpha). Runs only when the
/// user asks for it, through the same stack and metadata as the call itself.
/// </summary>
public static class GrpcReflection
{
    const string ReflectionService = "grpc.reflection.v1.ServerReflection";
    const string ReflectionAlpha = "grpc.reflection.v1alpha.ServerReflection";

    public static async Task<ProtoSet> LoadAsync(GrpcTarget target, CancellationToken ct, TimeSpan? timeout = null)
    {
        using var channel = target.Channel();
        var options = new CallOptions(target.Headers(), DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30)), ct);
        try
        {
            try { return await WithV1(new V1.ServerReflection.ServerReflectionClient(channel), options).ConfigureAwait(false); }
            catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
            {
                return await WithAlpha(new V1Alpha.ServerReflection.ServerReflectionClient(channel), options).ConfigureAwait(false);
            }
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
        {
            throw new ProtoException("The server does not offer reflection. Add its .proto files to the request instead.", e);
        }
        catch (RpcException e)
        {
            throw new ProtoException($"Reflection failed: {GrpcCall.StatusName(e.StatusCode)} {(int)e.StatusCode} · {GrpcCall.Reason(e)}", e);
        }
    }

    // The two versions have the same shape in different namespaces; each gets a small adapter.
    static Task<ProtoSet> WithV1(V1.ServerReflection.ServerReflectionClient client, CallOptions options) => Run<V1.ServerReflectionRequest, V1.ServerReflectionResponse>(
        options,
        o => { var call = client.ServerReflectionInfo(o); return (call.RequestStream.WriteAsync, call.RequestStream.CompleteAsync, call.ResponseStream, call); },
        host => new V1.ServerReflectionRequest { ListServices = "*" },
        symbol => new V1.ServerReflectionRequest { FileContainingSymbol = symbol },
        file => new V1.ServerReflectionRequest { FileByFilename = file },
        r => r.ErrorResponse is { } err ? throw new ProtoException($"Reflection: {err.ErrorMessage}")
            : r.MessageResponseCase == V1.ServerReflectionResponse.MessageResponseOneofCase.ListServicesResponse
                ? (r.ListServicesResponse.Service.Select(s => s.Name).ToList(), null)
                : (null, r.FileDescriptorResponse?.FileDescriptorProto.ToList()));

    static Task<ProtoSet> WithAlpha(V1Alpha.ServerReflection.ServerReflectionClient client, CallOptions options) => Run<V1Alpha.ServerReflectionRequest, V1Alpha.ServerReflectionResponse>(
        options,
        o => { var call = client.ServerReflectionInfo(o); return (call.RequestStream.WriteAsync, call.RequestStream.CompleteAsync, call.ResponseStream, call); },
        host => new V1Alpha.ServerReflectionRequest { ListServices = "*" },
        symbol => new V1Alpha.ServerReflectionRequest { FileContainingSymbol = symbol },
        file => new V1Alpha.ServerReflectionRequest { FileByFilename = file },
        r => r.ErrorResponse is { } err ? throw new ProtoException($"Reflection: {err.ErrorMessage}")
            : r.MessageResponseCase == V1Alpha.ServerReflectionResponse.MessageResponseOneofCase.ListServicesResponse
                ? (r.ListServicesResponse.Service.Select(s => s.Name).ToList(), null)
                : (null, r.FileDescriptorResponse?.FileDescriptorProto.ToList()));

    static async Task<ProtoSet> Run<TReq, TRes>(CallOptions options,
        Func<CallOptions, (Func<TReq, Task> Write, Func<Task> Complete, IAsyncStreamReader<TRes> Read, IDisposable Call)> open,
        Func<string, TReq> list, Func<string, TReq> bySymbol, Func<string, TReq> byFile,
        Func<TRes, (List<string>? Services, List<ByteString>? Files)> read)
    {
        var (write, complete, reader, call) = open(options);
        using (call)
        {
            async Task<(List<string>? Services, List<ByteString>? Files)> Ask(TReq req)
            {
                await write(req).ConfigureAwait(false);
                if (!await reader.MoveNext(options.CancellationToken).ConfigureAwait(false)) throw new ProtoException("The server ended reflection early.");
                return read(reader.Current);
            }

            var services = (await Ask(list("*")).ConfigureAwait(false)).Services ?? [];
            var files = new Dictionary<string, FileDescriptorProto>(StringComparer.Ordinal);
            void Take(List<ByteString>? bytes)
            {
                foreach (var b in bytes ?? []) { var f = FileDescriptorProto.Parser.ParseFrom(b); files.TryAdd(f.Name, f); }
            }
            foreach (var s in services.Where(s => s is not (ReflectionService or ReflectionAlpha)))
                Take((await Ask(bySymbol(s)).ConfigureAwait(false)).Files);
            // Imports the server did not send along.
            for (var guard = 0; guard < 1000; guard++)
            {
                var missing = files.Values.SelectMany(f => f.Dependency).FirstOrDefault(d => !files.ContainsKey(d) && !d.StartsWith("google/protobuf/", StringComparison.Ordinal));
                if (missing is null) break;
                var before = files.Count;
                Take((await Ask(byFile(missing)).ConfigureAwait(false)).Files);
                if (files.Count == before) throw new ProtoException($"The server did not send the import {missing}.");
            }
            await complete().ConfigureAwait(false);
            var set = ProtoSet.FromDescriptorSet(files.Values);
            return set;
        }
    }
}
