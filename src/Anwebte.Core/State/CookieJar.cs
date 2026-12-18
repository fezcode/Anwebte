using System.Globalization;
using System.Net;
using Anwebte.Core.Storage;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.State;

/// <summary>Cookies kept per workspace, applied by the engine itself so each request can opt out.</summary>
public sealed class CookieJar
{
    readonly CookieContainer _container = new() { PerDomainCapacity = 300, Capacity = 3000 };
    readonly object _gate = new();

    public void Store(Uri uri, IEnumerable<string> setCookieHeaders)
    {
        lock (_gate)
        {
            foreach (var header in setCookieHeaders)
            {
                try { _container.SetCookies(uri, header); }
                catch (CookieException) { }
            }
        }
    }

    public string? HeaderFor(Uri uri)
    {
        lock (_gate)
        {
            var h = _container.GetCookieHeader(uri);
            return string.IsNullOrEmpty(h) ? null : h;
        }
    }

    public IReadOnlyList<Cookie> All()
    {
        lock (_gate) return _container.GetAllCookies().Where(c => !c.Expired).ToList();
    }

    public void Delete(string domain, string name)
    {
        lock (_gate)
        {
            foreach (Cookie c in _container.GetAllCookies())
                if (c.Name == name && c.Domain.TrimStart('.').Equals(domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
                    c.Expired = true;
        }
    }

    public void Clear()
    {
        lock (_gate) foreach (Cookie c in _container.GetAllCookies()) c.Expired = true;
    }

    public void Save(string file)
    {
        var arr = new PimlArray();
        foreach (var c in All())
        {
            var o = new PimlObject
            {
                { "name", new PimlString(c.Name) },
                { "value", new PimlString(c.Value) },
                { "domain", new PimlString(c.Domain) },
                { "path", new PimlString(c.Path) },
            };
            if (c.Expires != DateTime.MinValue) o.Add("expires", new PimlString(c.Expires.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
            if (c.Secure) o.Add("secure", true);
            if (c.HttpOnly) o.Add("http_only", true);
            arr.Add(o);
        }
        AtomicFile.WriteAllText(file, Piml.Piml.Write(new PimlObject { { "cookies", arr } }));
    }

    public static CookieJar Load(string file)
    {
        var jar = new CookieJar();
        if (!File.Exists(file)) return jar;
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(file));
            foreach (var o in Items(root, "cookies"))
            {
                var c = new Cookie(Str(o, "name") ?? "", Str(o, "value") ?? "", Str(o, "path") ?? "/", Str(o, "domain") ?? "")
                {
                    Secure = Bool(o, "secure", false),
                    HttpOnly = Bool(o, "http_only", false),
                };
                if (Str(o, "expires") is { } exp && DateTime.TryParse(exp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when))
                    c.Expires = when.ToLocalTime();
                try { jar._container.Add(c); } catch (CookieException) { }
            }
        }
        catch (PimlException) { }
        return jar;
    }
}
