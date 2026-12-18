using Jint;
using Jint.Native;

namespace Anwebte.Scripting;

/// <summary>
/// Timers and pending host operations for one script run. Everything that touches the engine happens on the
/// loop, one step at a time, so the engine is never used from two threads at once.
/// </summary>
internal sealed class EventLoop(Engine engine, long memoryLimit, long memoryBaseline)
{
    /// <summary>Thrown when memory the script keeps across timer callbacks passes the limit (Jint counts per call only).</summary>
    public sealed class RetainedMemoryException() : Exception("The script kept too much memory.");

    void CheckMemory()
    {
        // Cheap check first; a forced collection confirms the memory is really held before failing the script.
        if (GC.GetTotalMemory(false) - memoryBaseline <= memoryLimit) return;
        if (GC.GetTotalMemory(true) - memoryBaseline > memoryLimit) throw new RetainedMemoryException();
    }

    sealed record Timer(int Id, DateTimeOffset Due, long Seq, JsValue Callback, JsValue[] Args, TimeSpan? Repeat);

    readonly SortedSet<Timer> _timers = new(Comparer<Timer>.Create((a, b) =>
        a.Due != b.Due ? a.Due.CompareTo(b.Due) : a.Seq.CompareTo(b.Seq)));
    readonly Dictionary<int, Timer> _byId = new();
    readonly List<(Task Work, Action OnDone)> _pending = new();
    long _seq;
    int _nextId = 1;

    public int SetTimer(JsValue callback, double ms, JsValue[] args, bool repeat)
    {
        var delay = TimeSpan.FromMilliseconds(double.IsFinite(ms) && ms > 0 ? ms : 0);
        var t = new Timer(_nextId++, DateTimeOffset.UtcNow + delay, _seq++, callback, args ?? [], repeat ? delay : null);
        _timers.Add(t);
        _byId[t.Id] = t;
        return t.Id;
    }

    public void ClearTimer(int id)
    {
        if (_byId.Remove(id, out var t)) _timers.Remove(t);
    }

    /// <summary>A host operation (e.g. a request) the script waits on; <paramref name="onDone"/> runs on the loop when it finishes.</summary>
    public void Track(Task work, Action onDone) => _pending.Add((work, onDone));

    public async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Host operations that already finished run first.
            var done = _pending.FindIndex(p => p.Work.IsCompleted);
            if (done >= 0)
            {
                var (_, onDone) = _pending[done];
                _pending.RemoveAt(done);
                CheckMemory();
                onDone();
                engine.Advanced.ProcessTasks();
                continue;
            }
            if (_timers.Count == 0 && _pending.Count == 0) return;

            var next = _timers.Count > 0 ? _timers.Min : null;
            var wait = next is null ? Timeout.InfiniteTimeSpan : next.Due - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero || next is null)
            {
                var waits = _pending.Select(p => p.Work).ToList();
                if (wait != Timeout.InfiniteTimeSpan) waits.Add(Task.Delay(wait, ct));
                else waits.Add(Task.Delay(Timeout.Infinite, ct));
                await Task.WhenAny(waits).ConfigureAwait(false);
                continue;
            }

            _timers.Remove(next);
            if (next.Repeat is { } every)
            {
                var again = next with { Due = DateTimeOffset.UtcNow + every, Seq = _seq++ };
                _timers.Add(again);
                _byId[next.Id] = again;
            }
            else _byId.Remove(next.Id);
            CheckMemory();
            engine.Invoke(next.Callback, next.Args.Cast<object?>().ToArray());
            engine.Advanced.ProcessTasks();
        }
    }
}
