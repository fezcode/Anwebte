using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class GrpcSourceUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    const string Proto = """
        syntax = "proto3";
        package demo;
        service Greeter { rpc Hello (HelloRequest) returns (HelloReply); }
        message HelloRequest { string name = 1; }
        message HelloReply { string message = 1; }
        """;

    [Fact]
    public async Task Grpc_AddProtoFiles_LoadsMethods_And_ReflectionClearsThem()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Shop");
        var r = s.Store.CreateRequest(c, "Hello", new RequestSpec { Kind = RequestKinds.Grpc, Url = "" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var tab = vm.Open(r);
        Assert.True(tab.IsGrpc);
        Assert.Contains("reflection", tab.GrpcSource);

        // No server address yet: .proto files need none. A .proto file outside the workspace: kept as its full path, its folder becomes an import folder, methods load.
        var outside = Directory.CreateDirectory(_dir.File("elsewhere")).FullName;
        var file = Path.Combine(outside, "greeter.proto");
        File.WriteAllText(file, Proto);
        await tab.AddProtoFilesAsync([file]);
        Assert.Equal([file], tab.ProtoFiles);
        Assert.Contains(outside, tab.GrpcImportDirsText);
        Assert.Contains(tab.GrpcMethods, m => m.Display == "demo.Greeter/Hello");
        Assert.Contains(".proto", tab.GrpcStatus);
        Assert.Contains("1 .proto file", tab.GrpcSource);

        // Inside the workspace: a path relative to it, as files there are shared with the team.
        var inside = Directory.CreateDirectory(Path.Combine(root, "protos")).FullName;
        File.WriteAllText(Path.Combine(inside, "more.proto"), Proto.Replace("package demo;", "package more;"));
        await tab.AddProtoFilesAsync([Path.Combine(inside, "more.proto")]);
        Assert.Contains("protos/more.proto", tab.ProtoFiles);

        tab.RemoveProtoFile(file);
        Assert.Equal(["protos/more.proto"], tab.ProtoFiles);

        await tab.UseServerReflectionAsync();
        Assert.Empty(tab.ProtoFiles);
        Assert.True(tab.GrpcUseReflection);
        Assert.Contains("reflection", tab.GrpcSource);
    }
}
