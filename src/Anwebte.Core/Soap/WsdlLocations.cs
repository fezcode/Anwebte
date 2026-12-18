namespace Anwebte.Core.Soap;

/// <summary>Where a WSDL's imports may come from: files inside its own folder, or the same server it was fetched from.</summary>
public static class WsdlLocations
{
    /// <summary>Reads imports from files under <paramref name="dir"/> only: no rooted, UNC, file: or network locations.</summary>
    public static Func<string, string> FileLoader(string dir)
    {
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return location =>
        {
            var l = location.Trim();
            if (l.Length == 0 || Path.IsPathRooted(l) || l.StartsWith("//") || l.StartsWith(@"\\") || l.Contains(':'))
                throw new NotSupportedException($"{location} is not beside the WSDL; only imports in its folder are read.");
            var full = Path.GetFullPath(Path.Combine(root, l));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"{location} is outside the WSDL's folder.");
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext is not (".wsdl" or ".xsd" or ".xml")) throw new NotSupportedException($"{location} is not a .wsdl or .xsd file.");
            return File.ReadAllText(full);
        };
    }

    /// <summary>Resolves an import against the WSDL's URL; only the same scheme, host and port are followed.</summary>
    public static Uri Resolve(Uri start, string location)
    {
        if (!Uri.TryCreate(start, location.Trim(), out var u))
            throw new NotSupportedException($"{location} is not a valid address.");
        if (u.Scheme != start.Scheme || !u.Host.Equals(start.Host, StringComparison.OrdinalIgnoreCase) || u.Port != start.Port)
            throw new NotSupportedException($"{location} is on another server; only imports from {start.Host} are followed.");
        return u;
    }
}
