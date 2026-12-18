using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class AtomicFileTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task AtomicFile_WaitsOutABriefLock()
    {
        var path = _dir.File("r.req.piml");
        File.WriteAllText(path, "old");
        // Another process (a virus scanner, the file watcher) has the file open for a moment.
        var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () => { await Task.Delay(150); holder.Dispose(); });
        AtomicFile.WriteAllText(path, "new");
        await release;
        Assert.Equal("new", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }
}
