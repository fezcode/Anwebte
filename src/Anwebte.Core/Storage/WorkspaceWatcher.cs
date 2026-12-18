using Anwebte.Core.Model;

namespace Anwebte.Core.Storage;

public enum WorkspaceChangeKind { Changed, Added, Removed, StructureChanged }

/// <summary>A change on disk. Paths use '/' and are relative to the workspace root, with extension.</summary>
public sealed record WorkspaceChange(WorkspaceChangeKind Kind, string RelativePath);

/// <summary>
/// Reports changes made to workspace files by anything other than this app (git, editors), debounced and batched.
/// A burst over <see cref="BurstLimit"/> files (a branch switch) is reported as one StructureChanged.
/// </summary>
public sealed class WorkspaceWatcher : IDisposable
{
    public const int BurstLimit = 20;
    static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    static readonly TimeSpan OwnWriteWindow = TimeSpan.FromSeconds(2);

    readonly string _root;
    readonly Func<WorkspaceStore> _store;
    readonly FileSystemWatcher _fsw;
    readonly Timer _timer;
    readonly object _gate = new();
    readonly Dictionary<string, WorkspaceChangeKind> _pending = new(StringComparer.OrdinalIgnoreCase);
    bool _overflow;

    public event Action<IReadOnlyList<WorkspaceChange>>? Changed;

    public WorkspaceWatcher(Workspace ws, WorkspaceStore store) : this(ws.Root, () => store) { }

    /// <summary>Watches <paramref name="root"/>; <paramref name="store"/> returns the current store, which may be replaced on reload.</summary>
    public WorkspaceWatcher(string root, Func<WorkspaceStore> store)
    {
        _root = root;
        _store = store;
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _fsw = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        _fsw.Changed += (_, e) => Note(e.FullPath, WorkspaceChangeKind.Changed);
        _fsw.Created += (_, e) => Note(e.FullPath, WorkspaceChangeKind.Added);
        _fsw.Deleted += (_, e) => Note(e.FullPath, WorkspaceChangeKind.Removed);
        _fsw.Renamed += (_, e) =>
        {
            Note(e.OldFullPath, WorkspaceChangeKind.Removed);
            Note(e.FullPath, WorkspaceChangeKind.Added);
        };
        _fsw.Error += (_, _) => { lock (_gate) _overflow = true; Arm(); };
        _fsw.EnableRaisingEvents = true;
    }

    void Note(string fullPath, WorkspaceChangeKind kind)
    {
        var rel = Path.GetRelativePath(_root, fullPath).Replace('\\', '/');
        if (rel.StartsWith(".git/", StringComparison.Ordinal) || rel == ".git" || rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || rel.Split('/').Any(p => p.StartsWith('.') && p.Length > 1 && p != ".."))
            return;
        // A directory change event says nothing beyond the file events it comes with.
        if (kind == WorkspaceChangeKind.Changed && Directory.Exists(fullPath)) return;
        lock (_gate)
        {
            // Added then changed stays Added; anything then removed is Removed.
            if (!_pending.TryGetValue(rel, out var existing) || kind == WorkspaceChangeKind.Removed || existing != WorkspaceChangeKind.Added)
                _pending[rel] = kind;
        }
        Arm();
    }

    /// <summary>
    /// A write is ours when the file still has the time and size the store left it with; a removal is ours when
    /// the store removed it recently and it is still gone; a directory event is ours when the store touched it recently.
    /// </summary>
    bool IsOwn(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        if (!_store().OwnWrites.TryGetValue(full, out var own)) return false;
        var info = new FileInfo(full);
        if (own.Length < 0) return !info.Exists && !Directory.Exists(full) && DateTime.UtcNow - own.At < OwnWriteWindow;
        if (info.Exists) return info.LastWriteTimeUtc == own.LastWriteUtc && info.Length == own.Length;
        return Directory.Exists(full) && DateTime.UtcNow - own.At < OwnWriteWindow;
    }

    void Arm() => _timer.Change(Debounce, Timeout.InfiniteTimeSpan);

    void Flush()
    {
        List<WorkspaceChange> batch;
        lock (_gate)
        {
            // Ownership is judged at flush time: by then the store has recorded every write it made.
            foreach (var key in _pending.Keys.Where(k => IsOwn(Path.Combine(_root, k.Replace('/', Path.DirectorySeparatorChar)))).ToList())
                _pending.Remove(key);
            if (_pending.Count == 0 && !_overflow) return;
            batch = _overflow || _pending.Count > BurstLimit
                ? [new WorkspaceChange(WorkspaceChangeKind.StructureChanged, "")]
                : _pending.Select(p => new WorkspaceChange(p.Value, p.Key)).ToList();
            _pending.Clear();
            _overflow = false;
        }
        try { Changed?.Invoke(batch); }
        catch (Exception e)
        {
            // A timer thread must never take the process down; listeners report their own failures.
            System.Diagnostics.Trace.WriteLine($"WorkspaceWatcher listener failed: {e}");
        }
    }

    public void Dispose()
    {
        _fsw.EnableRaisingEvents = false;
        _fsw.Dispose();
        _timer.Dispose();
    }
}
