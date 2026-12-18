using System.Globalization;
using Anwebte.Core.Model;
using Piml;

namespace Anwebte.Core.Storage;

/// <summary>Small helpers for reading and writing PIML trees by hand.</summary>
public static class PimlMap
{
    public static string? Str(PimlObject obj, string key) =>
        obj.TryGetValue(key, out var node) ? Scalar(node) : null;

    public static string? Scalar(PimlNode node) => node switch
    {
        PimlString s => s.Value,
        PimlNull => null,
        PimlInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
        PimlFloat f => f.Value.ToString("R", CultureInfo.InvariantCulture),
        PimlBoolean b => b.Value ? "true" : "false",
        _ => null,
    };

    public static bool Bool(PimlObject obj, string key, bool fallback) =>
        obj.TryGetValue(key, out var node) ? node switch
        {
            PimlBoolean b => b.Value,
            PimlString s when bool.TryParse(s.Value, out var v) => v,
            _ => fallback,
        } : fallback;

    public static long? Long(PimlObject obj, string key) =>
        obj.TryGetValue(key, out var node) ? node switch
        {
            PimlInteger i => i.Value,
            PimlString s when long.TryParse(s.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) => v,
            _ => null,
        } : null;

    public static PimlObject? Obj(PimlObject obj, string key) =>
        obj.TryGetValue(key, out var node) ? node as PimlObject : null;

    public static IEnumerable<PimlObject> Items(PimlObject obj, string key) =>
        obj.TryGetValue(key, out var node) && node is PimlArray arr ? arr.OfType<PimlObject>() : [];

    public static IEnumerable<string> Strings(PimlObject obj, string key) =>
        obj.TryGetValue(key, out var node) && node is PimlArray arr
            ? arr.Select(Scalar).Where(s => s is not null).Select(s => s!)
            : [];

    public static List<KeyValueRow> Rows(PimlObject obj, string key) =>
        Items(obj, key).Select(o => new KeyValueRow(
            Exact(o, "key") ?? "",
            Exact(o, "value") ?? "",
            !Bool(o, "disabled", false),
            Exact(o, "description"))).ToList();

    /// <summary>
    /// Adds a short free-text value: inline when it round-trips exactly, otherwise as <c>(key_b64)</c> so CRLF,
    /// blank lines and trailing spaces survive.
    /// </summary>
    public static void PutExact(PimlObject o, string key, string value)
    {
        if (Survives(value)) o.Add(key, new PimlString(value));
        else o.Add(key + "_b64", new PimlString(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value))));
    }

    public static string? Exact(PimlObject o, string key)
    {
        if (Str(o, key + "_b64") is { } b64)
        {
            try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
            catch (FormatException) { return b64; }
        }
        return Str(o, key);
    }

    public static PimlArray RowsToPiml(IEnumerable<KeyValueRow> rows)
    {
        var arr = new PimlArray();
        foreach (var r in rows)
        {
            var o = new PimlObject();
            PutExact(o, "key", r.Key);
            PutExact(o, "value", r.Value);
            if (!string.IsNullOrEmpty(r.Description)) PutExact(o, "description", r.Description);
            if (!r.Enabled) o.Add("disabled", true);
            arr.Add(o);
        }
        return arr;
    }

    /// <summary>True when <paramref name="value"/> written under a key parses back to exactly the same string.</summary>
    public static bool Survives(string value)
    {
        try
        {
            var text = Piml.Piml.Write(new PimlObject { { "v", new PimlString(value) } });
            var back = Piml.Piml.Parse(text);
            return back.TryGetValue("v", out var node) && node is PimlString s && s.Value == value
                || value.Length == 0 && back.TryGetValue("v", out var n2) && Scalar(n2) is null or "";
        }
        catch (PimlException)
        {
            return false;
        }
    }
}
