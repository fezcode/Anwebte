using System.Globalization;
using System.Text;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.State;

public sealed record HistoryEntry(
    DateTimeOffset At, string Method, string Url, int? Status, double TotalMs, long Bytes,
    string? Error, RequestSpec Request, string? BodyHead, IReadOnlyList<HistoryTest>? Tests = null);

/// <summary>A test result as history keeps it: name and outcome.</summary>
public sealed record HistoryTest(string Name, bool Passed);

/// <summary>Sent requests, one PIML file per local day.</summary>
public sealed class HistoryStore(string dir)
{
    public const int MaxBodyHead = 256 * 1024;
    readonly object _gate = new();

    string DayFile(DateOnly day) => Path.Combine(dir, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".piml");

    readonly Dictionary<DateOnly, int> _counts = new();

    /// <summary>Appends one entry to the day's file (no re-read, no rewrite).</summary>
    public void Add(HistoryEntry e)
    {
        if (e.BodyHead is { Length: > MaxBodyHead }) e = e with { BodyHead = e.BodyHead[..MaxBodyHead] };
        var day = DateOnly.FromDateTime(e.At.LocalDateTime);
        var text = Piml.Piml.Write(new PimlObject { { "entries", new PimlArray { ToPiml(e) } } }).Replace("\r\n", "\n");
        lock (_gate)
        {
            Directory.CreateDirectory(dir);
            var file = DayFile(day);
            var before = CountFor(day, locked: true);
            if (!File.Exists(file)) File.WriteAllText(file, text, new UTF8Encoding(false));
            else
            {
                // Everything after the "(entries)" line is one list item; appending it extends the list.
                var item = text[(text.IndexOf('\n') + 1)..];
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
                var bytes = new UTF8Encoding(false).GetBytes(item.EndsWith('\n') ? item : item + "\n");
                stream.Write(bytes);
            }
            _counts[day] = before + 1;
        }
    }

    /// <summary>How many entries a day has, without parsing them (counted once, then kept up to date).</summary>
    public int CountFor(DateOnly day) => CountFor(day, locked: false);

    int CountFor(DateOnly day, bool locked)
    {
        if (!locked) Monitor.Enter(_gate);
        try
        {
            if (_counts.TryGetValue(day, out var n)) return n;
            var file = DayFile(day);
            n = 0;
            if (File.Exists(file))
                foreach (var line in File.ReadLines(file))
                    if (line.StartsWith("  >", StringComparison.Ordinal)) n++;
            _counts[day] = n;
            return n;
        }
        finally
        {
            if (!locked) Monitor.Exit(_gate);
        }
    }

    /// <summary>Removes one entry (matched by its time, method and URL); a day left empty goes away. False when it is not there.</summary>
    public bool Delete(DateOnly day, HistoryEntry entry)
    {
        lock (_gate)
        {
            var entries = Day(day).ToList();
            var i = entries.FindIndex(e => e.At == entry.At && e.Method == entry.Method && e.Url == entry.Url);
            if (i < 0) return false;
            entries.RemoveAt(i);
            var file = DayFile(day);
            if (entries.Count == 0) File.Delete(file);
            else
            {
                var arr = new PimlArray();
                foreach (var e in entries) arr.Add(ToPiml(e));
                AtomicFile.WriteAllText(file, Piml.Piml.Write(new PimlObject { { "entries", arr } }).Replace("\r\n", "\n"));
            }
            _counts[day] = entries.Count;
            return true;
        }
    }

    /// <summary>Removes a whole day.</summary>
    public void DeleteDay(DateOnly day)
    {
        lock (_gate)
        {
            var file = DayFile(day);
            if (File.Exists(file)) File.Delete(file);
            _counts[day] = 0;
        }
    }

    /// <summary>Removes every day.</summary>
    public void Clear()
    {
        foreach (var day in Days()) DeleteDay(day);
    }

    /// <summary>Removes days before the last <paramref name="keepDays"/> (counting today); 0 keeps everything. Returns the days removed.</summary>
    public int Prune(int keepDays, DateOnly today)
    {
        if (keepDays <= 0) return 0;
        var oldest = today.AddDays(-(keepDays - 1));
        var gone = 0;
        foreach (var day in Days().Where(d => d < oldest))
        {
            DeleteDay(day);
            gone++;
        }
        return gone;
    }

    public IReadOnlyList<DateOnly> Days()
    {
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.piml")
            .Select(f => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null)
            .Where(d => d is not null).Select(d => d!.Value).OrderByDescending(d => d).ToList();
    }

    public IReadOnlyList<HistoryEntry> Day(DateOnly day)
    {
        var file = DayFile(day);
        if (!File.Exists(file)) return [];
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(file));
            return Items(root, "entries").Select(FromPiml).ToList();
        }
        catch (PimlException) { return []; }
    }

    public IReadOnlyList<HistoryEntry> Search(string text, int max = 200)
    {
        var result = new List<HistoryEntry>();
        foreach (var day in Days())
        {
            foreach (var e in Day(day).Reverse())
            {
                if (e.Url.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Method.Equals(text, StringComparison.OrdinalIgnoreCase)
                    || e.Request.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(e);
                    if (result.Count >= max) return result;
                }
            }
        }
        return result;
    }

    static PimlObject ToPiml(HistoryEntry e)
    {
        var o = new PimlObject
        {
            { "at", new PimlString(e.At.ToString("O", CultureInfo.InvariantCulture)) },
            { "method", new PimlString(e.Method) },
            { "url", new PimlString(e.Url) },
            { "ms", e.TotalMs },
            { "bytes", e.Bytes },
        };
        if (e.Status is { } s) o.Add("status", s);
        if (e.Error is not null) o.Add("error", new PimlString(e.Error));
        var output = RequestFileCodec.Write(e.Request, "h");
        o.Add("request", Encode(output.Text));
        if (output.Sidecars.Count > 0)
        {
            var files = new PimlArray();
            foreach (var (name, content) in output.Sidecars)
                files.Add(new PimlObject { { "name", new PimlString(name) }, { "content", Encode(content) } });
            o.Add("files", files);
        }
        if (e.BodyHead is not null) o.Add("body", Encode(e.BodyHead));
        if (e.Tests is { Count: > 0 } tests)
        {
            var list = new PimlArray();
            foreach (var t in tests) list.Add(new PimlObject { { "name", new PimlString(t.Name) }, { "passed", t.Passed } });
            o.Add("tests", list);
        }
        return o;
    }

    static HistoryEntry FromPiml(PimlObject o)
    {
        var requestText = Decode(Str(o, "request"));
        var files = Items(o, "files").ToDictionary(f => Str(f, "name") ?? "", f => Decode(Str(f, "content")) ?? "");
        var request = requestText is null ? new RequestSpec() : RequestFileCodec.Read(requestText, n => files.GetValueOrDefault(n, ""));
        return new HistoryEntry(
            DateTimeOffset.Parse(Str(o, "at") ?? DateTimeOffset.MinValue.ToString("O"), CultureInfo.InvariantCulture),
            Str(o, "method") ?? "", Str(o, "url") ?? "",
            Long(o, "status") is { } s ? (int)s : null,
            o.TryGetValue("ms", out var ms) ? ms switch { PimlFloat f => f.Value, PimlInteger i => i.Value, _ => 0 } : 0,
            Long(o, "bytes") ?? 0,
            Str(o, "error"), request, Decode(Str(o, "body")),
            Items(o, "tests").Select(t => new HistoryTest(Str(t, "name") ?? "", t.TryGetValue("passed", out var p) && p is PimlBoolean { Value: true })).ToList() is { Count: > 0 } ts ? ts : null);
    }

    // Base64 keeps arbitrary text (CRLF, trailing spaces) exact inside a single PIML value.
    static PimlString Encode(string s) => new(Convert.ToBase64String(Encoding.UTF8.GetBytes(s)));

    static string? Decode(string? s)
    {
        if (s is null) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
        catch (FormatException) { return s; }
    }
}
